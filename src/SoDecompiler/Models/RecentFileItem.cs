using System.Buffers.Binary;
using System.IO;

namespace SoDecompiler.Models;

public sealed class RecentFileItem
{
    public RecentFileItem(string fullPath, DateTimeOffset lastOpenedAt, bool? lastAnalysisSucceeded)
    {
        FullPath = fullPath;
        string fileName = Path.GetFileName(fullPath);
        FileName = string.IsNullOrWhiteSpace(fileName) ? fullPath : fileName;
        Location = Path.GetDirectoryName(fullPath) ?? string.Empty;
        LastOpenedText = FormatLastOpened(lastOpenedAt);
        KindBadge = DetectKind(fullPath);
        StatusText = lastAnalysisSucceeded switch
        {
            true => "解析成功",
            false => "解析失败",
            _ => string.Empty
        };
        IsFailed = lastAnalysisSucceeded == false;
    }

    public string FullPath { get; }
    public string FileName { get; }
    public string Location { get; }
    public string LastOpenedText { get; }
    public string KindBadge { get; }
    public string StatusText { get; }
    public bool IsFailed { get; }

    private static string DetectKind(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[8];
            int read = stream.Read(header);
            if (read == header.Length && header.SequenceEqual("IFIXPKG1"u8))
            {
                return "IFX";
            }

            if (read >= 4 && header[0] == 0x7f && header[1] == (byte)'E' &&
                header[2] == (byte)'L' && header[3] == (byte)'F')
            {
                return "ELF";
            }

            if (read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z' &&
                stream.Length >= 64)
            {
                stream.Position = 0x3C;
                Span<byte> peOffsetBytes = stackalloc byte[4];
                if (stream.Read(peOffsetBytes) == 4)
                {
                    int peOffset = BinaryPrimitives.ReadInt32LittleEndian(peOffsetBytes);
                    if (peOffset >= 0 && peOffset <= stream.Length - 4)
                    {
                        stream.Position = peOffset;
                        Span<byte> signature = stackalloc byte[4];
                        if (stream.Read(signature) == 4 &&
                            signature[0] == (byte)'P' && signature[1] == (byte)'E' &&
                            signature[2] == 0 && signature[3] == 0)
                        {
                            return "PE";
                        }
                    }
                }
            }

            return "BIN";
        }
        catch
        {
            return "BIN";
        }
    }

    private static string FormatLastOpened(DateTimeOffset lastOpenedAt)
    {
        if (lastOpenedAt == default)
        {
            return "此前打开";
        }

        DateTime opened = lastOpenedAt.LocalDateTime;
        DateTime now = DateTime.Now;
        TimeSpan elapsed = now - opened;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "刚刚";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"{(int)elapsed.TotalMinutes} 分钟前";
        }

        if (opened.Date == now.Date)
        {
            return $"今天 {opened:HH:mm}";
        }

        if (opened.Date == now.Date.AddDays(-1))
        {
            return $"昨天 {opened:HH:mm}";
        }

        return opened.Year == now.Year
            ? opened.ToString("MM-dd")
            : opened.ToString("yyyy-MM-dd");
    }
}
