using Detective.Core.TypeScript;

namespace Detective.Tests;

public class TypeScriptTests
{
    [Theory]
    [InlineData(0, "const a = 1;")]
    [InlineData(5, "if (a) { } else if (b) { } for (const x of y) { } for await (const x of y) { } while (c) { }")]
    [InlineData(2, "do { } while (a && b);")]
    [InlineData(3, "switch (a) { case 1: case 'b': case C.d: break; default: }")]
    [InlineData(1, "try { } catch { } finally { }")]
    [InlineData(4, "const a = b ? c : d ?.5 : 1; const e = f && g || h;")]
    [InlineData(1, "const a = <T extends B>(b?: T, c = 1) => b ? 1 : 2;")]
    [InlineData(0, "a?.b?.[0]?.(c) ?? d; a ??= b;")]
    // Names, not keywords.
    [InlineData(0, "load().catch(a); form.if(a); b?.for(c); class A { catch() { } } const d = { if: 1, case: 2 };")]
    // Types do nothing.
    [InlineData(0, "interface A { b?: string; readonly c?: number, d?(e?: number): void; }")]
    [InlineData(0, "type A = [string, number?]; interface B { c?; d?, e? } const f = (g?, h?) => g;")]
    [InlineData(0, "type A<T> = T extends string ? 'a' : T extends (infer U)[] ? { b: U } : never;")]
    [InlineData(2, "class A extends B { c = d ? 1 : 2; } e ? f() : g();")]
    public void Complexity_counts_the_branches(int expected, string code) =>
        Assert.Equal(1 + expected, TypeScriptComplexityAnalyzer.CyclomaticComplexity(code));

    [Theory]
    [InlineData(0, "// if (a) && b\n/* while (c)\n || d */")]
    [InlineData(0, """const a = 'if (b) && c', d = "it's a ? b : c", e = 'it\'s && more';""")]
    [InlineData(2, "const a = `if (a) && ${b ? `${c}` : '}'} && ${ { d: e || f }.d } && g`;")]
    [InlineData(1, """const a = /[/'"`]\/&&/g.test(b) || c / d / e;""")]
    [InlineData(0, """const a = /b\/&&c/.test(d);""")]
    [InlineData(1, "if (a) /&&'/.test(b);")]
    [InlineData(2, "const a = (b) / c && d[0] / e || f++ / g / 'h';")]
    [InlineData(1, "function a() { return `${b}`; } if (c) { }")]
    // Something unfinished does not swallow the rest.
    [InlineData(1, "const a = 'b\nif (c) { }")]
    [InlineData(0, "const a = `if (b) ")]
    public void Texts_and_comments_are_no_code(int expected, string code) =>
        Assert.Equal(1 + expected, TypeScriptComplexityAnalyzer.CyclomaticComplexity(code));

    [Fact]
    public void Imports_are_dependencies()
    {
        var deps = Analyze(
            ("app/all.ts", """
                import { A } from './a';
                import type { B } from "./b.js";
                import C, { type D as Renamed } from '../app/c';
                import * as e from './e/index';
                import './f';
                export { G } from './g';
                export * from './h';
                import i = require('./i');
                const j = () => import('./j');
                let k: import('./k').K;
                // import { No } from './no';
                const text = "import { No } from './no'";
                loader.import('./no');
                import { Component } from '@angular/core';
                import styles from './styles.css';
                """),
            ("app/a.ts", ""), ("app/b.ts", ""), ("app/c.ts", ""), ("app/e/index.ts", ""), ("app/f.ts", ""), ("app/g.ts", ""),
            ("app/h.ts", ""), ("app/i.ts", ""), ("app/j.ts", ""), ("app/k.d.ts", ""), ("app/no.ts", ""));

        Assert.Equal("a b c e/index f g h i j k.d", string.Join(' ', deps["app/all.ts"].Select(file => file["app/".Length..^".ts".Length])));
        Assert.Empty(deps["app/a.ts"]);
    }

