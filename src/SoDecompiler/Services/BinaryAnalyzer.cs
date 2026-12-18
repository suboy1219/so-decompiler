using System.Buffers.Binary;
using System.IO;

namespace SoDecompiler.Services;

public static class BinaryAnalyzer
{
    public const int MaxFileSize = 512 * 1024 * 1024;

    public static Task<Models.BinaryAnalysis> AnalyzeAsync(string path, CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("文件不存在。", path);
        }

        if (fileInfo.Length == 0)
        {
            throw new InvalidDataException("文件为空。");
        }

        if (fileInfo.Length > MaxFileSize)
        {
            throw new InvalidDataException("文件超过 512 MB，暂不支持分析。");
        }

        Span<byte> header = stackalloc byte[4];
        int read;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            read = stream.Read(header);
        }

        if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
        {
            return PeAnalyzer.AnalyzeAsync(path, cancellationToken);
        }

        if (read >= 4 && header[0] == 0x7f && header[1] == (byte)'E' &&
            header[2] == (byte)'L' && header[3] == (byte)'F')
        {
            return ElfAnalyzer.AnalyzeAsync(path, cancellationToken);
        }

        throw new InvalidDataException("不是有效的 ELF 或 PE（DLL/EXE）文件。");
    }
}
