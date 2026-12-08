using System.Globalization;
using System.IO;

namespace SoDecompiler.Models;

public sealed class ElfAnalysis
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public required string Sha256 { get; init; }
    public required bool Is64Bit { get; init; }
    public required bool IsLittleEndian { get; init; }
    public required string Architecture { get; init; }
    public required string FileType { get; init; }
    public required string OsAbi { get; init; }
    public required ushort ElfType { get; init; }
    public required ushort Machine { get; init; }
    public required ulong EntryPoint { get; init; }
    public required int SectionCount { get; init; }
    public required int SegmentCount { get; init; }
    public required bool HasDebugInfo { get; init; }
    public string? Soname { get; init; }
    public string? RunPath { get; init; }
    public string? RPath { get; init; }
    public string? BuildId { get; init; }
    public int ImportCount { get; set; }
    public int ExportCount { get; set; }
    public int LocalSymbolCount { get; set; }
    public bool StringsTruncated { get; init; }
    public List<string> NeededLibraries { get; init; } = [];
    public List<SymbolInfo> Symbols { get; init; } = [];
    public List<SectionInfo> Sections { get; init; } = [];
    public List<SegmentInfo> Segments { get; init; } = [];
    public List<StringInfo> Strings { get; init; } = [];
    public List<SecurityProperty> Security { get; init; } = [];
    public CallGraph CallGraph { get; set; } = SoDecompiler.Models.CallGraph.Empty();
    public DateTime AnalyzedAt { get; init; } = DateTime.Now;

    public string FileSizeText => FileSizeFormatter.Format(FileSize);
    public string ElfClassText => Is64Bit ? "ELF64" : "ELF32";
    public string EndiannessText => IsLittleEndian ? "Little Endian" : "Big Endian";
    public string EntryPointHex => FormatAddress(EntryPoint, Is64Bit);
    public string Sha256Short => Sha256.Length > 24 ? $"{Sha256[..24]}…" : Sha256;
    public string ArchitectureLine => $"{ElfClassText} · {EndiannessText}";
    public string SymbolSummary => $"{ImportCount} 个导入 · {ExportCount} 个导出";
    public string DependencySummary => $"{NeededLibraries.Count} 个动态依赖";

    public static string FormatAddress(ulong value, bool is64Bit) =>
        is64Bit ? $"0x{value:X16}" : $"0x{value:X8}";
}

public sealed class SymbolInfo
{
    public required string Name { get; init; }
    public required string Direction { get; init; }
    public required string DirectionKey { get; init; }
    public required string TypeName { get; init; }
    public required string Binding { get; init; }
    public required string Visibility { get; init; }
    public required ulong Value { get; init; }
    public required ulong Size { get; init; }
    public required bool Is64Bit { get; init; }
    public required string Source { get; init; }

    public string Address => Value == 0 ? "—" : ElfAnalysis.FormatAddress(Value, Is64Bit);
    public string SizeText => Size == 0 ? "—" : Size.ToString("N0", CultureInfo.CurrentCulture);
    public string SearchText => $"{Name} {Direction} {TypeName} {Binding}".ToLowerInvariant();
}

public sealed class SectionInfo
{
    public required int Index { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public required string Flags { get; init; }
    public required ulong Address { get; init; }
    public required ulong Offset { get; init; }
    public required ulong Size { get; init; }
    public required bool Is64Bit { get; init; }

    public string AddressText => Address == 0 ? "—" : ElfAnalysis.FormatAddress(Address, Is64Bit);
    public string OffsetText => $"0x{Offset:X}";
    public string SizeText => Size.ToString("N0", CultureInfo.CurrentCulture);
}

public sealed class SegmentInfo
{
    public required int Index { get; init; }
    public required string Type { get; init; }
    public required string Flags { get; init; }
    public required ulong Offset { get; init; }
    public required ulong VirtualAddress { get; init; }
    public required ulong FileSize { get; init; }
    public required ulong MemorySize { get; init; }
    public required ulong Alignment { get; init; }
    public required bool Is64Bit { get; init; }

    public string VirtualAddressText => ElfAnalysis.FormatAddress(VirtualAddress, Is64Bit);
    public string OffsetText => $"0x{Offset:X}";
    public string FileSizeText => FileSize.ToString("N0", CultureInfo.CurrentCulture);
    public string MemorySizeText => MemorySize.ToString("N0", CultureInfo.CurrentCulture);
}

public sealed class StringInfo
{
    public required long Offset { get; init; }
    public required string Section { get; init; }
    public required string Text { get; init; }

    public string OffsetText => $"0x{Offset:X}";
    public string SearchText => Text.ToLowerInvariant();
}

public sealed class SecurityProperty
{
    public required string Name { get; init; }
    public required string Value { get; init; }
    public required string Detail { get; init; }
    public required string Level { get; init; }
}

public sealed record BackendInfo(
    bool IsReady,
    string? ExecutablePath,
    string? Directory,
    string Version)
{
    public static BackendInfo Missing { get; } = new(false, null, null, "未配置");

    public string StatusText => IsReady ? "RetDec 已就绪" : "未找到反编译内核";
}

public static class FileSizeFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB"];

    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "—";
        }

        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes:N0} B"
            : $"{value:0.##} {Units[unit]}";
    }
}
