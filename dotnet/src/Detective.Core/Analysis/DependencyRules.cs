using Detective.Core.Infrastructure;
using Detective.Core.Model;

namespace Detective.Core.Analysis;

/// <summary>
/// Finds dependencies between folders that the configuration forbids. Folders can be projects,
/// but also parts of a project, which the compiler does not keep apart.
/// </summary>
public sealed class DependencyRules
{
    private readonly List<(DependencyRule Rule, FolderPattern From, FolderPattern To)> _rules;

    public DependencyRules(IEnumerable<DependencyRule> rules) =>
        _rules = rules.Select(rule => (rule, new FolderPattern(rule.From), new FolderPattern(rule.To))).ToList();

    /// <summary>A rule that never applies, for example because of a typo, would go unnoticed.</summary>
    /// <param name="source">The file with the rules, for whoever has to correct them.</param>
    public void EnsureTheyApplyTo(ICollection<string> files, string source)
    {
        foreach (var (rule, from, to) in _rules)
        {
            foreach (var (name, folder) in new[] { (rule.From, from), (rule.To, to) })
                if (files.All(file => folder.Around(file) == null))
                    throw new InvalidDataException($"The rule '{rule}' in {source} has no effect: no analyzed file is in '{name}'.");
            if (from.IsRepository && to.IsRepository)
                throw new InvalidDataException($"The rule '{rule}' in {source} has no effect: one side must name a folder.");
            if (!files.GroupBy(Path.GetExtension, StringComparer.OrdinalIgnoreCase)
                    .Any(language => language.Any(file => from.Around(file) != null) && language.Any(file => to.Around(file) != null)))
                throw new InvalidDataException($"The rule '{rule}' in {source} has no effect: nothing connects the languages of the two sides.");
        }
    }

    /// <param name="deps">The files each file uses.</param>
    public List<ForbiddenDependency> FindViolations(Dictionary<string, List<string>> deps) =>
        (from file in deps.Keys.Order(StringComparer.Ordinal)
         from used in deps[file]
         let rule = _rules.Find(rule => IsForbidden(file, used, rule.From.Around(file), rule.To.Around(used))).Rule
         where rule != null
         select new ForbiddenDependency(file, used, rule)).ToList();

    /// <summary>The rules because of which a file must not use some of the others.</summary>
    public List<DependencyRule> AppliedTo(string file, IReadOnlyCollection<string> others) =>
        (from rule in _rules
         let folder = rule.From.Around(file)
         where folder != null && others.Any(other => IsForbidden(file, other, folder, rule.To.Around(other)))
         select rule.Rule).ToList();

    /// <summary>Whether a file is itself in what a rule forbids to use. The rule does not mean the others in its folder then.</summary>
    public static bool IsAboutOwnFolder(DependencyRule rule, string file) => new FolderPattern(rule.To).Around(file) != null;

    /// <summary>
    /// What is in the same folder may always use each other. That is the smaller one if the rule keeps
    /// a folder apart from the rest of the folder around it, no matter which of them must not use the other.
    /// </summary>
    private static bool IsForbidden(string file, string used, string? from, string? to)
    {
        if (from == null || to == null) return false;
        var smaller = from.Length > to.Length ? from : to;
        return !(file.StartsWith(smaller, StringComparison.Ordinal) && used.StartsWith(smaller, StringComparison.Ordinal));
    }

    private sealed class FolderPattern
    {
        private const string Repository = ""; // as the prefix of all paths
        private readonly bool _isExcluded;
        private readonly string _folder;
        private readonly GlobMatcher _glob;

        public FolderPattern(string pattern)
        {
            _isExcluded = pattern.StartsWith('!');
            _folder = PathUtils.NormalizeFolder(_isExcluded ? pattern[1..] : pattern);
            _glob = new GlobMatcher(new[] { _folder });
        }

        /// <summary>True for everything, and for everything outside of a folder.</summary>
        public bool IsRepository => _isExcluded || _folder == Repository;

        /// <summary>The outermost folder around the file that the pattern stands for, as "src/Core/"; null if there is none.</summary>
        public string? Around(string file)
        {
            var folder = _folder == Repository ? Repository : ParentFolders(file).FirstOrDefault(_glob.IsMatch);
            if (!_isExcluded) return folder;
            return folder == null ? Repository : null;
        }

        private static IEnumerable<string> ParentFolders(string file)
        {
            for (var end = file.IndexOf('/'); end >= 0; end = file.IndexOf('/', end + 1)) yield return file[..(end + 1)];
        }
    }
}
