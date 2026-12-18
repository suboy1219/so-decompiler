using System.IO;
using System.Text;

namespace SoDecompiler.Services;

public static class AppPaths
{
    private static readonly Lazy<string> PreferredOutputRoot =
        new(ResolveOutputRoot, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoDecompiler");

    public static string SettingsFile => Path.Combine(AppDataDirectory, "settings.json");

    public static string OutputRoot => PreferredOutputRoot.Value;

    private static string ResolveOutputRoot()
    {
        foreach (DriveInfo drive in GetFixedDrivesByFreeSpaceDescending())
        {
            string candidate = Path.Combine(drive.RootDirectory.FullName, "SO Decompiler", "output");
            if (IsWritableDirectory(candidate))
            {
                return candidate;
            }
        }

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
        {
            documents = AppDataDirectory;
        }

        string documentsRoot = Path.Combine(documents, "SO Decompiler", "output");
        if (IsWritableDirectory(documentsRoot))
        {
            return documentsRoot;
        }

        string appDataRoot = Path.Combine(AppDataDirectory, "output");
        return IsWritableDirectory(appDataRoot) ? appDataRoot : documentsRoot;
    }

    private static IEnumerable<DriveInfo> GetFixedDrivesByFreeSpaceDescending()
    {
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch
        {
            yield break;
        }

        var candidates = new List<(DriveInfo Drive, long FreeSpace)>();
        foreach (DriveInfo drive in drives)
        {
            try
            {
                if (!drive.IsReady ||
                    drive.DriveType != DriveType.Fixed ||
                    drive.AvailableFreeSpace <= 0)
                {
                    continue;
                }

                candidates.Add((drive, drive.AvailableFreeSpace));
            }
            catch
            {
            }
        }

        foreach ((DriveInfo Drive, long FreeSpace) item in candidates.OrderByDescending(candidate => candidate.FreeSpace))
        {
            yield return item.Drive;
        }
    }

    private static bool IsWritableDirectory(string path)
    {
        string probe = Path.Combine(path, $".write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch
            {
            }

            return false;
        }
    }

    public static string CreateJobDirectory(string inputPath)
    {
        string baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(inputPath));
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "library";
        }

        string jobName = $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}";
        string outputRoot = OutputRoot;
        string jobDirectory = Path.Combine(outputRoot, jobName);
        int suffix = 2;
        while (Directory.Exists(jobDirectory))
        {
            jobDirectory = Path.Combine(outputRoot, $"{jobName}_{suffix}");
            suffix++;
        }

        Directory.CreateDirectory(jobDirectory);
        return jobDirectory;
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var builder = new StringBuilder(name.Length);
        foreach (char character in name)
        {
            builder.Append(invalid.Contains(character) ? '_' : character);
        }

        string result = builder.ToString().Trim().TrimEnd('.');
        return result.Length > 80 ? result[..80] : result;
    }
}
