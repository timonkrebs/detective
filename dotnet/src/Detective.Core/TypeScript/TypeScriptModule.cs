using System.Text;
using System.Text.RegularExpressions;

namespace Detective.Core.TypeScript;

/// <summary>Something of another module. The name is null for the module as a whole, as in <c>import * as x</c>.</summary>
internal readonly record struct Reference(string Module, string? Name);

/// <summary>The imports and exports of a file, and what it tells Angular about its classes.</summary>
internal sealed partial class TypeScriptModule
{
    private readonly string _file;
    private List<Token> _tokens;
    private readonly Dictionary<string, string> _exported = new(); // the name outside and the one in this file
    private readonly List<(int Position, string? Name)> _declarations = new(); // the name is null for what ends the one before
    private readonly Dictionary<string, List<string>> _mentioned = new();

    private TypeScriptModule(string file, List<Token> tokens) => (_file, _tokens) = (file, tokens);

    /// <summary>What the file uses, including what it only passes on.</summary>
    public List<Reference> Uses { get; } = new();

    /// <summary>Exports that come from other modules: <c>export { a } from './a'</c>.</summary>
    public Dictionary<string, Reference> PassedOn { get; } = new();

    /// <summary>Modules of which this one exports everything: <c>export * from './a'</c>.</summary>
    public List<string> PassedOnAsAWhole { get; } = new();

    /// <summary>What it imports, by the name it has in this file.</summary>
    public Dictionary<string, Reference> Imported { get; } = new();

    public List<AngularClass> Classes { get; } = new();

    /// <summary>The name in this file for something it declares and exports, otherwise null.</summary>
    public string? LocalName(string exported) => _exported.GetValueOrDefault(exported);

    /// <summary>The names in a list such as <c>const ITEMS = [A, B]</c>, or in anything else at the top of the file.</summary>
    /// <param name="declaration">Can have a member, as in <c>Lists.items</c>. Then the names in the others count as well.</param>
    public IEnumerable<string> NamesIn(string declaration) =>
        _mentioned.GetValueOrDefault(declaration.Split('.')[0]) ?? Enumerable.Empty<string>();

    /// <summary>What <c>export *</c> passes on, apart from what comes from <see cref="PassedOnAsAWhole"/>.</summary>
    public IEnumerable<string> Names => _exported.Keys.Concat(PassedOn.Keys).Where(name => name != "default");

    public static TypeScriptModule Parse(string file, string code)
    {
        var module = new TypeScriptModule(file, TypeScriptLexer.Tokenize(code));
        module.Read();
        module._tokens = new List<Token>(); // no longer needed, and by far the largest part
        return module;
    }

    private void Read()
    {
        var depth = 0;
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (_tokens[i].Opens) depth++;
            else if (_tokens[i].Closes) depth--;
            else if (Is(i, "import") && !Is(i - 1, ".")) ReadImport(i + 1);
            else if (Is(i, "@"))
            {
                if (depth == 0) _declarations.Add((i, null));
                ReadDecorator(i + 1);
            }
            else if (depth == 0) ReadDeclaration(i);
        }
        ReadMentionedNames();
        foreach (var angular in Classes) angular.IsExported = _exported.ContainsValue(angular.Name);

