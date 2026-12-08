using System.IO;
using System.Text;

namespace SoDecompiler.Services;

public static class AppPaths
{
    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoDecompiler");

    public static string SettingsFile => Path.Combine(AppDataDirectory, "settings.json");

    public static string OutputRoot
    {
        get
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(documents))
            {
                documents = AppDataDirectory;
            }

            return Path.Combine(documents, "SO Decompiler", "output");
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
        string jobDirectory = Path.Combine(OutputRoot, jobName);
        int suffix = 2;
        while (Directory.Exists(jobDirectory))
        {
            jobDirectory = Path.Combine(OutputRoot, $"{jobName}_{suffix}");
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
