using System.Diagnostics;
using System.IO;
using System.Text;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;

namespace SoDecompiler.Services;

public sealed class DotNetDecompiler
{
    public async Task<DecompileResult> DecompileAsync(
        string inputPath,
        string outputPath,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var log = new StringBuilder();
        string fullInput = Path.GetFullPath(inputPath);
        string fullOutput = Path.GetFullPath(outputPath);
        string? outputDirectory = Path.GetDirectoryName(fullOutput);
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new InvalidOperationException("输出路径无效。");
        }

        Directory.CreateDirectory(outputDirectory);
        TryDeleteFile(fullOutput);

        void Report(string message)
        {
            log.AppendLine(message);
            progress?.Report(message);
        }

        try
        {
            Report($"开始反编译 .NET 程序集：{Path.GetFileName(fullInput)}");
            Report("使用内置 ILSpy / ICSharpCode.Decompiler 引擎还原 C# 代码…");

            string code = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? targetFramework = DetectTargetFramework(fullInput);
                if (!string.IsNullOrWhiteSpace(targetFramework))
                {
                    Report($"目标框架：{targetFramework}");
                }

                var settings = new DecompilerSettings
                {
                    ShowXmlDocumentation = true,
                    UseDebugSymbols = true
                };
                var resolver = new UniversalAssemblyResolver(
                    fullInput,
                    throwOnError: false,
                    targetFramework);
                var decompiler = new CSharpDecompiler(fullInput, resolver, settings);
                cancellationToken.ThrowIfCancellationRequested();
                string result = decompiler.DecompileWholeModuleAsString();
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }, cancellationToken).ConfigureAwait(false);

            await File.WriteAllTextAsync(fullOutput, code, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            stopwatch.Stop();
            Report($"C# 反编译完成：{code.Length:N0} 个字符，用时 {stopwatch.Elapsed.TotalSeconds:0.0} 秒。");
            return new DecompileResult(true, 0, fullOutput, log.ToString(), stopwatch.Elapsed);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(fullOutput);
            throw;
        }
        catch (Exception exception)
        {
            TryDeleteFile(fullOutput);
            stopwatch.Stop();
            string message = $"C# 反编译失败：{exception.Message}";
            Report(message);
            log.AppendLine(exception.ToString());
            return new DecompileResult(false, -1, null, log.ToString(), stopwatch.Elapsed);
        }
    }

    private static string? DetectTargetFramework(string inputPath)
    {
        try
        {
            using var module = new PEFile(inputPath);
            TargetFramework framework = TargetServices.DetectTargetFramework(module);
            if (string.IsNullOrWhiteSpace(framework.Identifier))
            {
                return null;
            }

            return $"{framework.Identifier},Version={framework.VersionString}" +
                   (string.IsNullOrWhiteSpace(framework.Profile)
                       ? string.Empty
                       : $",Profile={framework.Profile}");
        }
        catch
        {
            return null;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
