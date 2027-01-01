using System.Text;
using System.Text.RegularExpressions;

namespace Detective.Core.Infrastructure;

/// <summary>
/// Minimal glob matcher covering the subset used by Detective's file filters
/// (the same role <c>micromatch</c> plays in the TypeScript version): <c>*</c>,
/// <c>**</c>, <c>?</c>, <c>{a,b}</c> and leading <c>!</c> negation. A path is included
/// when it matches at least one positive pattern (or there are none) and matches no
/// negative pattern.
/// </summary>
public sealed class GlobMatcher
{
    private readonly List<Regex> _positive = new();
    private readonly List<Regex> _negative = new();
    private readonly HashSet<string> _paths; // positive patterns without wildcards: old project files list thousands
    private readonly bool _hasPositive;

    public GlobMatcher(IEnumerable<string> patterns, bool ignoreCase = false)
    {
        var options = RegexOptions.Compiled | RegexOptions.Singleline // on Linux, a name can hold a line break
            | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        _paths = new(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var negate = raw.StartsWith('!');
            foreach (var glob in ExpandBraces(PathUtils.ToPosix(negate ? raw[1..] : raw)))
            {
                if (negate) _negative.Add(Compile(glob, options));
                else if (glob.IndexOfAny(new[] { '*', '?' }) >= 0) _positive.Add(Compile(glob, options));
                else _paths.Add(glob);
            }
        }
        _hasPositive = _positive.Count + _paths.Count > 0;
    }

    public bool IsMatch(string path)
    {
        path = PathUtils.ToPosix(path);
        if (_negative.Any(r => r.IsMatch(path))) return false;
        if (!_hasPositive) return true;
        return _paths.Contains(path) || _positive.Any(r => r.IsMatch(path));
    }

    /// <summary><c>*.{cs,ts}</c> stands for <c>*.cs</c> and <c>*.ts</c>. Inner braces come first.</summary>
    private static IEnumerable<string> ExpandBraces(string glob)
    {
        var braces = Regex.Match(glob, @"\{([^{}]*,[^{}]*)\}");
        return braces.Success
            ? braces.Groups[1].Value.Split(',').SelectMany(option =>
                ExpandBraces(glob[..braces.Index] + option + glob[(braces.Index + braces.Length)..]))
            : new[] { glob };
    }

    private static Regex Compile(string glob, RegexOptions options)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        // "**/" matches any number of path segments (including none)
                        if (i + 2 < glob.Length && glob[i + 2] == '/')
                        {
                            sb.Append("(?:.*/)?");
                            i += 2;
                        }
                        else
                        {
                            sb.Append(".*");
                            i += 1;
                        }
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), options);
    }
}
