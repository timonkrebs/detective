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
    [InlineData(1, "const a = b? (c) : d;")]
    [InlineData(1, "const a = b?c:d;")]
    [InlineData(0, "a?.b?.[0]?.(c) ?? d; a ??= b;")]
    // Names, not keywords.
    [InlineData(0, "load().catch(a); form.if(a); b?.for(c); d.case(e); class A { catch() { } } const f = { if: 1, case: 2 };")]
    [InlineData(3, "const a = { extends: b ? c : d }, e = f.extends ? g : h; class A { extends = b ? c : d; }")]
    // Types do nothing.
    [InlineData(0, "interface A { b?: string; readonly c?: number, d?(e?: number): void; f?<T>(g: T): void; }")]
    [InlineData(0, "type A = [string, number?]; interface B { c?; d?, e? } const f = (g?, h?) => g; class C { d? = 1; }")]
    [InlineData(0, "type A<T> = T extends string ? 'a' : T extends (infer U)[] ? { b: U } : never;")]
    [InlineData(0, "type A<T> = T extends (b: T) => { c: 1 } ? 1 : T extends { d: 1 } | { e: 2 } ? 2 : T extends B & { f: 3 } ? 3 : 4;")]
    [InlineData(0, "type A<T> = T extends readonly { b: 1; c: 2 }[] ? 1 : T extends keyof { d: 3 } ? 2 : T extends '<' ? 3 : 4;")]
    [InlineData(2, "class A extends B { c = d ? 1 : 2; } e ? f() : g();")]
    [InlineData(2, "class A extends B<C> { d = e > f ? 1 : 2; } class G extends H(I) { j = k > l ? 1 : 2; }")]
    public void Complexity_counts_the_branches(int expected, string code) =>
        Assert.Equal(1 + expected, TypeScriptComplexityAnalyzer.CyclomaticComplexity(code));

    [Theory]
    [InlineData(0, "// if (a) && b\n/* while (c)\n || d */")]
    [InlineData(1, "#!/usr/bin/env -S a && b\nif (c) { }")]
    [InlineData(0, """const a = 'if (b) && c', d = "it's a ? b : c", e = 'it\'s && more';""")]
    [InlineData(2, "const a = `if (a) && ${b ? `${c}` : '}'} && ${ { d: e || f }.d } && g`;")]
    [InlineData(1, """const a = /[/'"`]\/&&/g.test(b) || c / d / e;""")]
    [InlineData(1, """const a = /b\/&&c/.test(d) || /e&&f/.test(g);""")]
    [InlineData(1, "if (a) /&&'/.test(b);")]
    [InlineData(4, "for (const a of b) /'/.test(a) && c; while (d) /'/.test(d) && e;")]
    [InlineData(1, "/'/.test(a) ? b : c;")]
    [InlineData(1, "!/'/.test(a) && b;")]
    [InlineData(1, "/[']/.test(a) && b;")]
    [InlineData(1, "a$ / b && c / d;")]
    [InlineData(1, "const a = {} / b;\nconst c = d || e / f;")]
    [InlineData(3, "a++ / b && c / d; e-- / f || g / h; 'i' / j && k / l;")]
    [InlineData(1, "const a = b => { return !/'/.test(b) || c! / d; }")]
    [InlineData(1, "export default /'/; if (a) { }")]
    [InlineData(1, "const a = b.default / c || d / e;")]
    [InlineData(1, "const a = 'b\\\r\n if (c) || d'; if (e) { }")]
    [InlineData(2, "const a = (b) / c && d[0] / e || f++ / g / 'h';")]
    [InlineData(1, "function a() { return `${b}`; } if (c) { }")]
    [InlineData(1, "(a); const b = `${c[0]}'`; if (d) { }")]
    [InlineData(2, "const a = `b${/'/.test(c) ? d : ''}`; if (e) { }")]
    [InlineData(0, "type A<T> = T extends `a${infer U}` ? U : never;")]
    // Something unfinished does not swallow the rest.
    [InlineData(1, "const a = 'b\nif (c) { }")]
    [InlineData(0, "const a = `if (b) ")]
    [InlineData(0, "const a = /b")]
    [InlineData(0, "const a = b?.")]
    [InlineData(0, "const a = b ?")]
    [InlineData(0, "type A = B extends C")]
    [InlineData(0, "const a = 1; if")]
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
                import Name = e.Name;
                const j = () => import('./j');
                let k: import('./k').K;
                import { } from './l';
                import './o.js';
                export type { M } from './m';
                export type * from './n';
                // import { No } from './no';
                const text = "import { No } from './no'";
                loader.import('./no');
                import { Component } from '@angular/core';
                import styles from './styles.css';
                """),
            ("app/a.ts", ""), ("app/b.ts", ""), ("app/c.ts", ""), ("app/e/index.ts", ""), ("app/f.ts", ""), ("app/g.ts", ""),
            ("app/h.ts", ""), ("app/i.ts", ""), ("app/j.ts", ""), ("app/k.d.ts", ""), ("app/l.ts", ""), ("app/m.ts", ""),
            ("app/n.ts", ""), ("app/o.js.ts", ""), ("app/o.ts", ""), ("app/no.ts", ""));

        Assert.Equal("a b c e/index f g h i j k.d l m n o.js", string.Join(' ', deps["app/all.ts"].Select(file => file["app/".Length..^".ts".Length])));
        Assert.Empty(deps["app/a.ts"]);
    }

    [Theory]
    [InlineData("import { Item } from './shared';", "item")]
    [InlineData("import { Order as Sale, type Price } from './shared';", "order price")]
    [InlineData("import { Tax } from './shared';", "deep/tax")]
    [InlineData("import { rate } from './shared';", "deep/tax")]
    [InlineData("import type { Item } from './shared';", "item")]
    [InlineData("import Money from './shared';", "price")]
    [InlineData("import type Money from './shared';", "price")]
    [InlineData("import type from './shared';", "price")]
    [InlineData("import type, { Item } from './shared';", "item price")]
    [InlineData("import { type, Item } from './shared';", "deep/tax item")]
    [InlineData("import { type } from './shared';", "deep/tax")]
    [InlineData("import { type as kind } from './shared';", "deep/tax")]
    [InlineData("export { Order } from './shared';", "order")]
    [InlineData("import('./shared').then(m => m.Order);", "order")]
    [InlineData("import('./shared').then(({ Price }) => Price);", "price")]
    [InlineData("import('./shared').then((m) => m.Order);", "order")]
    [InlineData("let a: import('./shared').Order;", "order")]
    [InlineData("import('./shared').then(async m => m.Order);", "")]
    [InlineData("import('./shared').then(m => other.Order);", "")]
    [InlineData("import('./shared').then(m => m['Order']);", "")]
    [InlineData("import('./shared').then(show, m.Order);", "")]
    // All of it, or nothing that is known.
    [InlineData("import * as shared from './shared';", "")]
    [InlineData("import { Missing } from './shared';", "")]
    [InlineData("import { orders } from './shared';", "order")] // as a namespace
    [InlineData("import { taxes } from './shared';", "deep/tax")]
    [InlineData("import { List } from './shared';", "list")]
    [InlineData("import List from './shared/list';", "list")]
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
                import * as orders from './order';
                export { orders };
                export * as taxes from './deep/tax';
                export { default as List } from './list';
                """),
            ("app/shared/item.ts", "export abstract class Item { } declare module 'other' { export class Missing { } }"),
            ("app/shared/order.ts", "export default class Order { }"),
            ("app/shared/price.ts", "import { Item } from './item'; class Price { } export default Price;"),
            ("app/shared/list.ts", "import { } from './item'; import { create } from './deep/tax'; export default create();"), // a value of its own
            ("app/shared/deep/index.ts", "export * from './tax';"),
            ("app/shared/deep/tax.ts", "export const enum Tax { } export const { rate, type } = load(); export const create = () => [];"));

        Assert.Equal(
            expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => $"app/shared/{name}.ts").Order(StringComparer.Ordinal),
            deps["app/uses.ts"].Where(file => file != "app/shared/index.ts"));
    }

    [Theory]
    [InlineData("export default Item;", true)]
    [InlineData("export default Item", true)]
    [InlineData("export default Item\nexport const a = 1;", true)]
    [InlineData("export default Item.create();", false)]
    [InlineData("export default Item + 1;", false)]
    [InlineData("export default 'Item';", false)]
    [InlineData("export { Item as default };", true)]
    public void A_default_export_can_be_an_import(string code, bool isImport)
    {
        var deps = Analyze(
            ("app/uses.ts", "import Any from './any';"),
            ("app/any.ts", "import { Item } from './item'; " + code),
            ("app/item.ts", "export class Item { }"));

        Assert.Equal(isImport, deps["app/uses.ts"].Contains("app/item.ts"));
    }

    [Theory]
    [InlineData("export const a = 1, name = 2;")]
    [InlineData("export let a, b: string, name;")]
    [InlineData("export declare const a: Map<string, (b: number) => void>, name: string;")]
    [InlineData("export const a = new Map<string, number[]>([b, c]), name = 1;")]
    [InlineData("export const a = <T, U = string>(b: T, c?: U) => ({ b, c }), name = 1;")]
    [InlineData("export const a = b < c, name = d > e;")]
    [InlineData("export const a = b > c, d = (e) < f, name = 1;")]
    [InlineData("export const a = class B\n  extends C\n  implements D { }, name = 1;")]
    [InlineData("export const a = `${b} ${ f({ c, d }) }`, name = 1;")]
    [InlineData("export const a = class extends B { c = 1; }, name = function () { };")]
    [InlineData("export const a = () => { for (let b = 0; b<c; b++) { } }, name = 1;")]
    [InlineData("export const\n  a = b\n    instanceof c ||\n    d,\n  name = 1")]
    [InlineData("export const { a, b: { c, d = e(1, 2) }, name = 1 } = f;")]
    [InlineData("export const { 'a-b': { name } = {}, ...c } = d;")]
    [InlineData("export const [, a, ...name] = b;")]
    [InlineData("export const [a] = b, { c, name } = d;")]
    [InlineData("export async function* name() { }")]
    public void Every_variable_of_a_statement_is_exported(string code) => Assert.Equal("app/first.ts", DeclarationOfName(code));

    [Theory]
    [InlineData("export const a = f(b, name), c = { d, name }, e = [g, name];")]
    [InlineData("export const a = <b, name>(c: b) => c; export let d: Map<string, name>;")]
    [InlineData("export const { name: a, b = name, c = f(1, name) } = d;")]
    [InlineData("export const a = `${b}, name = ${c}, name`;")]
    [InlineData("export const a = () => { let b, name; };")]
    [InlineData("export const a = 1; let b, name;")]
    [InlineData("export function a(b, name) { } export class C<D, name> { }")]
    // Semicolons are optional.
    [InlineData("export const a = 1\nlet b, name")]
    [InlineData("export const a = b!\n@c class D implements E, name { }")]
    [InlineData("export const a = { b: 1 } // c\nlet d, name")]
    [InlineData("export let a: Map<string, string>\nlet b, name")]
    [InlineData("export const a = b<c\nlet d, name")]
    public void Other_names_near_an_export_are_not_exported(string code) => Assert.Equal("app/second.ts", DeclarationOfName(code));

    private static string DeclarationOfName(string first) => Assert.Single(Analyze(
        ("app/uses.ts", "import { name } from './index';"),
        ("app/index.ts", "export * from './first'; export * from './second';"),
        ("app/first.ts", first),
        ("app/second.ts", "export const name = 1;"))["app/uses.ts"], file => file != "app/index.ts");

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

    [Fact]
    public void Paths_can_name_the_compiled_library_first()
    {
        var deps = Analyze(
            ("app/main.ts", "import { Button } from 'ui';"),
            ("tsconfig.json", """{ "compilerOptions": { "paths": { "ui": ["dist/ui", "libs/ui/src"] } } }"""),
            ("dist/ui/index.d.ts", "export declare class Button { }"), ("libs/ui/src/index.ts", "export class Button { }"));

        Assert.Equal(new[] { "libs/ui/src/index.ts" }, deps["app/main.ts"]);
    }

    [Theory]
    [InlineData("@shop/items", "libs/items/src/index.ts")]
    [InlineData("@shop/orders/order", "libs/orders/src/order.ts")]
    [InlineData("libs/items/src/item", "libs/items/src/item.ts")] // from the base URL
    [InlineData("ui", "libs/ui/src/public-api.ts")] // the path leads to the compiled library
    [InlineData("ui/testing", "libs/ui/testing/index.ts")]
    [InlineData("app/start", "apps/web/src/app/start.ts")] // from the closest configuration
    [InlineData("core", "libs/core/src/index.ts")] // the "*" can stand for nothing
    [InlineData("core-models", "libs/core-models/src/index.ts")]
    [InlineData("order-mocks", "libs/mocks/order.ts")]
    [InlineData("order-tests", null)]
    [InlineData("tools", "libs/tools/lib/main.ts")] // the package names its entry
    [InlineData("types", "libs/types/all.d.ts")]
    [InlineData("tools/lib/helper", "libs/tools/lib/helper.ts")]
    [InlineData("grid", "libs/grid/src/grid.ts")] // for libraries of Angular, another file does
    [InlineData("grid/testing", "libs/grid/testing/harness.ts")]
    [InlineData("rxjs", null)]
    public void Paths_and_packages_lead_to_files_of_the_repository(string module, string? expected)
    {
        var deps = Analyze(
            ("apps/web/src/main.ts", $"import '{module}';"),
            ("apps/web/src/app/start.ts", ""),
            ("apps/web/tsconfig.json", """{ "extends": "../../tsconfig.base.json", "compilerOptions": { "paths": { "app/*": ["apps/web/src/app/*"] } } }"""),
            ("tsconfig.base.json", """
                {
                  // the most specific path counts
                  "compilerOptions": {
                    "baseUrl": ".",
                    "paths": {
                      "@shop/*": ["libs/*", "libs/orders/src/order"],
                      "@shop/items": ["libs/items/src/index.ts"],
                      "core*": ["libs/core*/src"],
                      "*-mocks": ["libs/mocks/*"],
                      "ui": ["dist/ui"],
                    },
                  },
                }
                """),
            ("libs/items/src/index.ts", ""), ("libs/items/src/item.ts", ""), ("libs/orders/src/order.ts", ""),
            ("libs/core/src/index.ts", ""), ("libs/core-models/src/index.ts", ""), ("libs/mocks/order.ts", ""),
            ("libs/ui/package.json", """{ "name": "ui" }"""), ("libs/ui/src/public-api.ts", ""), ("libs/ui/testing/index.ts", ""),
            ("libs/tools/package.json", """{ "name": "tools", "types": "./dist/main.d.ts", "main": "lib/main.js" }"""), ("libs/tools/lib/main.ts", ""),
            ("libs/tools/lib/helper.ts", ""), ("libs/tools/index.ts", ""), ("libs/tools/dist/main.d.ts", ""),
            ("libs/types/package.json", """{ "name": "types", "typings": "all" }"""), ("libs/types/all.d.ts", ""),
            ("libs/grid/package.json", """{ "name": "grid", "main": "index.js" }"""), ("libs/grid/index.ts", ""), ("libs/grid/src/grid.ts", ""),
            ("libs/grid/ng-package.json", """{ "lib": { "entryFile": "src/grid.ts" } }"""),
            ("libs/grid/testing/ng-package.json", """{ "lib": { "entryFile": "harness.ts" } }"""), ("libs/grid/testing/harness.ts", ""),
            ("package.json", "not valid"));

        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, deps["apps/web/src/main.ts"]);
    }

    /// <summary>Shared configurations often are in a folder of their own, next to the applications.</summary>
    [Theory]
    [InlineData("\"../../tools/config/base\"", """{ "baseUrl": "../..", "paths": { "ui": ["libs/ui"] } }""")]
    [InlineData("\"../../tools/config/base.json\"", """{ "paths": { "ui": ["../../libs/ui"] } }""")]
    [InlineData("\"@shop/config/base.json\"", """{ "baseUrl": "../../libs" }""")]
    [InlineData("\"@shop/config\"", """{ "baseUrl": "../../libs" }""")]
    [InlineData("[\"../../tools/config/base\", \"./other\"]", """{ "baseUrl": "../../libs" }""")]
    [InlineData("\"./other\"", """{ "baseUrl": "../../libs" }""")]
    [InlineData("\"../../tools/config/base\"", """{ "paths": { "ui": ["${configDir}/../../libs/ui"] } }""")]
    public void A_configuration_takes_over_what_it_extends(string extends, string options)
    {
        var deps = Analyze(
            ("apps/web/main.ts", "import 'ui';"),
            ("apps/web/tsconfig.json", $$"""{ "extends": {{extends}}, "compilerOptions": { "strict": true } }"""),
            ("apps/web/other.json", """{ "extends": ["./tsconfig.json", "../../tools/config/base.json", "../../missing", 1] }"""), // a circle, by mistake
            ("tools/config/base.json", $$"""{ "compilerOptions": {{options}} }"""),
            ("tools/config/tsconfig.json", """{ "extends": "./base" }"""),
            ("tools/config/package.json", """{ "name": "@shop/config" }"""),
            ("libs/ui/index.ts", ""));

        Assert.Equal(new[] { "libs/ui/index.ts" }, deps["apps/web/main.ts"]);
    }

    [Theory]
    [InlineData("""{ "paths": { "ui": ["libs/own"] } }""", "libs/own.ts")] // counts from the base URL of the other file
    [InlineData("""{ "baseUrl": "own" }""", "apps/web/own/libs/ui.ts")] // the paths of the other file count from this one
    [InlineData("""{ "paths": null }""", "ui.ts")]
    [InlineData("""{ "baseUrl": null, "paths": null }""", null)]
    [InlineData("""{ "baseUrl": null, "paths": { "ui": ["own/libs/ui"] } }""", "apps/web/own/libs/ui.ts")]
    public void Own_options_replace_the_ones_of_the_extended_configuration(string options, string? expected)
    {
        var deps = Analyze(
            ("apps/web/main.ts", "import 'ui';"),
            ("apps/web/tsconfig.json", $$"""{ "extends": "../../config/base", "compilerOptions": {{options}} }"""),
            ("config/base.json", """{ "compilerOptions": { "baseUrl": "..", "paths": { "ui": ["libs/ui"] } } }"""),
            ("ui.ts", ""), ("libs/ui.ts", ""), ("libs/own.ts", ""), ("apps/web/own/libs/ui.ts", ""));

        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, deps["apps/web/main.ts"]);
    }

    /// <summary>A folder and a file next to it can have the same name.</summary>
    [Theory]
    [InlineData(".", "app/items/index.ts")]
    [InlineData("./", "app/items/index.ts")]
    [InlineData("./deep/..", "app/items/index.ts")]
    [InlineData("../items/", "app/items/index.ts")]
    [InlineData("../items", "app/items.ts")]
    public void A_folder_stands_for_its_index(string module, string expected) => Assert.Equal(new[] { expected }, Analyze(
        ("app/items/uses.ts", $"import '{module}';"), ("app/items/index.ts", ""), ("app/items.ts", ""))["app/items/uses.ts"]);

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
            ("app/date.pipe.ts", "@Pipe({ name: 'date' }) export class DatePipe { }"),
            ("app/app.module.ts", """
                import { ListComponent } from './list.component'; import { InlineComponent } from './inline.component';
                import { ItemComponent } from './item.component'; import { OldComponent } from './old.component';
                import { SaveDirective } from './save.directive'; import { LinkDirective } from './link.directive';
                import { PrimaryDirective } from './primary.directive'; import { FieldDirective } from './field.directive';
                import { PricePipe } from './price.pipe'; import { DatePipe } from './date.pipe';
                @NgModule({ declarations: [
                    ListComponent, InlineComponent, ItemComponent, OldComponent, SaveDirective, LinkDirective, PrimaryDirective, FieldDirective,
                    PricePipe, DatePipe,
                ] })
                export class AppModule { }
                """));

        Assert.Equal(new[] { "app/item.component.ts", "app/price.pipe.ts", "app/save.directive.ts" }, deps["app/list.component.ts"]);
        Assert.Equal(new[] { "app/field.directive.ts" }, deps["app/inline.component.ts"]);
        Assert.Empty(deps["app/item.component.ts"]);
    }

    [Theory]
    [InlineData("""{ template: '<app-item [a]="b" />' }""")]
    [InlineData("""{ template: "<app-item [a]=\"b\" />" }""")]
    [InlineData("""{ template: '\n<app-item\n[a]=\'b\'></app-item>' }""")]
    [InlineData("""{ template: '<app-item\r\n[a]="b"></app-item>' }""")]
    [InlineData("""{ template: '<app-item\t[a]="b"></app-item>' }""")]
    [InlineData("{ template: '<app-\\\r\nitem />' }")] // the text goes on in the next line
    [InlineData("{ template: '<app-' + 'item />' }")]
    [InlineData("""{ template: '<svg:g appItem />' }""")]
    [InlineData("""{ template: '<:svg:g appItem></:svg:g>' }""")]
    [InlineData("""{ template: '<b appThing appOther></b>' }""")]
    public void Templates_can_be_written_in_many_ways(string component)
    {
        var deps = Analyze(
            ("app/list.ts", "import { Item } from './item'; @Component(" + component + ") export class List { }"),
            ("app/item.ts", "export class Item { }"),
            ("app/used.ts", "@Directive({ selector: 'app-item, g[appItem], [appThing][[appOther]' }) export class Used { }"),
            ("app/app.module.ts", "import { List } from './list'; import { Used } from './used'; @NgModule({ declarations: [List, Used] }) class AppModule { }"));

        Assert.Equal(new[] { "app/item.ts", "app/used.ts" }, deps["app/list.ts"]);
    }

    [Theory]
    [InlineData("import { Component as NgComponent, Directive as Dir, Pipe as NgPipe, NgModule as Module } from '@angular/core';", "NgComponent", "Dir", "NgPipe", "Module", true)]
    [InlineData("import * as ng from '@angular/core';", "ng.Component", "ng.Directive", "ng.Pipe", "ng.NgModule", true)]
    [InlineData("import { Widget as Component, Directive, Pipe, NgModule } from 'widgets';", "Component", "Directive", "Pipe", "NgModule", false)]
    public void Decorators_can_be_imported_by_another_name(string import, string component, string directive, string pipe, string module, bool isAngular)
    {
        var deps = Analyze(
            ("app/list.ts", $$$"""{{{import}}} @{{{component}}}({ template: '<b appBold>{{ a | price }}</b>' }) export class List { }"""),
            ("app/bold.ts", $$"""{{import}} @{{directive}}({ selector: '[appBold]' }) export class Bold { }"""),
            ("app/price.ts", $$"""{{import}} @{{pipe}}({ name: 'price' }) export class Price { }"""),
            ("app/app.module.ts", $$"""
                import { List } from './list'; import { Bold } from './bold'; import { Price } from './price'; {{import}}
                @{{module}}({ declarations: [List, Bold, Price] }) export class AppModule { }
                """));

        Assert.Equal(isAngular ? new[] { "app/bold.ts", "app/price.ts" } : Array.Empty<string>(), deps["app/list.ts"]);
    }

    /// <summary>The compiler of Angular gives the same answers.</summary>
    [Theory]
    [InlineData(true, "app-item, app-card", "<app-card></app-card>")]
    [InlineData(false, "app-item", "<app-items></app-items>")]
    [InlineData(false, "app-item,", "<b></b>")]
    [InlineData(true, "button[type=submit]", "<button type='submit'></button>")]
    [InlineData(true, "[appMode=\"Dark\"]", "<b appMode=dark></b>")]
    [InlineData(true, "[appMode='']", "<b appMode='dark'></b>")]
    [InlineData(false, "[appMode=dark]", "<b appMode></b>")]
    [InlineData(false, "[appMode=dark]", "<b [appMode]=\"'dark'\"></b>")]
    [InlineData(true, "a:not([target]):not(.plain)", "<a class='link'></a>")]
    [InlineData(false, "a:not([target]):not(.plain)", "<a class='link plain'></a>")]
    [InlineData(false, "a:not([target])", "<a [target]='name'></a>")]
    [InlineData(false, "a:not(.plain)[target]", "<a></a>")]
    [InlineData(false, "[title]:not(app-item)", "<app-item title='Item'></app-item>")]
    [InlineData(true, ":not(app-item)", "<b></b>")]
    [InlineData(true, "button.primary, .secondary", "<b class='large secondary'></b>")]
    [InlineData(false, "button.primary, .secondary", "<button class='large'></button>")]
    [InlineData(false, ".secondary", "<b [class.secondary]='isSecond' [class]=\"'secondary'\"></b>")]
    [InlineData(false, ".secondary", "<b class='{{ size }} secondary'></b>")]
    [InlineData(true, "#main", "<b id='main'></b>")]
    [InlineData(false, "#main", "<main #main></main>")]
    [InlineData(true, "svg:rect[appBar]", "<svg:rect appBar />")]
    [InlineData(true, "a[href]", "<svg><a xlink:href='#top'></a></svg>")]
    [InlineData(false, "a[href]", "<a [attr.href]='link'></a>")]
    [InlineData(true, "[resize]", "<b (window:resize)='update()'></b>")]
    [InlineData(true, "[appModel]", "<b [(appModel)]='value'></b>")]
    [InlineData(true, "[appShown]", "<b [class.data-[state=open]:large]='isOpen' appShown></b>")]
    [InlineData(true, "[appFor][appForOf]", "<li *appFor=\"let item of items\"></li>")]
    [InlineData(true, "[appForTrackBy]", "<li *appFor=\"let item of items; trackBy: id\"></li>")]
    [InlineData(true, "ng-template[appIf]", "<li *appIf=\"item\"></li>")]
    [InlineData(false, "li[appIf]", "<li *appIf=\"item\"></li>")]
    [InlineData(true, "li[appSave]", "<li *appIf=\"item\" appSave></li>")]
    public void Selectors_match_as_in_Angular(bool expected, string selector, string template)
    {
        var deps = Analyze(
            ("app/list.component.ts", "@Component({ templateUrl: './list.component.html' }) export class ListComponent { }"),
            ("app/list.component.html", template),
            ("app/used.directive.ts", "@Directive({ selector: `" + selector + "` }) export class UsedDirective { }"),
            ("app/app.module.ts", """
                import { ListComponent } from './list.component'; import { UsedDirective } from './used.directive';
                @NgModule({ declarations: [ListComponent, UsedDirective] }) export class AppModule { }
                """));

        Assert.Equal(expected, deps["app/list.component.ts"].Contains("app/used.directive.ts"));
    }

    private const string Card = "@Component({ selector: 'app-card', template: '' }) export class Card { }";
    private const string Title = "@Directive({ selector: '[title]' }) export class Title { }";
    private const string PricePipe = "@Pipe({ name: 'price' }) export class PricePipe { }";

    /// <summary>The same names can exist elsewhere: in other applications, in tests, or where a module keeps them for itself.</summary>
    [Fact]
    public void Templates_use_what_their_module_imports()
    {
        var deps = Analyze(
            ("shop/orders/page.ts", "@Component({ templateUrl: 'page.html' }) export class Page { }"),
            ("shop/orders/page.html", "<app-card title='a'>{{ b | price }}</app-card>"),
            ("shop/orders/orders.module.ts", """
                import { Page } from './page'; import { SharedModule } from '../shared'; import { Other } from './other';
                @NgModule({ declarations: [Page], imports: [SharedModule.forRoot({ a: 1 }), RouterModule.forChild([{ component: Other }])] })
                export class OrdersModule { }
                """),
            ("shop/orders/other.ts", Card.Replace("Card", "Other")), // closer, but only a page of its own
            ("shop/orders/page.spec.ts", $$"""
                import { Page } from './page'; import { Title } from '../testing'; {{Card}}
                @NgModule({ declarations: [Page, Card, Title] }) class TestModule { }
                """),
            ("shop/testing.ts", Title + PricePipe),
            ("shop/shared/index.ts", "export * from './shared.module'; export * from './title';"),
            ("shop/shared/shared.module.ts", """
                import { Card } from './card'; import { Title } from './title'; import { PipesModule } from '../pipes.module';
                @NgModule({ declarations: [Card, Title], exports: [Card, PipesModule] }) export class SharedModule { static forRoot() { } }
                """),
            ("shop/shared/card.ts", Card), ("shop/shared/title.ts", Title), ("shop/price.ts", PricePipe),
            ("shop/pipes.module.ts", "import { PricePipe } from './price'; @NgModule({ declarations: [PricePipe], exports: [PricePipe] }) export class PipesModule { }"),
            ("admin/title.ts", Title),
            ("admin/admin.module.ts", """
                import { Title } from './title'; import { SharedModule } from '../shop/shared';
                @NgModule({ declarations: [Title], imports: [SharedModule], exports: [Title] }) export class AdminModule { }
                """));

        Assert.Equal(new[] { "shop/price.ts", "shop/shared/card.ts" }, deps["shop/orders/page.ts"]);
    }

    [Theory]
    [InlineData("import { Card } from './card'; @NgModule({ declarations: [Page, Card] }) export class AppModule { }")]
    [InlineData("import { Card } from './card'; @NgModule({ declarations: [Page, forwardRef(() => Card)] }) export class AppModule { }")]
    [InlineData("import { Card, Other as Another } from './index'; @NgModule({ declarations: [Page, Card], providers: [Another] }) export class AppModule { }")]
    [InlineData("import * as all from './index'; @NgModule({ declarations: [Page, all.Card] }) export class AppModule { }")]
    [InlineData("import { CARDS } from './lists'; @NgModule({ declarations: [Page, CARDS] }) export class AppModule { }")]
    [InlineData("import * as lists from './lists'; @NgModule({ declarations: [Page, ...lists.CARDS] }) export class AppModule { }")]
    [InlineData("import { lists } from './index'; @NgModule({ declarations: [Page, ...lists.CARDS] }) export class AppModule { }")]
    [InlineData("import { Lists } from './lists'; @NgModule({ declarations: [Page, ...Lists.cards] }) export class AppModule { }")]
    [InlineData("import { cards } from './lists'; @NgModule({ declarations: [Page, cards()] }) export class AppModule { }")]
    [InlineData("import * as lists from './lists'; @NgModule({ declarations: [Page, ...lists.cards()] }) export class AppModule { }")]
    [InlineData("import * as lists from './lists'; @NgModule({ declarations: [Page, ...lists.Lists.cards] }) export class AppModule { }")]
    [InlineData("import * as all from './index'; @NgModule({ declarations: [Page], imports: [all.CardModule.create()] }) export class AppModule { }")]
    [InlineData("import cards from './lists'; @NgModule({ declarations: [Page].concat(cards) }) export class AppModule { }")]
    [InlineData("import { CARDS } from './lists'; @NgModule({ declarations: CARDS.concat(Page) }) export class AppModule { }")]
    [InlineData("import { Card } from './card'; const declarations = [Page, Card]; @NgModule({ declarations }) export class AppModule { }")]
    [InlineData("import { Card } from './card'; import { Other } from './other'; const declarations = [Other]; @NgModule({ declarations: [Page, Card] }) class A { }")]
    [InlineData("import { Card } from './card'; const settings = { declarations: [Page, Card] }; @NgModule(settings) export class AppModule { }")]
    [InlineData("import { Card } from './card'; import { Other } from './other'; const all = { declarations: [Page, Card], id: 'Other' }; @NgModule(all) class A { }")]
    [InlineData("import { CardModule } from './card.module'; const a = { declarations: [Page] }, b = { imports: [CardModule] }; @NgModule({ ...a, ...b }) class A { }")]
    [InlineData("import { Card } from './card'; import { Other } from './other'; const ALL = [Page, Card]\n@Pipe({ name: Other }) class A { } @NgModule({ declarations: ALL }) class B { }")]
    [InlineData("import { Card } from './card'; const settings = { declarations: [Page, Card] }; @NgModule({ id: 'a', ...settings }) export class AppModule { }")]
    [InlineData("""
        import { Card } from './card'; import { Other } from './other';
        const OTHERS = [Other]
        const CARDS: Type<any>[] = [Card], ALL = [Page, ...CARDS] as const
        @NgModule({ declarations: [ALL] }) export default class { }
        """)]
    public void Lists_of_a_module_can_be_written_in_many_ways(string module)
    {
        var deps = Analyze(
            ("app/page.ts", "@Component({ template: '<app-card />' }) export class Page { }"),
            ("app/app.module.ts", "import { Page } from './page'; " + module),
            ("app/card.ts", Card), ("app/other.ts", Card.Replace("Card", "Other")),
            ("app/index.ts", "export * from './card'; export * from './other'; export * as lists from './lists'; export * from './card.module';"),
            ("app/card.module.ts", """
                import { Card } from './card'; import { Other } from './other';
                @NgModule({ declarations: [Card, Other], exports: [Card] })
                export class CardModule { static create() { return { ngModule: CardModule, providers: [Other] }; } }
                """),
            ("app/lists.ts", """
                import { Card } from './card'; import { Other } from './other';
                export const OTHERS = [Other];
                export const CARDS = [Card];
                export class Lists { static cards = [Card]; }
                export function cards() { return [Card]; }
                export function others() { return [Other]; }
                export default [
                    Card,
                ];
                """));

        Assert.Equal(new[] { "app/card.ts" }, deps["app/page.ts"]);
    }

    [Theory]
    [InlineData("imports: [Card, SharedModule]", "app/card.ts app/shared.module.ts app/title.ts")]
    [InlineData("imports: [CARDS]", "app/cards.ts app/other/card.ts")]
    [InlineData("imports: []", "")]
    [InlineData("standalone: true", "")]
    [InlineData("standalone: false", "app/card.ts app/title.ts")]
    public void Standalone_components_use_what_they_import(string settings, string expected)
    {
        var files = new Dictionary<string, string> { ["Card"] = "./card", ["CARDS"] = "./cards", ["SharedModule"] = "./shared.module" };
        var imports = files.Where(file => settings.Contains(file.Key)).Select(file => $"import {{ {file.Key} }} from '{file.Value}'; ");
        var deps = Analyze(
            ("app/page.ts", string.Concat(imports) + "@Component({ " + settings + ", template: '<app-card title=\"a\" />' }) export default class Page { }"),
            ("app/card.ts", Card), ("app/other/card.ts", Card), ("app/title.ts", Title),
            ("app/cards.ts", "import { Card } from './other/card'; export const CARDS = [Card] as const;"),
            ("app/shared.module.ts", "import { Title } from './title'; @NgModule({ declarations: [Title], exports: [Title] }) export class SharedModule { }"),
            ("app/app.module.ts", """
                import Page from './page'; import { Card } from './card'; import { Title } from './title';
                @NgModule({ declarations: [Page, Card, Title] }) export class AppModule { }
                """));

        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), deps["app/page.ts"]);
    }

    [Theory]
    [InlineData("export default class Card { }")]
    [InlineData("export default abstract class Card { }")]
    [InlineData("export default class { }")]
    [InlineData("export default class extends Base { }")]
    [InlineData("export default class implements OnInit { }")]
    [InlineData("class Card { } export default Card;")]
    public void A_component_can_be_the_default_export(string code)
    {
        var deps = Analyze(
            ("app/page.ts", "@Component({ template: '<app-card />' }) export class Page { }"),
            ("app/card.ts", "@Component({ selector: 'app-card', template: '' }) " + code),
            ("app/app.module.ts", "import { Page } from './page'; import Card from './card'; @NgModule({ declarations: [Page, Card] }) export class AppModule { }"));

        Assert.Equal(new[] { "app/card.ts" }, deps["app/page.ts"]);
    }

    /// <summary>Someone may be in the middle of an edit.</summary>
    [Theory]
    [InlineData("import")]
    [InlineData("import { Item, ")]
    [InlineData("import type")]
    [InlineData("import Item = ")]
    [InlineData("import('./item'")]
    [InlineData("import('./item').then(")]
    [InlineData("export")]
    [InlineData("export { Item as")]
    [InlineData("export default")]
    [InlineData("export default class")]
    [InlineData("export const { a, b: [")]
    [InlineData("export const a: Map<string, (b")]
    [InlineData("const a = [Item")]
    [InlineData("@")]
    [InlineData("@Component(")]
    [InlineData("@Component({ template: '<app-item")]
    [InlineData("@NgModule({ imports: [Item.create(")]
    [InlineData("@NgModule({ imports }) export")]
    [InlineData("}); export { }")]
    public void Unfinished_code_does_no_harm(string code)
    {
        var deps = Analyze(
            ("app/other.ts", "import { Item } from './item';"),
            ("app/unfinished.ts", "import './item'; " + code),
            ("app/item.ts", ""));

        Assert.Equal(new[] { "app/item.ts" }, deps["app/other.ts"]);
        Assert.Equal(new[] { "app/item.ts" }, deps["app/unfinished.ts"]);
    }

    /// <summary>In a test, a function gets the lists.</summary>
    [Fact]
    public void Components_without_a_module_use_what_their_file_imports()
    {
        var deps = Analyze(
            ("app/card.spec.ts", """
                import { SharedModule } from './shared.module';
                @Component({ template: '<app-card title="a" />' }) class Host { }
                describe('Card', () => TestBed.configureTestingModule({ declarations: [Host], imports: [SharedModule] }));
                """),
            ("app/card.ts", Card), ("app/title.ts", Title),
            ("app/shared.module.ts", "import { Card } from './card'; @NgModule({ declarations: [Card], exports: [Card] }) export class SharedModule { }"));

        Assert.Equal(new[] { "app/card.ts", "app/shared.module.ts" }, deps["app/card.spec.ts"]);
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