        // import { a } from './a'; export { a };
        foreach (var (name, local) in _exported)
            if (Imported.TryGetValue(local, out var source)) PassedOn.TryAdd(name, source);
        foreach (var name in PassedOn.Keys) _exported.Remove(name);
    }

    private void ReadDeclaration(int i)
    {
        if (Is(i, "export")) ReadExport(i + 1);
        else if (IsVariable(i)) _declarations.AddRange(Variables(i).Select(position => (position, (string?)NameAt(position))));
        else if (Is(i, "function") || Is(i, "class")) _declarations.Add((i + 1, NameAt(i + 1)));
    }

    private void ReadImport(int i)
    {
        if (Is(i, "(")) // import('./a').then(m => m.a), or the type import('./a').a
        {
            if (Is(i + 2, ")") && Text(i + 1) is { } lazy) Uses.Add(new Reference(lazy, NameAfterImport(i + 3)));
            return;
        }

        if (Text(i) is { } onlyRun)
        {
            Uses.Add(new Reference(onlyRun, null));
            return;
        }

        if (Is(i, "type") && !Is(i + 1, "from") && !Is(i + 1, ",")) i++;
        var names = new List<(string? Name, string Local)>();
        if (IsName(i)) names.Add(("default", _tokens[i++].Text));
        if (Is(i, "=")) // import a = require('./a')
        {
            if (Text(i + 3) is { } required) Uses.Add(new Reference(required, null));
            return;
        }
        if (Is(i, ",")) i++;
        if (Is(i, "*"))
        {
            names.Add((null, NameAt(i + 2)));
            i += 3;
        }
        else if (Is(i, "{")) names.AddRange(ReadNames(ref i).Select(n => ((string?)n.Name, n.Alias)));

        if (!Is(i, "from") || Text(i + 1) is not { } from) return;
        if (names.Count == 0) Uses.Add(new Reference(from, null));
        foreach (var (name, local) in names)
        {
            Uses.Add(new Reference(from, name));
            Imported[local] = new Reference(from, name);
        }
    }

    private void ReadExport(int i)
    {
        if (Is(i, "type") && (Is(i + 1, "{") || Is(i + 1, "*"))) i++;

        if (Is(i, "*")) // export * from './a', export * as a from './a'
        {
            var alias = Is(i + 1, "as") ? NameAt(i + 2) : null;
            i += alias == null ? 1 : 3;
            if (!Is(i, "from") || Text(i + 1) is not { } from) return;
            Uses.Add(new Reference(from, null));
            if (alias == null) PassedOnAsAWhole.Add(from);
            else PassedOn[alias] = new Reference(from, null);
        }
        else if (Is(i, "{"))
        {
            var names = ReadNames(ref i);
            var from = Is(i, "from") ? Text(i + 1) : null;
            foreach (var (name, alias) in names)
            {
                if (from == null)
                {
                    _exported[alias] = name;
                    continue;
                }
                Uses.Add(new Reference(from, name));
                PassedOn[alias] = new Reference(from, name);
            }
        }
        else if (Is(i, "default"))
        {
            i += Is(i + 1, "abstract") ? 2 : 1;
            if (Is(i, "class") || Is(i, "function")) // export default class A
            {
                _exported["default"] = NameAt(i + 1);
                return;
            }
            // Only a name on its own passes something on; "export default create(a)" is a value of this file.
            var isName = IsName(i) && (i + 1 == _tokens.Count || Is(i + 1, ";") || _tokens[i + 1].IsOnNewLine);
            _exported["default"] = isName ? NameAt(i) : string.Empty;
            _declarations.Add((i, string.Empty));
        }
        else
        {
            // export declare abstract class A, export const enum B, export function* c, export const d = 1, { e, f } = g
            while (NameAt(i) is "declare" or "abstract" or "async") i++;
            if (IsVariable(i))
            {
                foreach (var position in Variables(i)) _exported[NameAt(position)] = NameAt(position);
                return;
            }
            i += Is(i, "const") || Is(i + 1, "*") ? 2 : 1;
            if (IsName(i)) _exported[NameAt(i)] = NameAt(i);
        }
    }

    private bool IsVariable(int i) => NameAt(i) is "const" or "let" or "var" && !Is(i + 1, "enum");

    private List<int> Variables(int i)
    {
        var positions = new List<int>();
        ReadVariables(ref i, positions);
        return positions;
    }

    /// <summary>
    /// Reads the variables after a <c>const</c>, as in <c>const a: string = b, { c, d: e } = f</c>.
    /// The ones in a pattern like the second follow its opening bracket.
    /// </summary>
    private void ReadVariables(ref int i, List<int> positions, bool isPattern = false)
    {
        do
        {
            i++;
            if (Is(i, "...")) i++;
            if (isPattern && Is(i + 1, ":")) i += 2;
            if (Is(i, "{") || Is(i, "["))
            {
                ReadVariables(ref i, positions, isPattern: true);
                i++;
            }
            else if (IsName(i)) positions.Add(i++);
            SkipTypeAndValue(ref i);
        } while (Is(i, ","));
    }

    /// <summary>Moves to the comma after a variable, or to the end of the statement or of the pattern.</summary>
    private void SkipTypeAndValue(ref int i)
    {
        for (int depth = 0, types = 0; i < _tokens.Count; i++) // "types" are the brackets in "Map<string, A>"
        {
            if (depth == types && (Is(i, ";") || StartsStatement(i)) || depth == 0 && Is(i, ",")) return;
            if (_tokens[i].Opens) depth++;
            else if (_tokens[i].Closes && --depth < types) return;
            else if (depth == types && OpensTypes(i)) depth = ++types;
            else if (depth == types && types > 0 && Is(i, ">")) depth = --types;
        }
    }

    /// <summary>Semicolons are optional: a name that follows a value on a new line starts something else.</summary>
    private bool StartsStatement(int i) =>
        _tokens[i].IsOnNewLine && (IsName(i) || Is(i, "@")) && NameAt(i) is not ("in" or "instanceof" or "extends" or "implements")
        && (_tokens[i - 1].Kind != TokenKind.Punctuation || _tokens[i - 1].Closes || Is(i - 1, ">") || Is(i - 1, "!"));

    /// <summary>False for the comparison in <c>a &lt; b</c>, which only the space tells from <c>a&lt;b></c>.</summary>
    private bool OpensTypes(int i) =>
        Is(i, "<") && (!_tokens[i].IsAfterSpace || _tokens[i - 1].Kind == TokenKind.Punctuation && !_tokens[i - 1].Closes);

    private void ReadDecorator(int i)
    {
        if (Is(i + 1, ".")) i += 2; // import * as ng from '@angular/core'; @ng.Component()
        var kind = Imported.GetValueOrDefault(NameAt(i)).Name ?? NameAt(i); // or import { Component as NgComponent }
        if (kind is not ("Component" or "Directive" or "Pipe" or "NgModule") || !Is(i + 1, "(")) return;

        var (start, end) = (i + 2, EndOf(i + 1));
        var ofClass = end;
        while (ofClass < _tokens.Count && !Is(ofClass, "class")) ofClass++;
        var angular = new AngularClass
        {
            File = _file,
            Name = NameAt(ofClass + 1),
            IsModule = kind == "NgModule",
        };
        Classes.Add(angular);

        if (!Is(start, "{")) // @NgModule(settings)
        {
            angular.Names[string.Empty] = NamesBetween(start, end).ToList();
            return;
        }
        for (i = start + 1; i < end - 1; i++)
        {
            var name = Is(i, "...") ? string.Empty : NameAt(i);
            start = Is(i + 1, ":") ? i + 2 : i; // { imports } is short for { imports: imports }
            var text = new StringBuilder();
            for (i = start; !Is(i, ",") && i < end - 1; i++)
            {
                if (_tokens[i].Opens) i = EndOf(i);
                else text.Append(Text(i));
            }
            angular.Texts[name] = Escape().Replace(text.ToString(), Unescape);
            if (!angular.Names.TryAdd(name, NamesBetween(start, i).ToList())) angular.Names[name].AddRange(NamesBetween(start, i));
        }
    }

    private static string Unescape(Match escape) => escape.Value[1] switch
    {
        'n' or 'r' or 't' => " ",
        '\n' or '\r' => string.Empty, // the text goes on in the next line
        var c => c.ToString(),
    };

    private void ReadMentionedNames()
    {
        for (var i = 0; i < _declarations.Count; i++)
        {
            if (_declarations[i] is not (var position, { } name)) continue;
            var end = i + 1 < _declarations.Count ? _declarations[i + 1].Position : _tokens.Count;
            _mentioned[name] = NamesBetween(position + 1, end).Distinct().ToList();
        }

        // All others lead nowhere.
        foreach (var names in _mentioned.Values)
            names.RemoveAll(name => name.Split('.')[0] is var first && !Imported.ContainsKey(first) && !_mentioned.ContainsKey(first));
    }

    /// <summary>The names in <c>[A, b.C, D.create(e), ...F]</c>: A, b.C, D.create() and F. What a method gets is something else, such as routes.</summary>
    private IEnumerable<string> NamesBetween(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!IsName(i)) continue;
            var name = NameAt(i);
            for (; Is(i + 1, ".") && !Is(i + 2, "concat"); i += 2) name += "." + NameAt(i + 2);
            if (name.Contains('.') && Is(i + 1, "("))
            {
                name += "()";
                i = EndOf(i + 1);
            }
            yield return name;
        }
    }

    /// <summary>The bracket that closes the one at the position.</summary>
    private int EndOf(int i)
    {
        for (var depth = 0; i < _tokens.Count; i++)
        {
            if (_tokens[i].Opens) depth++;
            else if (_tokens[i].Closes && --depth == 0) return i;
        }
        return i;
    }

    /// <summary>Reads <c>{ a, b as c, type D }</c> and moves behind it.</summary>
    private List<(string Name, string Alias)> ReadNames(ref int i)
    {
        var names = new List<(string, string)>();
        for (i++; i < _tokens.Count && !Is(i, "}"); i++)
        {
            if (Is(i, ",")) continue;
            if (Is(i, "type") && !Is(i + 1, ",") && !Is(i + 1, "}") && !Is(i + 1, "as")) i++;
            var name = NameAt(i);
            if (Is(i + 1, "as")) i += 2;
            names.Add((name, NameAt(i)));
        }
        i++;
        return names;
    }

    /// <summary>The a in <c>.then(m => m.a)</c>, <c>.then(({ a }) => a)</c> or <c>.a</c>.</summary>
    private string? NameAfterImport(int i)
    {
        if (!Is(i, ".")) return null;
        if (!Is(i + 1, "then")) return NameAt(i + 1);
        for (i += 2; Is(i, "("); i++) { }
        if (Is(i, "{")) return NameAt(i + 1);
        var module = NameAt(i);
        i += Is(i + 1, ")") ? 2 : 1;
        return Is(i, "=>") && Is(i + 1, module) && Is(i + 2, ".") ? NameAt(i + 3) : null;
    }

    private bool Is(int i, string text) => i >= 0 && i < _tokens.Count && _tokens[i].Is(text);

    private bool IsName(int i) => i < _tokens.Count && _tokens[i].Kind == TokenKind.Name;

    private string NameAt(int i) => i < _tokens.Count ? _tokens[i].Text : string.Empty;

    /// <summary>The content of a string; null for anything else.</summary>
    private string? Text(int i) =>
        i < _tokens.Count && _tokens[i].Kind is TokenKind.String or TokenKind.Template ? _tokens[i].Text : null;

    [GeneratedRegex(@"\\(?:\r\n|[\s\S])")]
    private static partial Regex Escape();
}
