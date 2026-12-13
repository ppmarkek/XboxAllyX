namespace AllyFlow.Core.Storage;

/// <summary>Crash-safe file writes: temp file in the same directory, flushed to disk, then swapped in.</summary>
public static class AtomicFile
{
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string fullPath = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(fullPath) ?? throw new ArgumentException("Path has no directory.", nameof(path));
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(fullPath))
            {
                try
                {
                    File.Replace(temp, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
                {
                    // File.Replace is not supported on every volume type; fall back to an atomic rename.
                    File.Move(temp, fullPath, overwrite: true);
                }
            }
            else
            {
                File.Move(temp, fullPath, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>Moves a damaged file aside as "name.corrupt-yyyyMMddHHmmss[-n].bak". Returns the backup path or null.</summary>
    public static string? BackupCorrupt(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string baseName = $"{path}.corrupt-{now.UtcDateTime:yyyyMMddHHmmss}";
            string backup = baseName + ".bak";
            for (int n = 1; File.Exists(backup); n++) backup = $"{baseName}-{n}.bak";
            File.Move(path, backup);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
