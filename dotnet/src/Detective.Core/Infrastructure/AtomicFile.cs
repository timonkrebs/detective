namespace Detective.Core.Infrastructure;

/// <summary>
/// Writes files in one step: whoever reads them meanwhile, in this process or another,
/// gets the old or the new content, but never a part of it.
/// </summary>
internal static class AtomicFile
{
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
