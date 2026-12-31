namespace Detective.Core.Infrastructure;

/// <summary>A folder outside of the repository for files that are only needed for a moment. On Unix, only this user can read it.</summary>
internal sealed class TempFolder : IDisposable
{
    private readonly DirectoryInfo _folder = Create();

    public string PathOf(string name) => Path.Combine(_folder.FullName, name);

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
        try { _folder.Delete(recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the system clears the folder */ }
    }
}
