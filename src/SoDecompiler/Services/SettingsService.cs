using System.IO;
using System.Text.Json;

namespace SoDecompiler.Services;

public sealed class AppSettings
{
    public string? RetDecPath { get; set; }
    public string? Theme { get; set; }
    public List<RecentFileEntry> RecentFiles { get; set; } = [];
}

public sealed class RecentFileEntry
{
    public string Path { get; set; } = string.Empty;
    public DateTimeOffset LastOpenedAt { get; set; }
    public bool? LastAnalysisSucceeded { get; set; }
}

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile))
            {
                return new AppSettings();
            }

            string json = File.ReadAllText(AppPaths.SettingsFile);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppPaths.AppDataDirectory);
        string tempFile = AppPaths.SettingsFile + ".tmp";
        File.WriteAllText(tempFile, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tempFile, AppPaths.SettingsFile, true);
    }
}
