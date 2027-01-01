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
            ("src/main.ts", ""),
            ("src/app/features/orders/order.ts", ""),
            ("src/app/features/customers/list/list.component.ts", ""),
            ("src/app/pages/start.component.ts", ""), // nothing to group here
            ("src/app/core/modules/logging/log.service.ts", ""));

        Assert.Equal(new[] { ".", "src/app/core", "src/app/features/customers", "src/app/features/orders", "src/app/pages" }, modules);
    }

    [Fact]
    public void Each_project_of_a_workspace_is_a_module()
    {
        var modules = Modules(
            ("package.json", Package),
            ("angular.json", """
                {
                  // comments are allowed
                  "projects": {
                    "shop": { "root": "projects/shop", "sourceRoot": "projects/shop/src" },
                    "ui": { "root": "projects/ui" },
                    "admin": { "root": "tools/../admin", "sourceRoot": "tools/../admin/code" },
                    "empty": { "root": "projects/empty" },
                    "broken": 1,
                  }
                }
                """),
            ("projects/shop/src/main.ts", ""),
            ("projects/shop/src/app/cart/cart.service.ts", ""),
            ("projects/ui/package.json", Package.Replace("dependencies", "peerDependencies")),
            ("projects/ui/src/public-api.ts", ""),
            ("projects/empty/readme.md", ""),
            ("admin/package.json", Package),
            ("admin/code/app/users/user.service.ts", ""),
            ("admin/src/app/other/not-the-application.ts", ""),
            ("packages/grid/package.json", Package.Replace("dependencies", "peerDependencies")), // not in angular.json
            ("packages/grid/src/grid.component.ts", ""),
            ("dist/ui/package.json", Package.Replace("dependencies", "peerDependencies")), // compiled
            ("dist/ui/index.d.ts", ""));

        Assert.Equal(new[] { "admin", "admin/code/app/users", "packages/grid", "projects/shop", "projects/shop/src/app/cart", "projects/ui" }, modules);
    }

    [Theory]
    [InlineData("package.json")] // the usual way: all projects use the same version
    [InlineData("apps/shop/package.json")]
    public void Each_project_of_an_Nx_workspace_is_a_module(string package)
    {
        var modules = Modules(
            ("Api/project.json", "{ }"), // the first versions of .NET Core had it as well
            ("Api/wwwroot/site.ts", ""),
            ("Web/nx.json", "{ }"),
            ("Web/" + package, Package),
            ("Web/tools/build.ts", ""),
            ("Web/apps/shop/project.json", """{ "sourceRoot": "apps/shop/code" }"""),
            ("Web/apps/shop/code/main.ts", ""),
            ("Web/apps/shop/code/app/cart/cart.service.ts", ""),
            ("Web/apps/admin/project.json", """{ "sourceRoot": "apps/old-name/src" }"""), // Nx does not complain
            ("Web/apps/admin/src/main.ts", ""),
            ("Web/apps/admin/src/app/users/user.service.ts", ""),
            ("Web/libs/models/project.json", "{ }"),
            ("Web/libs/models/src/app/not-an-application.ts", ""),
            ("Web/libs/models/src/index.ts", ""));

        Assert.Equal(new[]
        {
            "Web/apps/admin", "Web/apps/admin/src/app/users", "Web/apps/shop", "Web/apps/shop/code/app/cart", "Web/libs/models",
        }, modules);
    }

    [Fact]
    public void Older_versions_of_Nx_list_the_projects_in_another_file()
    {
        var modules = Modules(
            ("nx.json", "{ }"),
            ("package.json", Package),
            ("workspace.json", """{ "projects": { "shop": { "root": "apps/shop", "sourceRoot": "apps/shop/src" }, "ui": "libs/ui" } }"""),
            ("apps/shop/src/main.ts", ""),
            ("apps/shop/src/app/cart/cart.service.ts", ""),
            ("libs/ui/project.json", "{ }"),
            ("libs/ui/src/index.ts", ""));

        Assert.Equal(new[] { "apps/shop", "apps/shop/src/app/cart", "libs/ui" }, modules);
    }

    /// <summary>The names of the folders do not matter, and neither does it whether someone has just compiled the package.</summary>
    [Theory]
    [InlineData(". src/app/orders", "dist/package.json", "dist/index.d.ts", "build/package.json", "build/index.d.ts")]
    [InlineData(". libs/grid src/app/orders", "libs/grid/package.json", "libs/grid/src/grid.component.ts")]
    [InlineData(". src/app/orders tools/grid", "tools/grid/package.json", "tools/grid/src/grid.component.ts")]
    [InlineData(". demo demo/src/app/home src/app/orders", "demo/package.json", "demo/angular.json", "demo/src/main.ts", "demo/src/app/home/home.component.ts")]
    public void A_package_can_have_others_in_its_folder(string modules, params string[] files)
    {
        var all = files.Concat(new[] { "package.json", "src/public-api.ts", "src/app/orders/order.ts" }).Select(file => (file, Path.GetFileName(file) switch
        {
            "package.json" => Package,
            "angular.json" => """{ "projects": { "demo": { "root": "" } } }""",
            _ => "",
        }));

        Assert.Equal(modules, string.Join(' ', Modules(all.ToArray())));
    }

    [Fact]
    public void A_folder_that_only_holds_other_modules_is_none()
    {
        var modules = Modules(
            ("package.json", Package),
            ("packages/grid/package.json", Package), ("packages/grid/src/grid.component.ts", ""),
            ("packages/tree/package.json", Package), ("packages/tree/src/tree.component.ts", ""));

        Assert.Equal(new[] { "packages/grid", "packages/tree" }, modules);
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
        repo.Write("React/nx.json", "{ }");
        repo.Write("React/workspace.json", """{ "projects": { "server": "libs/server" } }""");
        repo.Write("React/libs/server/project.json", "{ }");
        repo.Write("React/libs/server/src/index.ts", "");
        repo.Write("broken/package.json", "{");
        var config = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Config;

        Assert.Equal(new[] { "Api" }, config.Scopes);
        Assert.DoesNotContain("**/*.ts", config.Filter.Files);
    }

    /// <summary>Someone may have chosen them before Angular code was analyzed.</summary>
    [Theory]
    [InlineData("""{ "filter": { "files": ["**/*.cs", "!**/Migrations/**"] } }""", "Api", false)]
    [InlineData("""{ "Scopes": ["Api"], "Filter": { "Files": [] } }""", "Api", false)]
    [InlineData("""{ "scopes": ["Api", "Web"] }""", "Api Web", true)]
    [InlineData("""{ "scopes": ["Api", "./Web/src/"] }""", "./Web/src/ Api", true)]
    [InlineData("""{ "filter": { "files": ["**/*.ts", "!**/admin/**"] } }""", "Api Web Web/src/app/orders", true)]
    [InlineData("{ }", "Api Web Web/src/app/admin Web/src/app/orders", true)]
    public void A_configuration_keeps_its_modules_and_files(string json, string modules, bool hasTypeScript)
    {
        using var repo = WithApiAndClient();
        repo.Write(".detective/dotnet/config.json", json);

        var config = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Config;

        Assert.Equal(modules, string.Join(' ', config.Scopes));
        Assert.Equal(hasTypeScript, config.Filter.Files.Contains("**/*.ts"));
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
    public void A_name_can_hold_a_backslash()
    {
        if (OperatingSystem.IsWindows()) return; // there, it separates folders
        using var repo = new TempGitRepo();
        repo.Write("package.json", Package);
        repo.Write("src/app/orders/order.ts", "export class Order { }");
        repo.Write("\\main.ts", "import { Order } from './src/app/orders/order'; import './missing';");

        var coupling = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Coupling();

        Assert.Equal(new[] { ".", "src/app/orders" }, coupling.Dimensions);
        Assert.Equal(new CouplingPair(".", "src/app/orders", 1), Assert.Single(coupling.Pairs()));
    }

    [Theory]
    [InlineData("order.html")]
    [InlineData("order.htm")]
    [InlineData("order.svg")]
    public void Notices_that_a_template_has_changed(string template)
    {
        using var repo = new TempGitRepo();
        repo.Write("package.json", Package);
        repo.Write("src/app/orders/order.ts", $"@Component({{ templateUrl: './{template}' }}) export class Order {{ }}");
        repo.Write("src/app/orders/" + template, "");
        repo.Write("src/app/users/user.ts", "@Component({ selector: 'app-user', template: '' }) export class User { }");
        repo.Write("src/app/app.module.ts", """
            import { Order } from './orders/order'; import { User } from './users/user';
            @NgModule({ declarations: [Order, User] }) export class AppModule { }
            """);
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });
        Assert.DoesNotContain(engine.Coupling().Pairs(), pair => pair.ModuleA == "src/app/orders");

        repo.Write("src/app/orders/" + template, "<app-user />");
        engine.Refresh();

        Assert.Equal("src/app/users", engine.Coupling().Pairs().Single(pair => pair.ModuleA == "src/app/orders").ModuleB);
    }

    [Fact]
    public void The_folder_tree_offers_an_application_in_the_root()
    {
        using var repo = new TempGitRepo();
        repo.Write("package.json", Package);
        repo.Write("src/main.ts", "");
        repo.Write("src/app/orders/order.ts", "");
        repo.Write("Api/Api.csproj", "");
        repo.Write("Api/OrderDto.cs", "");
        var engine = new DetectiveEngine(new AnalysisOptions { Path = repo.Path });
        Assert.Equal(new[] { ".", "Api", "src/app/orders" }, engine.Config.Scopes);
        Assert.Equal(new[] { ".", "Api", "src" }, engine.Folders().Select(folder => folder.Path));

        // Whoever switches it off can switch it on again.
        engine.SaveConfig(new Config { Scopes = new() { "Api" }, Filter = engine.Config.Filter });
        Assert.Equal(new[] { ".", "Api", "src" }, engine.Folders().Select(folder => folder.Path));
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
        repo.Write("Web/src/app/app.module.ts", """
            import { NewComponent } from './admin/new.component'; import { OrdersComponent } from './orders/orders.component';
            @NgModule({ declarations: [NewComponent, OrdersComponent] }) export class AppModule { }
            """);
        repo.Write("Api/OrderDto.cs", "record OrderDto(int Changed);");

        var result = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Check("HEAD");

        var violation = Assert.Single(result.NewViolations);
        Assert.Equal(("Web/src/app/admin/new.component.ts", "Web/src/app/orders/orders.component.ts"), (violation.File, violation.UsedFile));
        Assert.Equal("Web/src/app/admin/old.ts", Assert.Single(result.OldViolations).File);
        Assert.Equal(new MissingFile("Web/src/app/orders/order.ts", "Api/OrderDto.cs", 6, 6), Assert.Single(result.MissingFiles));
    }

    /// <summary>Its single line changes when the component gets another name. Git takes that for a new file.</summary>
    [Fact]
    public void A_renamed_index_still_is_the_same_file()
    {
        const string component = """
            @Component({ selector: 'app-orders', templateUrl: './orders.component.html' })
            export class OrdersComponent {
              private http = inject(HttpClient);
              items: Item[] = [];
              load() {
                this.http.get<Item[]>('/api/items').subscribe(items => this.items = items);
              }
            }
            """;
        const string client = "import { OrdersComponent } from '@libs/orders';\nexport class Client {\n  a = 1;\n  b = 2;\n  c = 3;\n  orders?: OrdersComponent;\n}";
        const string config = """{ "forbidden": [{ "from": "apps", "to": "libs/orders" }] }""";
        using var repo = new TempGitRepo();
        repo.Write("package.json", Package);
        repo.Write("tsconfig.json", """{ "compilerOptions": { "paths": { "@libs/*": ["./libs/*/src"] } } }""");
        repo.Write("apps/client.ts", client);
        repo.Write("libs/orders/src/lib/orders.component.ts", component);
        repo.Write("libs/orders/src/index.ts", "export * from './lib/orders.component';");
        repo.Write("libs/other/src/lib/old.ts", "export const old = 1;");
        repo.Write(".detective/dotnet/config.json", config);
        for (var i = 0; i < 5; i++)
        {
            repo.Write("libs/orders/src/index.ts", $"export * from './lib/orders.component'; // {i}");
            repo.Write("libs/other/src/together.ts", $"export const together = {i};");
            repo.Commit("before");
        }
        repo.Git("branch", "base");

        repo.Git("mv", "libs/orders", "libs/sales");
        repo.Git("mv", "libs/sales/src/lib/orders.component.ts", "libs/sales/src/lib/sales.component.ts");
        repo.Write("libs/sales/src/lib/sales.component.ts", component.Replace("OrdersComponent", "SalesComponent"));
        repo.Write("libs/sales/src/lib/orders.component.ts", "export const other = 1;"); // now has the old name
        repo.Write("libs/sales/src/index.ts", "export * from './lib/sales.component';");
        repo.Write("apps/client.ts", client.Replace("orders'", "sales'").Replace("OrdersComponent", "SalesComponent"));
        repo.Write(".detective/dotnet/config.json", config.Replace("orders", "sales"));
        repo.Commit("rename");
        var result = new DetectiveEngine(new AnalysisOptions { Path = repo.Path }).Check("base");

        Assert.Empty(result.NewViolations);
        Assert.Equal(new[] { "libs/sales/src/index.ts", "libs/sales/src/lib/sales.component.ts" }, result.OldViolations.Select(v => v.UsedFile));
        Assert.Equal(new MissingFile("libs/other/src/together.ts", "libs/sales/src/index.ts", 5, 5), Assert.Single(result.MissingFiles));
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
