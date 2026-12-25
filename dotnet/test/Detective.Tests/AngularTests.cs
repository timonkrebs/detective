using Detective.Core;
using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Tests;

/// <summary>Repositories with Angular code, mostly next to C# projects.</summary>
public class AngularTests
{
    private const string Package = """{ "dependencies": { "@angular/core": "^20.0.0" } }""";

    [Fact]
    public void An_application_is_a_module_and_so_are_its_folders()
    {
        var modules = Modules(
            ("Api/Api.csproj", ""),
            ("Web/Web.csproj", ""), // the template for ASP.NET Core with a client in it
            ("Web/ClientApp/package.json", Package),
            ("Web/ClientApp/angular.json", """{ "projects": { "client": { "root": "", "sourceRoot": "code" } } }"""),
            ("Web/ClientApp/code/main.ts", ""),
            ("Web/ClientApp/code/app/app.config.ts", ""),
            ("Web/ClientApp/code/app/orders/order-list/order-list.component.ts", ""),
            ("Web/ClientApp/code/app/shared/date.pipe.ts", ""),
            ("Web/ClientApp/code/app/styles/theme.css", ""),
            ("Web/ClientApp/node_modules/@angular/router/package.json", Package));

        Assert.Equal(new[] { "Api", "Web", "Web/ClientApp", "Web/ClientApp/code/app/orders", "Web/ClientApp/code/app/shared" }, modules);
    }

    [Fact]
    public void Folders_that_only_group_others_are_no_modules()
    {
        var modules = Modules(
            ("package.json", Package.Replace("dependencies", "devDependencies")),
            ("src/app/features/orders/order.ts", ""),
            ("src/app/features/customers/list/list.component.ts", ""),
            ("src/app/pages/start.component.ts", ""), // nothing to group here
            ("src/app/core/modules/logging/log.service.ts", ""));

        Assert.Equal(new[] { ".", "src/app/core", "src/app/features/customers", "src/app/features/orders", "src/app/pages" }, modules);
    }

    [Fact]
    public void Each_project_of_a_workspace_is_a_module()
    {
        var angular = Modules(
            ("package.json", Package),
            ("angular.json", """
                {
                  // comments are allowed
                  "projects": {
                    "shop": { "root": "projects/shop", "sourceRoot": "projects/shop/src" },
                    "ui": { "root": "projects/ui" },
                    "empty": { "root": "projects/empty" },
                    "broken": 1,
                  }
                }
                """),
            ("projects/shop/src/app/cart/cart.service.ts", ""),
            ("projects/ui/package.json", Package.Replace("dependencies", "peerDependencies")),
            ("projects/ui/src/public-api.ts", ""),
            ("projects/empty/readme.md", ""),
            ("packages/grid/package.json", Package.Replace("dependencies", "peerDependencies")), // not in angular.json
            ("packages/grid/src/grid.component.ts", ""),
            ("dist/ui/package.json", Package.Replace("dependencies", "peerDependencies")), // compiled
            ("dist/ui/index.d.ts", ""));
        var nx = Modules(
            ("package.json", Package),
            ("tools/build.ts", ""),
            ("apps/shop/project.json", "{ }"),
            ("apps/shop/src/app/cart/cart.service.ts", ""),
            ("libs/ui/project.json", "{ }"),
            ("libs/ui/src/index.ts", ""));

        Assert.Equal(new[] { "packages/grid", "projects/shop", "projects/shop/src/app/cart", "projects/ui" }, angular);
        Assert.Equal(new[] { "apps/shop", "apps/shop/src/app/cart", "libs/ui" }, nx);
    }

    [Fact]
    public void Other_code_in_TypeScript_is_no_module()
    {
        using var repo = new TempGitRepo();
        repo.Write("Api/Api.csproj", "");
        repo.Write("Api/project.json", "{ }"); // the first versions of .NET Core had it
        repo.Write("Api/wwwroot/site.ts", "");
        repo.Write("React/package.json", Package.Replace("angular", "types"));
        repo.Write("React/src/app/orders/order.ts", "");
        repo.Write("broken/package.json", "{");
        var config = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Config;

        Assert.Equal(new[] { "Api" }, config.Scopes);
        Assert.DoesNotContain("**/*.ts", config.Filter.Files);
    }

