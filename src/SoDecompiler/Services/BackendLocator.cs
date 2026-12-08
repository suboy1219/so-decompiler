using System.Diagnostics;
using System.IO;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class BackendLocator
{
    private const string ExecutableName = "retdec-decompiler.exe";

    public static BackendInfo Locate(AppSettings? settings = null)
    {
        var candidates = new List<string>();
        AddCandidate(candidates, settings?.RetDecPath);
        AddCandidate(candidates, Environment.GetEnvironmentVariable("SO_DECOMPILER_RETDEC"));

        string baseDirectory = AppContext.BaseDirectory;
        AddCandidate(candidates, Path.Combine(baseDirectory, "backend", "retdec", "bin", ExecutableName));
        AddCandidate(candidates, Path.Combine(baseDirectory, "backend", "retdec", ExecutableName));
        AddCandidate(candidates, Path.Combine(baseDirectory, "backend", "bin", ExecutableName));
        AddCandidate(candidates, Path.Combine(baseDirectory, "retdec", "bin", ExecutableName));
        AddCandidate(candidates, Path.Combine(baseDirectory, "retdec", ExecutableName));
#if DEBUG
        string currentDirectory = Environment.CurrentDirectory;
        AddCandidate(candidates, Path.Combine(currentDirectory, "backend", "retdec", "bin", ExecutableName));
        AddCandidate(candidates, Path.Combine(currentDirectory, "backend", "retdec", ExecutableName));
#endif

        foreach (string root in SearchRoots(baseDirectory))
        {
            AddCandidate(candidates, Path.Combine(root, "vendor", "retdec", "bin", ExecutableName));
            AddCandidate(candidates, Path.Combine(root, "vendor", "retdec", ExecutableName));
            AddCandidate(candidates, Path.Combine(root, "backend", "retdec", "bin", ExecutableName));
            AddCandidate(candidates, Path.Combine(root, "backend", "retdec", ExecutableName));
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(candidate))
            {
                string fullPath = Path.GetFullPath(candidate);
                return new BackendInfo(true, fullPath, Path.GetDirectoryName(fullPath), GetVersion(fullPath));
            }
        }

        string? discovered = DiscoverUnderBackend(Path.Combine(baseDirectory, "backend"));
        if (discovered is not null)
        {
            return new BackendInfo(true, discovered, Path.GetDirectoryName(discovered), GetVersion(discovered));
        }

        return BackendInfo.Missing;
    }

    public static BackendInfo SetCustomPath(string path)
    {
        if (!File.Exists(path) ||
            !Path.GetFileName(path).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            return BackendInfo.Missing;
        }

        string fullPath = Path.GetFullPath(path);
        return new BackendInfo(true, fullPath, Path.GetDirectoryName(fullPath), GetVersion(fullPath));
    }

    private static IEnumerable<string> SearchRoots(string baseDirectory)
    {
        string? current = baseDirectory;
        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(current); depth++)
        {
            yield return current;
            current = Directory.GetParent(current)?.FullName;
        }
    }

    private static void AddCandidate(List<string> candidates, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            candidates.Add(path);
        }
    }

    private static string? DiscoverUnderBackend(string backendDirectory)
    {
        try
        {
            if (!Directory.Exists(backendDirectory))
            {
                return null;
            }

            return Directory
                .EnumerateFiles(backendDirectory, ExecutableName, SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string GetVersion(string executablePath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(executablePath);
            for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(directory); depth++)
            {
                string versionFile = Path.Combine(directory, "version.txt");
                if (File.Exists(versionFile))
                {
                    string version = File.ReadLines(versionFile).FirstOrDefault()?.Trim() ?? string.Empty;
                    if (version.Length > 0)
                    {
                        return version;
                    }
                }

                directory = Directory.GetParent(directory)?.FullName;
            }
        }
        catch
        {
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            if (!string.IsNullOrWhiteSpace(info.FileVersion))
            {
                return $"RetDec {info.FileVersion}";
            }
        }
        catch
        {
        }

        return "RetDec";
    }
}
