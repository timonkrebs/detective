namespace Detective.Core.Git;

/// <summary>A folder outside of the repository for files that are only needed for a moment. On Unix, only this user can read it.</summary>
internal sealed class TempFolder : IDisposable
{
    private static readonly HashSet<TempFolder> Existing = new();
    private static bool _isStopped;
    private readonly DirectoryInfo _folder;

    public TempFolder()
    {
        lock (Existing)
        {
            if (_isStopped) throw new InvalidOperationException("Detective was stopped.");
            _folder = Create();
            Existing.Add(this);
        }
    }

    public string PathOf(string name) => Path.Combine(_folder.FullName, name);

    /// <summary>If it was deleted meanwhile, whoever read the files in it may have missed some.</summary>
    public void EnsureItStillExists()
    {
        lock (this)
            if (!Directory.Exists(_folder.FullName)) throw new InvalidOperationException($"Somebody stopped Detective or deleted the folder {_folder.FullName}.");
    }

    /// <summary>
    /// For the end of the program: after this, there are none and no new ones. If Git still wrote files into one of them,
    /// it would create the folder again.
    /// </summary>
    public static void DeleteAll()
    {
        lock (Existing)
        {
            _isStopped = true;
            foreach (var folder in Existing)
                for (var i = 0; i < 20 && !folder.Delete(); i++) Thread.Sleep(50); // Windows does not delete a file while somebody reads it
        }
    }

    private static DirectoryInfo Create()
    {
        // TMPDIR can be relative, and Git runs in another folder.
        try { return new DirectoryInfo(Path.GetFullPath(Directory.CreateTempSubdirectory("detective-").FullName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The folder for temporary files, {Path.GetTempPath()}, cannot be used: {e.Message}", e);
        }
    }

    public void Dispose()
    {
        Delete();
        lock (Existing) Existing.Remove(this); // not before: somebody can stop the program meanwhile, and it has to wait for this
    }

    /// <returns>Whether the folder is gone.</returns>
    private bool Delete()
    {
        lock (this)
        {
            try
            {
                if (OperatingSystem.IsWindows()) AllowToDelete();
                _folder.Delete(recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the system clears the folder */ }
            return !Directory.Exists(_folder.FullName);
        }
    }

    /// <summary>Windows does not delete files that nobody may write, and the objects of Git are such files.</summary>
    private void AllowToDelete()
    {
        var withoutLinks = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in _folder.EnumerateFiles("*", withoutLinks).Where(file => file.IsReadOnly)) file.IsReadOnly = false;
    }
}