    [Theory]
    [InlineData("import { Item } from './shared';", "item")]
    [InlineData("import { Order as Sale, type Price } from './shared';", "order price")]
    [InlineData("import { Tax } from './shared';", "deep/tax")]
    [InlineData("import { rate } from './shared';", "deep/tax")]
    [InlineData("import type { Item } from './shared';", "item")]
    [InlineData("import Money from './shared';", "price")]
    [InlineData("export { Order } from './shared';", "order")]
    [InlineData("import('./shared').then(m => m.Order);", "order")]
    [InlineData("import('./shared').then(({ Price }) => Price);", "price")]
    // All of it, or nothing that is known.
    [InlineData("import * as shared from './shared';", "")]
    [InlineData("import { Missing } from './shared';", "")]
    public void What_an_index_passes_on_comes_from_another_file(string code, string expected)
    {
        var deps = Analyze(
            ("app/uses.ts", code),
            ("app/shared/index.ts", """
                import Money from './price';
                export * from './item';
                export * from './deep';
                export * from '.'; // a mistake must not end in a loop
                export { default as Order } from './order';
                export { default } from './price';
                export { Money as Price };
                """),
            ("app/shared/item.ts", "export abstract class Item { } declare module 'other' { export class Missing { } }"),
            ("app/shared/order.ts", "export default class Order { }"),
            ("app/shared/price.ts", "class Price { } export default Price;"),
            ("app/shared/deep/index.ts", "export * from './tax';"),
            ("app/shared/deep/tax.ts", "export const enum Tax { } export const { rate, type } = load();"));

        Assert.Equal(
            expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => $"app/shared/{name}.ts").Append("app/shared/index.ts").Order(StringComparer.Ordinal),
            deps["app/uses.ts"]);
    }

    /// <summary>Whether someone has just built a library must not make a difference.</summary>
    [Theory]
    [InlineData("dist/ui")]
    [InlineData("libs/ui/src/public-api.ts")]
    [InlineData("libs/ui/typings")]
    public void The_code_of_a_library_counts_and_not_what_was_compiled(string path)
    {
        var deps = Analyze(
            ("app/main.ts", "import { Button } from 'ui';"),
            ("tsconfig.json", $$"""{ "compilerOptions": { "paths": { "ui": ["{{path}}"], "missing": ["libs/missing"] } } }"""),
            ("dist/ui/package.json", """{ "name": "ui" }"""), ("dist/ui/index.d.ts", "export declare class Button { }"),
            ("libs/ui/package.json", """{ "name": "ui" }"""), ("libs/ui/src/public-api.ts", "export class Button { }"));

        Assert.Equal(new[] { "libs/ui/src/public-api.ts" }, deps["app/main.ts"]);
    }

    [Theory]
    [InlineData("@shop/items", "libs/items/src/index.ts")]
    [InlineData("@shop/orders/order", "libs/orders/src/order.ts")]
    [InlineData("libs/items/src/item", "libs/items/src/item.ts")] // from the base URL
    [InlineData("ui", "libs/ui/src/public-api.ts")] // the path leads to the compiled library
    [InlineData("ui/testing", "libs/ui/testing/index.ts")]
    [InlineData("app/start", "apps/web/src/app/start.ts")] // from the closest configuration
    [InlineData("rxjs", null)]
    public void Paths_and_packages_lead_to_files_of_the_repository(string module, string? expected)
    {
        var deps = Analyze(
            ("apps/web/src/main.ts", $"import '{module}';"),
            ("apps/web/src/app/start.ts", ""),
            ("apps/web/tsconfig.json", """{ "extends": "../../tsconfig.base.json", "compilerOptions": { "paths": { "app/*": ["src/app/*"] } } }"""),
            ("tsconfig.base.json", """
                {
                  // the most specific path counts
                  "compilerOptions": {
                    "baseUrl": ".",
                    "paths": {
                      "@shop/*": ["libs/*", "libs/orders/src/order"],
                      "@shop/items": ["libs/items/src/index.ts"],
                      "ui": ["dist/ui"],
                    },
                  },
                }
                """),
            ("libs/items/src/index.ts", ""), ("libs/items/src/item.ts", ""), ("libs/orders/src/order.ts", ""),
            ("libs/ui/package.json", """{ "name": "ui" }"""), ("libs/ui/src/public-api.ts", ""), ("libs/ui/testing/index.ts", ""),
            ("package.json", "not valid"));

        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, deps["apps/web/src/main.ts"]);
    }

    /// <summary>The components of an <c>NgModule</c> do not import each other.</summary>
    [Fact]
    public void Templates_use_components_directives_and_pipes()
    {
        var deps = Analyze(
            ("app/list.component.ts", "@Component({ selector: 'app-list', templateUrl: './list.component.html' }) export class ListComponent { }"),
            ("app/list.component.html", """
                <!-- <app-old></app-old> -->
                @for (item of items; track item.id) {
                  @if (item.price<limit) {
                    <app-item [item]="item" *ngIf="item.price > 0" (click)="select(item)" />
                  }
                  <button type = "submit"
                          appSave>{{ item.price | price:'EUR' }}</button>
                  <a appSave area [routerLink]="item.link || other">{{ a || date }}</a>
                }
                """),
            ("app/inline.component.ts", "@Component({ template: `<input [appField]=\"field\" type='text'>` }) export class InlineComponent { }"),
            ("app/item.component.ts", "@Component({ selector: 'app-item', template: '<app-item />', host: { template: '<app-old />' } }) export class ItemComponent { }"),
            ("app/old.component.ts", "@Component({ selector: 'app-old', template: '' }) export class OldComponent { }"),
            ("app/save.directive.ts", "@Directive({ selector: 'form[appSave], button[type=submit][appSave]:not([disabled])' }) export class SaveDirective { }"),
            ("app/link.directive.ts", "@Directive({ selector: 'a[appSave=\"later\"], area' }) export class LinkDirective { }"),
            ("app/primary.directive.ts", "@Directive({ selector: 'button.primary, .secondary' }) export class PrimaryDirective { }"),
            ("app/field.directive.ts", "@Directive({ selector: '[appField]' }) export class FieldDirective { }"),
            ("app/price.pipe.ts", "@Pipe({ name: 'price', standalone: false }) export class PricePipe { }"),
            ("app/date.pipe.ts", "@Pipe({ name: 'date' }) export class DatePipe { }"));

        Assert.Equal(new[] { "app/item.component.ts", "app/price.pipe.ts", "app/save.directive.ts" }, deps["app/list.component.ts"]);
        Assert.Equal(new[] { "app/field.directive.ts" }, deps["app/inline.component.ts"]);
        Assert.Empty(deps["app/item.component.ts"]);
    }

    [Fact]
    public void Templates_use_the_closest_component_of_a_name()
    {
        const string header = "@Component({ selector: 'app-header', template: '' }) export class HeaderComponent { }";
        const string page = "@Component({ selector: 'app-page', template: '<app-header></app-header>' }) export class PageComponent { }";

        var deps = Analyze(("shop/page.ts", page), ("shop/shared/header.ts", header), ("admin/page.ts", page), ("admin/shared/header.ts", header));

        Assert.Equal(new[] { "shop/shared/header.ts" }, deps["shop/page.ts"]);
        Assert.Equal(new[] { "admin/shared/header.ts" }, deps["admin/page.ts"]);
    }

    [Fact]
    public void Only_filtered_files_count_but_the_others_pass_things_on()
    {
        var deps = Analyze(new[] { "**/*.ts", "!**/index.ts" },
            ("app/uses.ts", "import { Item } from './shared';"),
            ("app/shared/index.ts", "export * from './item';"),
            ("app/shared/item.ts", "export class Item { }"));

        Assert.Equal(new[] { "app/shared/item.ts", "app/uses.ts" }, deps.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "app/shared/item.ts" }, deps["app/uses.ts"]);
        Assert.Empty(Analyze(new[] { "**/*.cs" }, ("app/uses.ts", "")));
    }

    private static Dictionary<string, List<string>> Analyze(params (string Path, string Content)[] files) => Analyze(new[] { "**/*.ts" }, files);

    private static Dictionary<string, List<string>> Analyze(string[] fileGlobs, params (string Path, string Content)[] files)
    {
        using var repo = new TempGitRepo();
        foreach (var (path, content) in files) repo.Write(path, content);
        return TypeScriptDependencyAnalyzer.BuildDeps(repo.Path, fileGlobs);
    }
}