    [Fact]
    public void An_api_and_its_client_are_analyzed_together()
    {
        using var repo = WithApiAndClient();
        repo.Write("Web/dist/main.ts", "export class Compiled { }");
        repo.Commit("compiled files by mistake");
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });

        // Dependencies: only within a language
        var coupling = engine.Coupling();
        Assert.Equal(new[] { "Api", "Web", "Web/src/app/admin", "Web/src/app/orders" }, coupling.Dimensions);
        Assert.Equal(new[] { 1, 1, 1, 2 }, coupling.FileCount);
        Assert.Equal(new CouplingPair("Web", "Web/src/app/orders", 1), Assert.Single(coupling.Pairs()));

        // Changes: across both
        Assert.Contains(new CouplingPair("Api", "Web/src/app/orders", 6), engine.ChangeCoupling().Pairs());
        Assert.Equal(new HiddenCoupling("Api/OrderDto.cs", "Web/src/app/orders/order.ts", 6, 6), Assert.Single(engine.HiddenCoupling()));

        var hotspots = engine.Hotspots(new HotspotCriteria()).Hotspots.ToDictionary(hotspot => hotspot.FileName);
        Assert.Equal((6, 3), (hotspots["Web/src/app/orders/order.ts"].Commits, hotspots["Web/src/app/orders/order.ts"].Complexity));
        Assert.DoesNotContain("Web/dist/main.ts", hotspots.Keys);
        Assert.DoesNotContain(engine.CodeMetrics(), metrics => metrics.FilePath.EndsWith(".ts"));
    }

    [Fact]
    public void The_check_covers_an_api_and_its_client()
    {
        using var repo = WithApiAndClient();
        repo.Write("Web/src/app/admin/old.ts", "import { Order } from '../orders/order';");
        repo.Commit("before there is a rule");
        repo.Write(".detective/dotnet/config.json", """{ "forbidden": [{ "from": "Web/src/app/admin", "to": "Web/src/app/orders" }] }""");
        repo.Write("Web/src/app/admin/new.component.ts", "@Component({ templateUrl: 'new.html' }) export class NewComponent { }");
        repo.Write("Web/src/app/admin/new.html", "<app-orders />"); // this alone breaks the rule
        repo.Write("Api/OrderDto.cs", "record OrderDto(int Changed);");

        var result = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Check("HEAD");

        var violation = Assert.Single(result.NewViolations);
        Assert.Equal(("Web/src/app/admin/new.component.ts", "Web/src/app/orders/orders.component.ts"), (violation.File, violation.UsedFile));
        Assert.Equal("Web/src/app/admin/old.ts", Assert.Single(result.OldViolations).File);
        Assert.Equal(new MissingFile("Web/src/app/orders/order.ts", "Api/OrderDto.cs", 6, 6), Assert.Single(result.MissingFiles));
    }

    private static TempGitRepo WithApiAndClient()
    {
        var repo = new TempGitRepo();
        repo.Write("Api/Api.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        repo.Write("Web/package.json", Package);
        repo.Write("Web/src/app/app.component.ts", "import { OrdersComponent } from './orders/orders.component';");
        repo.Write("Web/src/app/admin/admin.component.ts", "export class AdminComponent { }");
        repo.Write("Web/src/app/orders/orders.component.ts", "@Component({ selector: 'app-orders', template: '' }) export class OrdersComponent { }");
        for (var i = 0; i < 6; i++)
        {
            repo.Write("Api/OrderDto.cs", $"record OrderDto(int Field{i});");
            repo.Write("Web/src/app/orders/order.ts", $"export interface Order {{ field{i}?: number }} export const isNew = (a, b) => a && b ? 1 : 2;");
            repo.Commit("change the order");
        }
        return repo;
    }

    private static List<string> Modules(params (string Path, string Content)[] files)
    {
        using var repo = new TempGitRepo();
        foreach (var (path, content) in files) repo.Write(path, content);
        return ConfigService.DetectScopes(repo.Path);
    }
}
