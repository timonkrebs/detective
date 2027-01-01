namespace Detective.Core.Git;

/// <summary>
/// What happened to a file, as a letter: it was added, deleted, modified, renamed or copied, or it became a link (type).
/// Then the name it had before, the current one, and for a renamed file how much of it stayed the same, in percent.
/// The contents are ids, which are only good for comparing them. Those of files that are not staged are not known.
/// </summary>
internal readonly record struct DiffEntry(char Status, string File, string Now, int Similarity, string OldContent, string NewContent);
