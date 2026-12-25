using System.Text.RegularExpressions;

namespace Detective.Core.TypeScript;

/// <summary>
/// Finds the files a template uses. In a component that belongs to an <c>NgModule</c>, the template is the
/// only place that names the components, directives and pipes it needs; there is no import for them.
/// </summary>
internal sealed partial class AngularTemplates
{
    /// <summary>One alternative of a selector, such as <c>button[appItem]:not(.old)</c>.</summary>
    private sealed class Selector
    {
        /// <summary>Empty when it can be any element.</summary>
        public string Element { get; set; } = string.Empty;

        /// <summary>What the element has, with an empty value for any. That includes classes: <c>.old</c>.</summary>
        public List<(string Name, string Value)> Attributes { get; } = new();

        public List<Selector> Exceptions { get; } = new();

        public string Key => Element.Length > 0 ? Element : Attributes.Select(attribute => attribute.Name).FirstOrDefault(string.Empty);

        public bool IsMatch(string element, Dictionary<string, string> attributes) => (Element.Length == 0 || Element == element)
            && Attributes.TrueForAll(a => attributes.TryGetValue(a.Name, out var value)
                && (a.Value.Length == 0 || a.Value.Equals(value, StringComparison.OrdinalIgnoreCase)))
            && !Exceptions.Exists(exception => exception.IsMatch(element, attributes));
    }

    private readonly ILookup<string, (Selector Selector, AngularClass Class)> _declared; // by the key
    private readonly ILookup<string, AngularClass> _pipes;

    public AngularTemplates(IReadOnlyCollection<AngularClass> classes)
    {
        _declared = classes.Where(declared => declared.Texts.ContainsKey("selector"))
            .SelectMany(declared => Parse(declared.Texts["selector"]), (declared, selector) => (Selector: selector, Class: declared))
            .ToLookup(declared => declared.Selector.Key);
        _pipes = classes.Where(declared => declared.Texts.ContainsKey("name")).ToLookup(pipe => pipe.Texts["name"]);
    }

    /// <param name="html">The template of a component.</param>
    /// <param name="scope">What the component can use.</param>
    public IEnumerable<string> UsedFiles(string html, IReadOnlySet<AngularClass> scope)
    {
        html = Comment().Replace(html, string.Empty);
        foreach (var (element, attributes) in Tag().Matches(html).SelectMany(Elements))
            foreach (var (selector, declared) in attributes.Keys.Append(element).Append(string.Empty).SelectMany(key => _declared[key]))
                if (scope.Contains(declared) && selector.IsMatch(element, attributes)) yield return declared.File;

        // In plain text, any word can be behind a "|", but hardly one that is the name of a pipe.
        foreach (Match pipe in Pipe().Matches(html))
            foreach (var declared in _pipes[pipe.Groups[1].Value].Where(scope.Contains)) yield return declared.File;
    }

    /// <summary>What a tag stands for: <c>&lt;li *ngFor="let a of b"></c> is an <c>ng-template</c> with an <c>li</c> in it.</summary>
    private static IEnumerable<(string Element, Dictionary<string, string> Attributes)> Elements(Match tag)
    {
        var attributes = new Dictionary<string, string>();
        foreach (var attribute in tag.Groups["attribute"].Captures.Select(capture => AttributeParts().Match(capture.Value).Groups))
        {
            var (binding, name, value) = (attribute["binding"].Value, attribute["name"].Value, attribute["value"].Value.Trim('"', '\''));
            if (binding == "*")
            {
                // Its parts are attributes as well: ngForOf, and ngForTrackBy for "let a of b; trackBy: c". Other words do no harm.
                var parts = Word().Matches(value).Select(word => name + char.ToUpperInvariant(word.Value[0]) + word.Value[1..]);
                yield return ("ng-template", parts.Append(name).Distinct().ToDictionary(part => part, _ => string.Empty));
                continue;
            }

            if (binding.Length > 0 || value.Contains("{{")) value = string.Empty; // known only when the application runs
            attributes[name] = value;
            foreach (var word in name == "class" ? value.Split(null as char[], StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>())
                attributes["." + word] = string.Empty;
        }
        yield return (tag.Groups["name"].Value, attributes);
    }

    /// <summary>Reads a selector like the compiler does. That knows only a part of CSS: the last element counts, also in <c>svg:rect</c>.</summary>
    private static List<Selector> Parse(string text)
    {
        var selectors = new List<Selector> { new() };
        var current = selectors[0];
        foreach (var part in SelectorPart().Matches(text).Select(match => match.Groups))
        {
            if (part["or"].Success) selectors.Add(current = new Selector());
            else if (part["not"].Success) selectors[^1].Exceptions.Add(current = new Selector());
            else if (part["end"].Success) current = selectors[^1];
            else if (part["element"].Success) current.Element = part["element"].Value;
            else if (part["id"].Success) current.Attributes.Add(("id", part["id"].Value));
            else current.Attributes.Add((part["name"].Value, part["value"].Value));
        }
        return selectors.Where(selector => selector.Key.Length > 0 || selector.Exceptions.Count > 0).ToList();
    }

    // A "<" in it would be another tag, for example after "@if (a<b)". Brackets can have more: [class.data-[state=open]:shown].
    [GeneratedRegex("""
        <(?::?\w+:)?(?<name>[a-zA-Z][^\s/<>]*)
        (?>(?:\s+|/|(?<attribute>(?:\[(?:[^\s\[\]"']|\[[^\s\]"']*\])+\]|[^\s=/<>"']+)(?:\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'<>]+))?))*)>
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Tag();

    // Only the target of an event and the namespace in xlink:href are no part of the name.
    [GeneratedRegex("""^(?:(?<binding>\[)\(?(?<name>.+?)\)?\]|(?<binding>[(*]?)(?:[^:=]*:)?(?<name>[^:=]+?)\)?)\s*(?:=\s*(?<value>.*))?$""", RegexOptions.Singleline)]
    private static partial Regex AttributeParts();

    [GeneratedRegex(@"[a-zA-Z]\w*")]
    private static partial Regex Word();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<!\|)\|\s*([a-zA-Z]\w*)")]
    private static partial Regex Pipe();

    [GeneratedRegex("""(?<not>:not\()|(?<end>\))|(?<or>,)|#(?<id>[-\w]+)|(?<name>\.[-\w]+)|(?<element>[-\w]+)|\[(?<name>[-.\w]+)(?:=["']?(?<value>[^\]"']*)["']?)?\]""")]
    private static partial Regex SelectorPart();
}
