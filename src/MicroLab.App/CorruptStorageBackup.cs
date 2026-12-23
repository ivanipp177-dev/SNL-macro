using System.IO;

namespace MicroLab.App;

/// <summary>Preserves a malformed storage file under a unique name before recovery; never overwrites backups.</summary>
internal static class CorruptStorageBackup
{
    public static string Preserve(string sourcePath)
    {
        string fullPath = Path.GetFullPath(sourcePath);
        string directory = Path.GetDirectoryName(fullPath)!;
        string baseName = Path.GetFileName(fullPath) + ".corrupt-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff");
        for (int suffix = 0; ; suffix++)
        {
            string candidate = Path.Combine(directory, baseName + (suffix == 0 ? "" : $"-{suffix}") + ".bak");
            try
            {
                File.Copy(fullPath, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate)) { }
        }
    }
}
