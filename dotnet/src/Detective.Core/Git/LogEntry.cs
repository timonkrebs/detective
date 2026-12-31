namespace Detective.Core.Git;

public sealed class LogHeader
{
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTimeOffset Date { get; set; } = DateTimeOffset.UnixEpoch;
    /// <summary>The subject of the commit: its message up to the first blank line.</summary>
    public string Message { get; set; } = string.Empty;
    /// <summary>What Git calls the commit.</summary>
    public string Hash { get; set; } = string.Empty;
}

public sealed class LogBodyEntry
{
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    /// <summary>What the file is called today.</summary>
    public string Path { get; set; } = string.Empty;
    /// <summary>What it was called in the commit.</summary>
    public string PathThen { get; set; } = string.Empty;
    /// <summary>The commit added the file. Not true for one that it renamed.</summary>
    public bool IsNew { get; set; }
    public bool IsDeleted { get; set; }
}

public sealed class LogEntry
{
    public LogHeader Header { get; set; } = new();
    public List<LogBodyEntry> Body { get; set; } = new();
}
