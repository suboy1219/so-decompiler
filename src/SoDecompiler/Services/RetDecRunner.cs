using System.Diagnostics;
using System.IO;
using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public sealed record DecompileResult(
    bool Success,
    int ExitCode,
    string? OutputPath,
    string Log,
    TimeSpan Duration);

public sealed class RetDecRunner
{
    public async Task<DecompileResult> DecompileAsync(
        string inputPath,
        string outputPath,
        BackendInfo backend,
        IProgress<string>? progress,
        CancellationToken cancellationToken,
        string? selectRange = null,
        bool decodeOnly = false)
    {
        if (!backend.IsReady || string.IsNullOrWhiteSpace(backend.ExecutablePath))
        {
            throw new InvalidOperationException("RetDec 后端未配置。");
        }

        string? workingDirectory = backend.Directory;
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            throw new DirectoryNotFoundException("RetDec 后端目录不存在。");
        }

        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new InvalidOperationException("输出路径无效。");
        }

        string finalOutputPath = Path.GetFullPath(outputPath);
        outputDirectory = Path.GetDirectoryName(finalOutputPath)!;
        Directory.CreateDirectory(outputDirectory);
        if (File.Exists(finalOutputPath))
        {
            File.Delete(finalOutputPath);
        }

        string stagingRoot = GetStagingRoot();
        string stagingDirectory = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        string stagedInput = Path.Combine(stagingDirectory, "input" + GetStagedExtension(inputPath));
        string stagedOutput = Path.Combine(stagingDirectory, "result.c");

        var startInfo = new ProcessStartInfo
        {
            FileName = backend.ExecutablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(stagedOutput);
        startInfo.ArgumentList.Add("--disable-static-code-detection");
        startInfo.ArgumentList.Add("--cleanup");
        if (decodeOnly)
        {
            startInfo.ArgumentList.Add("--select-decode-only");
            startInfo.ArgumentList.Add("--keep-unreachable-funcs");
        }

        if (!string.IsNullOrWhiteSpace(selectRange))
        {
            startInfo.ArgumentList.Add("--select-ranges");
            startInfo.ArgumentList.Add(selectRange);
        }

        startInfo.ArgumentList.Add(stagedInput);

        progress?.Report($"启动 {Path.GetFileName(backend.ExecutablePath)}");
        progress?.Report($"输入：{inputPath}");
        progress?.Report($"输出：{finalOutputPath}");
        if (!string.IsNullOrWhiteSpace(selectRange))
        {
            progress?.Report($"仅反编译区间：{selectRange}");
        }

        var log = new StringBuilder();
        var logLock = new object();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await CopyFileAsync(inputPath, stagedInput, cancellationToken).ConfigureAwait(false);

            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            if (!process.Start())
            {
                throw new InvalidOperationException("无法启动 RetDec 进程。");
            }

            Task pumpOutput = PumpAsync(process.StandardOutput, string.Empty, log, logLock, progress);
            Task pumpError = PumpAsync(process.StandardError, "[stderr] ", log, logLock, progress);

            using var cancellationRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            });

            bool cancelled = false;
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            }

            await Task.WhenAll(pumpOutput, pumpError).ConfigureAwait(false);
            stopwatch.Stop();

            if (cancelled)
            {
                progress?.Report("反编译已取消。");
                throw new OperationCanceledException(cancellationToken);
            }

            int exitCode = process.ExitCode;
            string? stagedC = FindOutputFile(stagedOutput, stagingDirectory);
            string? actualOutput = null;
            if (exitCode == 0 && stagedC is not null)
            {
                actualOutput = CopyGeneratedFiles(stagedC, stagingDirectory, finalOutputPath);
            }

            bool success = exitCode == 0 && actualOutput is not null;
            progress?.Report(success
                ? $"RetDec 已完成，用时 {stopwatch.Elapsed.TotalSeconds:0.0} 秒。"
                : $"RetDec 退出码 {exitCode}，未生成预期输出。");

            lock (logLock)
            {
                if (actualOutput is not null)
                {
                    log.AppendLine($"输出文件：{actualOutput}");
                }
            }

            return new DecompileResult(success, exitCode, actualOutput, log.ToString(), stopwatch.Elapsed);
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory, stagingRoot);
        }
    }

    private static async Task PumpAsync(
        StreamReader reader,
        string prefix,
        StringBuilder log,
        object logLock,
        IProgress<string>? progress)
    {
        while (true)
        {
            string? line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (line.Length == 0)
            {
                continue;
            }

            string display = prefix + line;
            lock (logLock)
            {
                if (log.Length < 2_000_000)
                {
                    log.AppendLine(display);
                }
            }

            progress?.Report(display);
        }
    }

    private static string? FindOutputFile(string expectedPath, string outputDirectory)
    {
        if (File.Exists(expectedPath))
        {
            return expectedPath;
        }

        string expectedName = Path.GetFileNameWithoutExtension(expectedPath);
        try
        {
            return Directory
                .EnumerateFiles(outputDirectory, "*.c", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault(path =>
                    Path.GetFileNameWithoutExtension(path)
                        .StartsWith(expectedName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static string CopyGeneratedFiles(string stagedC, string stagingDirectory, string finalOutputPath)
    {
        string? finalDirectory = Path.GetDirectoryName(finalOutputPath);
        if (string.IsNullOrWhiteSpace(finalDirectory))
        {
            throw new InvalidOperationException("输出路径无效。");
        }

        Directory.CreateDirectory(finalDirectory);
        File.Copy(stagedC, finalOutputPath, true);
        string baseName = Path.GetFileNameWithoutExtension(finalOutputPath);
        foreach (string extension in new[] { ".dsm", ".ll", ".bc", ".config.json" })
        {
            string source = Path.Combine(stagingDirectory, "result" + extension);
            if (File.Exists(source))
            {
                File.Copy(source, Path.Combine(finalDirectory, baseName + extension), true);
            }
        }

        return finalOutputPath;
    }

    private static async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 128,
            useAsync: true);
        await using var destination = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 128,
            useAsync: true);
        await source.CopyToAsync(destination, 1024 * 128, cancellationToken).ConfigureAwait(false);
    }

    private static string GetStagingRoot()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoDecompiler", "staging"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "SoDecompiler", "staging"),
            Path.Combine(Path.GetTempPath(), "SoDecompiler", "staging"),
            Path.Combine(AppContext.BaseDirectory, ".staging")
        };

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(candidate) || !IsAsciiPath(candidate))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch
            {
            }
        }

        throw new InvalidOperationException("无法创建 RetDec 所需的 ASCII 临时工作目录。");
    }

    private static bool IsAsciiPath(string path) => path.All(character => character < 128);

    private static string GetStagedExtension(string inputPath) =>
        Path.GetExtension(inputPath).ToLowerInvariant() switch
        {
            ".dll" => ".dll",
            ".exe" => ".exe",
            ".sys" => ".sys",
            ".efi" => ".efi",
            _ => ".so"
        };

    private static void TryDeleteDirectory(string directory, string allowedRoot)
    {
        try
        {
            string fullDirectory = Path.GetFullPath(directory);
            string fullRoot = Path.GetFullPath(allowedRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            if (!fullDirectory.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (Directory.Exists(fullDirectory))
                    {
                        Directory.Delete(fullDirectory, recursive: true);
                    }

                    return;
                }
                catch when (attempt < 2)
                {
                    Thread.Sleep(120);
                }
            }
        }
        catch
        {
        }
    }
}
