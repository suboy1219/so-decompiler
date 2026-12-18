using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class ElfAnalyzer
{
    private const int MaxFileSize = 512 * 1024 * 1024;
    private const int MaxSymbols = 200_000;
    private const int MaxStrings = 30_000;
    private const int MaxStringLength = 400;

    private const uint ShtProgBits = 1;
    private const uint ShtSymTab = 2;
    private const uint ShtStrTab = 3;
    private const uint ShtDynamic = 6;
    private const uint ShtNote = 7;
    private const uint ShtNoBits = 8;
    private const uint ShtDynSym = 11;

    private const uint PtLoad = 1;
    private const uint PtDynamic = 2;
    private const uint PtInterp = 3;
    private const uint PtNote = 4;
    private const uint PtGnuStack = 0x6474e551;
    private const uint PtGnuRelro = 0x6474e552;

    private const ulong DtNull = 0;
    private const ulong DtNeeded = 1;
    private const ulong DtHash = 4;
    private const ulong DtStrtab = 5;
    private const ulong DtSymtab = 6;
    private const ulong DtStrsz = 10;
    private const ulong DtSoname = 14;
    private const ulong DtRpath = 15;
    private const ulong DtTextRel = 22;
    private const ulong DtBindNow = 24;
    private const ulong DtRunpath = 29;
    private const ulong DtFlags = 30;
    private const ulong DtGnuHash = 0x6ffffef5;
    private const ulong DtFlags1 = 0x6ffffffb;

    public static async Task<BinaryAnalysis> AnalyzeAsync(string path, CancellationToken cancellationToken)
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

        byte[] data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return await Task.Run(() => Analyze(path, fileInfo.Length, data, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private static BinaryAnalysis Analyze(string path, long fileSize, byte[] data, CancellationToken cancellationToken)
    {
        if (data.Length < 52 ||
            data[0] != 0x7f ||
            data[1] != (byte)'E' ||
            data[2] != (byte)'L' ||
            data[3] != (byte)'F')
        {
            throw new InvalidDataException("不是有效的 ELF 文件。");
        }

        int elfClass = data[4];
        int dataEncoding = data[5];
        if (elfClass is not (1 or 2))
        {
            throw new InvalidDataException("未知的 ELF 位宽。");
        }

        if (dataEncoding is not (1 or 2))
        {
            throw new InvalidDataException("未知的 ELF 字节序。");
        }

        bool is64Bit = elfClass == 2;
        bool littleEndian = dataEncoding == 1;
        var reader = new ElfReader(data, littleEndian);
        int minimumHeaderSize = is64Bit ? 64 : 52;
        if (data.Length < minimumHeaderSize)
        {
            throw new InvalidDataException("ELF 文件头不完整。");
        }

        ushort elfType = reader.U16(16);
        ushort machine = reader.U16(18);
        ulong entryPoint = is64Bit ? reader.U64(24) : reader.U32(24);
        ulong sectionHeaderOffset = is64Bit ? reader.U64(40) : reader.U32(32);
        int sectionEntrySize = is64Bit ? reader.U16(58) : reader.U16(46);
        int rawSectionCount = is64Bit ? reader.U16(60) : reader.U16(48);
        int sectionNameIndex = is64Bit ? reader.U16(62) : reader.U16(50);

        var rawSections = ReadSections(reader, sectionHeaderOffset, sectionEntrySize, rawSectionCount, is64Bit);
        ReadSectionNames(reader, rawSections, sectionNameIndex);

        var segments = ReadSegments(reader, is64Bit, cancellationToken);
        var dynamic = ReadDynamic(reader, rawSections, segments, is64Bit, cancellationToken);
        var symbols = ReadSymbols(reader, rawSections, segments, dynamic, is64Bit, cancellationToken);

        var imports = symbols.Where(s => s.DirectionKey == "import").ToList();
        var exports = symbols.Where(s => s.DirectionKey == "export").ToList();
        var locals = symbols.Where(s => s.DirectionKey == "local").ToList();

        var strings = ExtractStrings(reader, rawSections, cancellationToken, out bool stringsTruncated);
        string? buildId = ReadBuildId(reader, rawSections);
        var security = BuildSecurityProperties(
            elfType,
            segments,
            dynamic,
            symbols,
            rawSections);

        bool hasDebugInfo = rawSections.Any(s =>
            s.Name.StartsWith(".debug_", StringComparison.Ordinal) && s.Size > 0);

        var neededLibraries = dynamic.NeededLibraries
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var sections = rawSections
            .Select(s => new SectionInfo
            {
                Index = s.Index,
                Name = string.IsNullOrEmpty(s.Name) ? $"#{s.Index}" : s.Name,
                Type = DescribeSectionType(s.Type),
                Flags = DescribeSectionFlags(s.Flags),
                Address = s.Address,
                Offset = s.Offset,
                Size = s.Size,
                Is64Bit = is64Bit
            })
            .ToList();

        string sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        var analysis = new BinaryAnalysis
        {
            FilePath = path,
            FileName = Path.GetFileName(path),
            FileSize = fileSize,
            Sha256 = sha256,
            BinaryFormat = "ELF",
            Is64Bit = is64Bit,
            IsLittleEndian = littleEndian,
            Architecture = DescribeArchitecture(machine, is64Bit),
            FileType = DescribeFileType(elfType, segments),
            OsAbi = DescribeOsAbi(data[7]),
            ElfType = elfType,
            Machine = machine,
            EntryPoint = entryPoint,
            SectionCount = rawSections.Count,
            SegmentCount = segments.Count,
            HasDebugInfo = hasDebugInfo,
            Soname = dynamic.Soname,
            RunPath = dynamic.RunPath,
            RPath = dynamic.RPath,
            BuildId = buildId,
            ImportCount = imports.Count,
            ExportCount = exports.Count,
            LocalSymbolCount = locals.Count,
            StringsTruncated = stringsTruncated,
            NeededLibraries = neededLibraries,
            Symbols = symbols,
            Sections = sections,
            Segments = segments,
            Strings = strings,
            Security = security
        };
        analysis.CallGraph = CallGraphAnalyzer.Build(data, analysis, cancellationToken);
        return analysis;
    }

    private static List<RawSection> ReadSections(
        ElfReader reader,
        ulong sectionHeaderOffset,
        int sectionEntrySize,
        int rawSectionCount,
        bool is64Bit)
    {
        var sections = new List<RawSection>();
        int minimumEntrySize = is64Bit ? 64 : 40;
        if (sectionHeaderOffset == 0 || sectionEntrySize < minimumEntrySize)
        {
            return sections;
        }

        if (!reader.CanRead(sectionHeaderOffset, sectionEntrySize))
        {
            throw new InvalidDataException("ELF 节表位置越界。");
        }

        int sectionCount = rawSectionCount;
        if (sectionCount == 0)
        {
            var first = ReadSectionAt(reader, sectionHeaderOffset, is64Bit);
            sectionCount = checked((int)Math.Min(first.Size, 65_535));
        }

        if (sectionCount < 0 || sectionCount > 65_535)
        {
            throw new InvalidDataException("ELF 节数量异常。");
        }

        for (int index = 0; index < sectionCount; index++)
        {
            ulong offset = sectionHeaderOffset + (ulong)(index * sectionEntrySize);
            if (!reader.CanRead(offset, minimumEntrySize))
            {
                break;
            }

            var section = ReadSectionAt(reader, offset, is64Bit);
            section.Index = index;
            sections.Add(section);
        }

        return sections;
    }

    private static RawSection ReadSectionAt(ElfReader reader, ulong offset, bool is64Bit)
    {
        var section = new RawSection
        {
            NameOffset = reader.U32(offset)
        };

        if (is64Bit)
        {
            section.Type = reader.U32(offset + 4);
            section.Flags = reader.U64(offset + 8);
            section.Address = reader.U64(offset + 16);
            section.Offset = reader.U64(offset + 24);
            section.Size = reader.U64(offset + 32);
            section.Link = reader.U32(offset + 40);
            section.Info = reader.U32(offset + 44);
            section.Alignment = reader.U64(offset + 48);
            section.EntrySize = reader.U64(offset + 56);
        }
        else
        {
            section.Type = reader.U32(offset + 4);
            section.Flags = reader.U32(offset + 8);
            section.Address = reader.U32(offset + 12);
            section.Offset = reader.U32(offset + 16);
            section.Size = reader.U32(offset + 20);
            section.Link = reader.U32(offset + 24);
            section.Info = reader.U32(offset + 28);
            section.Alignment = reader.U32(offset + 32);
            section.EntrySize = reader.U32(offset + 36);
        }

        return section;
    }

    private static void ReadSectionNames(ElfReader reader, List<RawSection> sections, int sectionNameIndex)
    {
        if (sections.Count == 0)
        {
            return;
        }

        int stringSectionIndex = sectionNameIndex;
        if (stringSectionIndex == 0xffff && sections[0].Link < sections.Count)
        {
            stringSectionIndex = (int)sections[0].Link;
        }

        if (stringSectionIndex < 0 || stringSectionIndex >= sections.Count)
        {
            return;
        }

        var stringSection = sections[stringSectionIndex];
        if (stringSection.Type == ShtNoBits ||
            stringSection.Offset >= (ulong)reader.Length ||
            stringSection.Size == 0)
        {
            return;
        }

        ulong available = Math.Min(stringSection.Size, (ulong)reader.Length - stringSection.Offset);
        foreach (var section in sections)
        {
            if (section.NameOffset >= available)
            {
                continue;
            }

            section.Name = reader.ReadCString(stringSection.Offset + section.NameOffset, 2048);
        }
    }

    private static List<SegmentInfo> ReadSegments(ElfReader reader, bool is64Bit, CancellationToken cancellationToken)
    {
        ulong programHeaderOffset = is64Bit ? reader.U64(32) : reader.U32(28);
        int entrySize = is64Bit ? reader.U16(54) : reader.U16(42);
        int count = is64Bit ? reader.U16(56) : reader.U16(44);
        int minimumEntrySize = is64Bit ? 56 : 32;
        var segments = new List<SegmentInfo>();

        if (programHeaderOffset == 0 || entrySize < minimumEntrySize || count <= 0)
        {
            return segments;
        }

        if (!reader.CanRead(programHeaderOffset, checked((int)((ulong)entrySize * (ulong)count))))
        {
            count = (int)Math.Min((ulong)count, ((ulong)reader.Length - programHeaderOffset) / (ulong)entrySize);
        }

        for (int index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong offset = programHeaderOffset + (ulong)(index * entrySize);
            if (!reader.CanRead(offset, minimumEntrySize))
            {
                break;
            }

            uint type;
            uint flags;
            ulong fileOffset;
            ulong virtualAddress;
            ulong fileSize;
            ulong memorySize;
            ulong alignment;

            if (is64Bit)
            {
                type = reader.U32(offset);
                flags = reader.U32(offset + 4);
                fileOffset = reader.U64(offset + 8);
                virtualAddress = reader.U64(offset + 16);
                fileSize = reader.U64(offset + 32);
                memorySize = reader.U64(offset + 40);
                alignment = reader.U64(offset + 48);
            }
            else
            {
                type = reader.U32(offset);
                fileOffset = reader.U32(offset + 4);
                virtualAddress = reader.U32(offset + 8);
                fileSize = reader.U32(offset + 16);
                memorySize = reader.U32(offset + 20);
                flags = reader.U32(offset + 24);
                alignment = reader.U32(offset + 28);
            }

            segments.Add(new SegmentInfo
            {
                Index = index,
                Type = DescribeSegmentType(type),
                Flags = DescribeSegmentFlags(flags),
                Offset = fileOffset,
                VirtualAddress = virtualAddress,
                FileSize = fileSize,
                MemorySize = memorySize,
                Alignment = alignment,
                Is64Bit = is64Bit
            });
        }

        return segments;
    }

    private static DynamicInfo ReadDynamic(
        ElfReader reader,
        List<RawSection> sections,
        List<SegmentInfo> segments,
        bool is64Bit,
        CancellationToken cancellationToken)
    {
        var result = new DynamicInfo();
        var entries = new List<DynamicEntry>();
        ulong dynamicOffset = 0;
        ulong dynamicSize = 0;
        int entrySize = is64Bit ? 16 : 8;
        var dynamicSection = sections.FirstOrDefault(s => s.Type == ShtDynamic && s.Size > 0);

        if (dynamicSection is not null)
        {
            dynamicOffset = dynamicSection.Offset;
            dynamicSize = dynamicSection.Size;
            if (dynamicSection.EntrySize >= (ulong)entrySize)
            {
                entrySize = (int)Math.Min(dynamicSection.EntrySize, 64);
            }
        }
        else
        {
            var dynamicSegment = segments.FirstOrDefault(s => s.Type == DescribeSegmentType(PtDynamic));
            if (dynamicSegment is not null)
            {
                dynamicOffset = dynamicSegment.Offset;
                dynamicSize = dynamicSegment.FileSize;
            }
        }

        if (dynamicOffset == 0 || dynamicSize == 0 || !reader.CanRead(dynamicOffset, 1))
        {
            return result;
        }

        ulong available = Math.Min(dynamicSize, (ulong)reader.Length - dynamicOffset);
        int maxEntries = (int)Math.Min(available / (ulong)entrySize, 131_072);
        for (int index = 0; index < maxEntries; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong offset = dynamicOffset + (ulong)(index * entrySize);
            if (!reader.CanRead(offset, entrySize))
            {
                break;
            }

            ulong tag = is64Bit ? reader.U64(offset) : reader.U32(offset);
            ulong value = is64Bit ? reader.U64(offset + 8) : reader.U32(offset + 4);
            if (tag == DtNull)
            {
                break;
            }

            entries.Add(new DynamicEntry(tag, value));
        }

        result.Entries = entries;
        result.SymbolTableAddress = entries.FirstOrDefault(e => e.Tag == DtSymtab).Value;
        result.HashAddress = entries.FirstOrDefault(e => e.Tag == DtHash).Value;
        result.GnuHashAddress = entries.FirstOrDefault(e => e.Tag == DtGnuHash).Value;
        result.BindNow = entries.Any(e => e.Tag == DtBindNow) ||
                        entries.Any(e => e.Tag == DtFlags && (e.Value & 0x8) != 0) ||
                        entries.Any(e => e.Tag == DtFlags1 && (e.Value & 0x1) != 0);
        result.TextRelocations = entries.Any(e => e.Tag == DtTextRel) ||
                                 entries.Any(e => e.Tag == DtFlags && (e.Value & 0x4) != 0);

        long stringTableOffset = -1;
        ulong stringTableSize = 0;
        if (dynamicSection is not null && dynamicSection.Link < sections.Count)
        {
            var stringSection = sections[(int)dynamicSection.Link];
            if (stringSection.Type == ShtStrTab && stringSection.Size > 0)
            {
                stringTableOffset = (long)stringSection.Offset;
                stringTableSize = stringSection.Size;
            }
        }

        if (stringTableOffset < 0)
        {
            ulong stringTableAddress = entries.FirstOrDefault(e => e.Tag == DtStrtab).Value;
            stringTableOffset = VirtualAddressToOffset(stringTableAddress, sections, segments);
            stringTableSize = entries.FirstOrDefault(e => e.Tag == DtStrsz).Value;
            if (stringTableOffset >= 0 && stringTableSize == 0)
            {
                stringTableSize = (ulong)reader.Length - (ulong)stringTableOffset;
            }
        }

        result.StringTableOffset = stringTableOffset;
        result.StringTableSize = stringTableSize;
        if (stringTableOffset < 0 || stringTableSize == 0)
        {
            return result;
        }

        foreach (var entry in entries)
        {
            string? value;
            switch (entry.Tag)
            {
                case DtNeeded:
                    value = ReadDynamicString(reader, result, entry.Value);
                    if (!string.IsNullOrEmpty(value))
                    {
                        result.NeededLibraries.Add(value);
                    }
                    break;
                case DtSoname:
                    result.Soname ??= ReadDynamicString(reader, result, entry.Value);
                    break;
                case DtRpath:
                    result.RPath ??= ReadDynamicString(reader, result, entry.Value);
                    break;
                case DtRunpath:
                    result.RunPath ??= ReadDynamicString(reader, result, entry.Value);
                    break;
            }
        }

        return result;
    }

    private static string ReadDynamicString(ElfReader reader, DynamicInfo dynamic, ulong stringOffset)
    {
        if (dynamic.StringTableOffset < 0 || stringOffset >= dynamic.StringTableSize)
        {
            return string.Empty;
        }

        long offset = dynamic.StringTableOffset + (long)stringOffset;
        ulong available = dynamic.StringTableSize - stringOffset;
        if (!reader.CanRead(offset, 1))
        {
            return string.Empty;
        }

        int maxLength = (int)Math.Min(available, 4096);
        return reader.ReadCString((ulong)offset, maxLength);
    }

    private static List<SymbolInfo> ReadSymbols(
        ElfReader reader,
        List<RawSection> sections,
        List<SegmentInfo> segments,
        DynamicInfo dynamic,
        bool is64Bit,
        CancellationToken cancellationToken)
    {
        var symbols = new List<SymbolInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var section in sections
                     .Where(s => (s.Type is ShtDynSym or ShtSymTab) && s.Size > 0)
                     .OrderBy(s => s.Type == ShtDynSym ? 0 : 1))
        {
            if (section.Link >= sections.Count)
            {
                continue;
            }

            var stringSection = sections[(int)section.Link];
            if (stringSection.Type != ShtStrTab || stringSection.Size == 0)
            {
                continue;
            }

            int entrySize = is64Bit ? 24 : 16;
            if (section.EntrySize >= (ulong)entrySize)
            {
                entrySize = checked((int)section.EntrySize);
            }

            int count = checked((int)Math.Min(section.Size / (ulong)entrySize, MaxSymbols));
            ulong tableAvailable = Math.Min(section.Size, (ulong)reader.Length - section.Offset);
            int availableCount = (int)Math.Min((ulong)count, tableAvailable / (ulong)entrySize);
            for (int index = 0; index < availableCount; index++)
            {
                if ((index & 0x3ff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                ulong symbolOffset = section.Offset + (ulong)(index * entrySize);
                if (!reader.CanRead(symbolOffset, entrySize))
                {
                    break;
                }

                uint nameOffset;
                byte info;
                byte other;
                ushort sectionIndex;
                ulong value;
                ulong size;

                if (is64Bit)
                {
                    nameOffset = reader.U32(symbolOffset);
                    info = reader.U8(symbolOffset + 4);
                    other = reader.U8(symbolOffset + 5);
                    sectionIndex = reader.U16(symbolOffset + 6);
                    value = reader.U64(symbolOffset + 8);
                    size = reader.U64(symbolOffset + 16);
                }
                else
                {
                    nameOffset = reader.U32(symbolOffset);
                    value = reader.U32(symbolOffset + 4);
                    size = reader.U32(symbolOffset + 8);
                    info = reader.U8(symbolOffset + 12);
                    other = reader.U8(symbolOffset + 13);
                    sectionIndex = reader.U16(symbolOffset + 14);
                }

                if (nameOffset == 0 || nameOffset >= stringSection.Size)
                {
                    continue;
                }

                string name = reader.ReadCString(stringSection.Offset + nameOffset, 4096);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                int bindingNumber = info >> 4;
                int typeNumber = info & 0x0f;
                if (typeNumber is 3 or 4)
                {
                    continue;
                }

                string direction;
                string directionKey;
                if (sectionIndex == 0)
                {
                    direction = "导入";
                    directionKey = "import";
                }
                else if (bindingNumber is 1 or 2 or 10 && (other & 0x3) is 0 or 3)
                {
                    direction = "导出";
                    directionKey = "export";
                }
                else
                {
                    direction = "本地";
                    directionKey = "local";
                }

                string source = section.Type == ShtDynSym ? "DYNSYM" : "SYMTAB";
                string key = $"{name}|{value}|{directionKey}|{typeNumber}|{bindingNumber}";
                if (!seen.Add(key))
                {
                    continue;
                }

                symbols.Add(new SymbolInfo
                {
                    Name = name,
                    Direction = direction,
                    DirectionKey = directionKey,
                    TypeName = DescribeSymbolType(typeNumber),
                    Binding = DescribeSymbolBinding(bindingNumber),
                    Visibility = DescribeSymbolVisibility(other & 0x3),
                    Value = value,
                    Size = size,
                    Is64Bit = is64Bit,
                    Source = source
                });

                if (symbols.Count >= MaxSymbols)
                {
                    break;
                }
            }

            if (symbols.Count >= MaxSymbols)
            {
                break;
            }
        }

        if (symbols.Count == 0 && dynamic.StringTableOffset >= 0 && dynamic.SymbolTableAddress != 0)
        {
            ReadSymbolsFromHashTable(reader, sections, segments, dynamic, is64Bit, symbols, seen, cancellationToken);
        }

        return symbols
            .OrderBy(s => s.DirectionKey switch
            {
                "import" => 0,
                "export" => 1,
                _ => 2
            })
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static void ReadSymbolsFromHashTable(
        ElfReader reader,
        List<RawSection> sections,
        List<SegmentInfo> segments,
        DynamicInfo dynamic,
        bool is64Bit,
        List<SymbolInfo> symbols,
        HashSet<string> seen,
        CancellationToken cancellationToken)
    {
        if (dynamic.SymbolTableAddress == 0)
        {
            return;
        }

        int symbolCount = 0;
        ulong hashAddress = dynamic.HashAddress;
        long hashOffset = VirtualAddressToOffset(hashAddress, sections, segments);
        if (hashOffset >= 0 && reader.CanRead(hashOffset, 8))
        {
            symbolCount = (int)Math.Min(reader.U32((ulong)hashOffset + 4), MaxSymbols);
        }

        if (symbolCount <= 1 && dynamic.GnuHashAddress != 0)
        {
            symbolCount = ReadGnuHashSymbolCount(reader, sections, segments, dynamic.GnuHashAddress, is64Bit);
        }

        if (symbolCount <= 1)
        {
            return;
        }

        long symbolOffset = VirtualAddressToOffset(dynamic.SymbolTableAddress, sections, segments);
        if (symbolOffset < 0)
        {
            return;
        }

        int entrySize = is64Bit ? 24 : 16;
        for (int index = 0; index < symbolCount; index++)
        {
            if ((index & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ulong offset = (ulong)symbolOffset + (ulong)(index * entrySize);
            if (!reader.CanRead(offset, entrySize))
            {
                break;
            }

            uint nameOffset = reader.U32(offset);
            if (nameOffset == 0)
            {
                continue;
            }

            string name = ReadDynamicString(reader, dynamic, nameOffset);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            byte info = reader.U8(offset + (is64Bit ? 4UL : 12UL));
            byte other = reader.U8(offset + (is64Bit ? 5UL : 13UL));
            ushort sectionIndex = reader.U16(offset + (is64Bit ? 6UL : 14UL));
            ulong value = is64Bit ? reader.U64(offset + 8UL) : reader.U32(offset + 4UL);
            ulong size = is64Bit ? reader.U64(offset + 16UL) : reader.U32(offset + 8UL);
            int bindingNumber = info >> 4;
            int typeNumber = info & 0x0f;
            if (typeNumber is 3 or 4)
            {
                continue;
            }

            string direction;
            string directionKey;
            if (sectionIndex == 0)
            {
                direction = "导入";
                directionKey = "import";
            }
            else if (bindingNumber is 1 or 2 or 10 && (other & 0x3) is 0 or 3)
            {
                direction = "导出";
                directionKey = "export";
            }
            else
            {
                direction = "本地";
                directionKey = "local";
            }

            string key = $"{name}|{value}|{directionKey}|{typeNumber}|{bindingNumber}";
            if (!seen.Add(key))
            {
                continue;
            }

            symbols.Add(new SymbolInfo
            {
                Name = name,
                Direction = direction,
                DirectionKey = directionKey,
                TypeName = DescribeSymbolType(typeNumber),
                Binding = DescribeSymbolBinding(bindingNumber),
                Visibility = DescribeSymbolVisibility(other & 0x3),
                Value = value,
                Size = size,
                Is64Bit = is64Bit,
                Source = "DYNSYM"
            });
        }
    }

    private static int ReadGnuHashSymbolCount(
        ElfReader reader,
        List<RawSection> sections,
        List<SegmentInfo> segments,
        ulong gnuHashAddress,
        bool is64Bit)
    {
        long hashOffset = VirtualAddressToOffset(gnuHashAddress, sections, segments);
        if (hashOffset < 0 || !reader.CanRead(hashOffset, 16))
        {
            return 0;
        }

        uint bucketCount = reader.U32((ulong)hashOffset);
        uint symbolOffset = reader.U32((ulong)hashOffset + 4);
        uint bloomCount = reader.U32((ulong)hashOffset + 8);
        if (bucketCount == 0 || bucketCount > 1_000_000 || bloomCount > 1_000_000 || symbolOffset > MaxSymbols)
        {
            return 0;
        }

        ulong bloomBytes = (is64Bit ? 8UL : 4UL) * bloomCount;
        ulong bucketsOffset = (ulong)hashOffset + 16 + bloomBytes;
        ulong bucketsBytes = 4UL * bucketCount;
        if (!reader.CanRead(bucketsOffset, checked((int)bucketsBytes)))
        {
            return 0;
        }

        int maxSymbol = (int)symbolOffset;
        for (uint bucketIndex = 0; bucketIndex < bucketCount; bucketIndex++)
        {
            uint firstSymbol = reader.U32(bucketsOffset + (ulong)bucketIndex * 4);
            if (firstSymbol == 0 || firstSymbol < symbolOffset)
            {
                continue;
            }

            int index = (int)Math.Min(firstSymbol, MaxSymbols);
            ulong chainOffset = bucketsOffset + bucketsBytes + (ulong)(firstSymbol - symbolOffset) * 4;
            while (index < MaxSymbols)
            {
                if (!reader.CanRead(chainOffset, 4))
                {
                    return maxSymbol;
                }

                uint chainValue = reader.U32(chainOffset);
                maxSymbol = Math.Max(maxSymbol, index + 1);
                if ((chainValue & 1) != 0)
                {
                    break;
                }

                index++;
                chainOffset += 4;
            }
        }

        return maxSymbol;
    }

    private static List<StringInfo> ExtractStrings(
        ElfReader reader,
        List<RawSection> sections,
        CancellationToken cancellationToken,
        out bool truncated)
    {
        var strings = new List<StringInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        truncated = false;

        IReadOnlyList<RawSection> scanSections = sections;
        if (sections.Count == 0)
        {
            scanSections =
            [
                new RawSection
                {
                    Type = ShtProgBits,
                    Offset = 0,
                    Size = (ulong)reader.Length,
                    Name = "(file)"
                }
            ];
        }

        foreach (var section in scanSections)
        {
            if (strings.Count >= MaxStrings)
            {
                truncated = true;
                break;
            }

            if (section.Type is not (ShtProgBits or ShtStrTab) ||
                section.Size < 4 ||
                section.Size > 64 * 1024 * 1024 ||
                (section.Flags & 0x4) != 0 ||
                section.Offset >= (ulong)reader.Length)
            {
                continue;
            }

            int length = (int)Math.Min(section.Size, (ulong)reader.Length - section.Offset);
            int position = 0;
            while (position < length && strings.Count < MaxStrings)
            {
                if ((position & 0x3fff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int relativeStart = position;
                int zeroIndex = Array.IndexOf(reader.Data, (byte)0, (int)section.Offset + position, length - position);
                int relativeEnd = zeroIndex < 0 ? length : zeroIndex - (int)section.Offset;
                int stringLength = relativeEnd - relativeStart;

                if (stringLength is >= 4 and <= MaxStringLength)
                {
                    TryAddString(reader, section, relativeStart, stringLength, strings, seen);
                }

                if (zeroIndex < 0)
                {
                    break;
                }

                position = Math.Max(relativeEnd + 1, position + 1);
            }
        }

        if (strings.Count >= MaxStrings)
        {
            truncated = true;
        }

        return strings;
    }

    private static void TryAddString(
        ElfReader reader,
        RawSection section,
        int relativeStart,
        int length,
        List<StringInfo> strings,
        HashSet<string> seen)
    {
        var span = reader.Data.AsSpan((int)section.Offset + relativeStart, length);
        while (!span.IsEmpty && span[0] is (byte)'\t' or (byte)' ')
        {
            span = span[1..];
        }

        while (!span.IsEmpty && span[^1] is (byte)'\t' or (byte)' ')
        {
            span = span[..^1];
        }

        if (span.Length < 4)
        {
            return;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return;
        }

        bool hasContent = false;
        foreach (char character in text)
        {
            if (char.IsControl(character) && character is not ('\t' or '\r' or '\n'))
            {
                return;
            }

            if (char.IsLetterOrDigit(character))
            {
                hasContent = true;
            }
        }

        if (!hasContent || !seen.Add(text))
        {
            return;
        }

        strings.Add(new StringInfo
        {
            Offset = (long)section.Offset + relativeStart,
            Section = string.IsNullOrEmpty(section.Name) ? "—" : section.Name,
            Text = text
        });
    }

    private static string? ReadBuildId(ElfReader reader, List<RawSection> sections)
    {
        var noteSections = sections
            .Where(s => s.Type == ShtNote && s.Size >= 16 && s.Offset < (ulong)reader.Length)
            .OrderBy(s => s.Name.Equals(".note.gnu.build-id", StringComparison.Ordinal) ? 0 : 1)
            .ToList();

        foreach (var section in noteSections)
        {
            int noteBytes = (int)Math.Min(section.Size, (ulong)reader.Length - section.Offset);
            int position = 0;
            while (position + 12 <= noteBytes)
            {
                ulong noteOffset = section.Offset + (ulong)position;
                uint nameSize = reader.U32(noteOffset);
                uint descriptorSize = reader.U32(noteOffset + 4);
                uint type = reader.U32(noteOffset + 8);
                int namePadded = checked((int)((nameSize + 3) & ~3u));
                int descriptorPadded = checked((int)((descriptorSize + 3) & ~3u));
                int total = 12 + namePadded + descriptorPadded;
                if (nameSize > 1024 || descriptorSize > 4096 || total <= 0 || position + total > noteBytes)
                {
                    break;
                }

                string name = reader.ReadCString(noteOffset + 12, (int)nameSize);
                if (name == "GNU" && type == 3 && descriptorSize > 0)
                {
                    ulong descriptorOffset = noteOffset + 12 + (ulong)namePadded;
                    return Convert.ToHexString(reader.Slice(descriptorOffset, (int)descriptorSize)).ToLowerInvariant();
                }

                position += total;
            }
        }

        return null;
    }

    private static List<SecurityProperty> BuildSecurityProperties(
        ushort elfType,
        List<SegmentInfo> segments,
        DynamicInfo dynamic,
        List<SymbolInfo> symbols,
        List<RawSection> sections)
    {
        var properties = new List<SecurityProperty>();
        bool hasRelro = segments.Any(s => s.Type == DescribeSegmentType(PtGnuRelro));
        bool bindNow = dynamic.BindNow;

        if (hasRelro && bindNow)
        {
            properties.Add(new SecurityProperty
            {
                Name = "RELRO",
                Value = "Full",
                Detail = "GOT 在启动后只读，并启用立即绑定。",
                Level = "good"
            });
        }
        else if (hasRelro)
        {
            properties.Add(new SecurityProperty
            {
                Name = "RELRO",
                Value = "Partial",
                Detail = "存在 GNU_RELRO，但未启用 BIND_NOW。",
                Level = "warn"
            });
        }
        else
        {
            properties.Add(new SecurityProperty
            {
                Name = "RELRO",
                Value = "None",
                Detail = "未发现 GNU_RELRO 段。",
                Level = "warn"
            });
        }

        var gnuStack = segments.FirstOrDefault(s => s.Type == DescribeSegmentType(PtGnuStack));
        if (gnuStack is null)
        {
            properties.Add(new SecurityProperty
            {
                Name = "NX",
                Value = "未声明",
                Detail = "未发现 GNU_STACK 段，无法从 ELF 元数据判断栈执行属性。",
                Level = "info"
            });
        }
        else if (gnuStack.Flags.Contains('X'))
        {
            properties.Add(new SecurityProperty
            {
                Name = "NX",
                Value = "Executable Stack",
                Detail = "GNU_STACK 标记为可执行，存在风险。",
                Level = "bad"
            });
        }
        else
        {
            properties.Add(new SecurityProperty
            {
                Name = "NX",
                Value = "Enabled",
                Detail = "GNU_STACK 未标记为可执行。",
                Level = "good"
            });
        }

        bool canary = symbols.Any(s =>
            s.Name.Equals("__stack_chk_fail", StringComparison.Ordinal) ||
            s.Name.Equals("__stack_chk_guard", StringComparison.Ordinal));
        properties.Add(new SecurityProperty
        {
            Name = "Stack Canary",
            Value = canary ? "Detected" : "Not Detected",
            Detail = canary ? "发现栈保护检查函数引用。" : "未在动态符号中发现栈保护检查函数。",
            Level = canary ? "good" : "info"
        });

        bool fortify = symbols.Any(s =>
            s.Name.StartsWith("__", StringComparison.Ordinal) &&
            s.Name.EndsWith("_chk", StringComparison.Ordinal));
        properties.Add(new SecurityProperty
        {
            Name = "FORTIFY",
            Value = fortify ? "Detected" : "Not Detected",
            Detail = fortify ? "发现 _chk 系列安全函数引用。" : "未发现 FORTIFY 安全函数引用。",
            Level = fortify ? "good" : "info"
        });

        if (elfType == 3)
        {
            bool isPie = segments.Any(s => s.Type == DescribeSegmentType(PtInterp));
            properties.Add(new SecurityProperty
            {
                Name = isPie ? "PIE" : "PIC",
                Value = isPie ? "Enabled" : "Shared Object",
                Detail = isPie ? "ET_DYN 且包含 PT_INTERP，属于位置无关可执行文件。" : "ET_DYN 共享库，代码使用位置无关寻址。",
                Level = "good"
            });
        }
        else if (elfType == 2)
        {
            properties.Add(new SecurityProperty
            {
                Name = "PIE",
                Value = "Disabled",
                Detail = "ET_EXEC 固定地址可执行文件。",
                Level = "warn"
            });
        }

        bool stripped = !sections.Any(s => s.Type == ShtSymTab && s.Size > 0);
        properties.Add(new SecurityProperty
        {
            Name = "Symbols",
            Value = stripped ? "Stripped" : "Present",
            Detail = stripped ? "未发现 .symtab，内部符号已被剥离。" : "保留 .symtab 符号表。",
            Level = "info"
        });

        if (dynamic.TextRelocations)
        {
            properties.Add(new SecurityProperty
            {
                Name = "TEXTREL",
                Value = "Present",
                Detail = "存在文本段重定位，可能影响只读代码段保护。",
                Level = "warn"
            });
        }

        if (!string.IsNullOrWhiteSpace(dynamic.RPath))
        {
            properties.Add(new SecurityProperty
            {
                Name = "RPATH",
                Value = "Present",
                Detail = $"DT_RPATH: {dynamic.RPath}",
                Level = "warn"
            });
        }
        else if (!string.IsNullOrWhiteSpace(dynamic.RunPath))
        {
            properties.Add(new SecurityProperty
            {
                Name = "RUNPATH",
                Value = "Present",
                Detail = $"DT_RUNPATH: {dynamic.RunPath}",
                Level = "info"
            });
        }

        return properties;
    }

    private static long VirtualAddressToOffset(
        ulong virtualAddress,
        List<RawSection> sections,
        List<SegmentInfo> segments)
    {
        if (virtualAddress == 0)
        {
            return -1;
        }

        foreach (var section in sections)
        {
            if (section.Type == ShtNoBits || section.Size == 0)
            {
                continue;
            }

            if (virtualAddress >= section.Address && virtualAddress < section.Address + section.Size)
            {
                return (long)(section.Offset + (virtualAddress - section.Address));
            }
        }

        foreach (var segment in segments)
        {
            if (virtualAddress >= segment.VirtualAddress &&
                virtualAddress < segment.VirtualAddress + segment.FileSize)
            {
                return (long)(segment.Offset + (virtualAddress - segment.VirtualAddress));
            }
        }

        return -1;
    }

    private static string DescribeArchitecture(ushort machine, bool is64Bit) => machine switch
    {
        2 => "SPARC",
        3 => "x86",
        8 => is64Bit ? "MIPS64" : "MIPS",
        20 => "PowerPC",
        21 => "PowerPC64",
        22 => "S390",
        40 => "ARM32",
        42 => "SuperH",
        43 => "SPARC64",
        50 => "IA-64",
        62 => "x86-64",
        183 => "ARM64",
        188 => "TILE-Gx",
        243 => is64Bit ? "RISC-V 64" : "RISC-V 32",
        258 => "LoongArch",
        _ => $"Machine {machine}"
    };

    private static string DescribeFileType(ushort elfType, List<SegmentInfo> segments) => elfType switch
    {
        0 => "未知类型",
        1 => "可重定位目标 (ET_REL)",
        2 => "可执行文件 (ET_EXEC)",
        3 => segments.Any(s => s.Type == DescribeSegmentType(PtInterp))
            ? "PIE 可执行文件 (ET_DYN)"
            : "共享库 (ET_DYN)",
        4 => "核心转储 (ET_CORE)",
        _ => $"类型 0x{elfType:X}"
    };

    private static string DescribeOsAbi(byte abi) => abi switch
    {
        0 => "System V",
        1 => "HP-UX",
        2 => "NetBSD",
        3 => "Linux / GNU",
        6 => "Solaris",
        7 => "AIX",
        8 => "IRIX",
        9 => "FreeBSD",
        12 => "OpenBSD",
        255 => "Standalone",
        _ => $"ABI {abi}"
    };

    private static string DescribeSectionType(uint type) => type switch
    {
        0 => "NULL",
        1 => "PROGBITS",
        2 => "SYMTAB",
        3 => "STRTAB",
        4 => "RELA",
        5 => "HASH",
        6 => "DYNAMIC",
        7 => "NOTE",
        8 => "NOBITS",
        9 => "REL",
        10 => "SHLIB",
        11 => "DYNSYM",
        14 => "INIT_ARRAY",
        15 => "FINI_ARRAY",
        16 => "PREINIT_ARRAY",
        17 => "GROUP",
        18 => "SYMTAB_SHNDX",
        0x6ffffff6 => "GNU_HASH",
        0x6ffffffe => "VERNEED",
        0x6fffffff => "VERSYM",
        _ => $"0x{type:X}"
    };

    private static string DescribeSectionFlags(ulong flags)
    {
        var parts = new List<string>(4);
        if ((flags & 0x1) != 0) parts.Add("W");
        if ((flags & 0x2) != 0) parts.Add("A");
        if ((flags & 0x4) != 0) parts.Add("X");
        if ((flags & 0x400) != 0) parts.Add("C");
        return parts.Count == 0 ? "—" : string.Join(" ", parts);
    }

    private static string DescribeSegmentType(uint type) => type switch
    {
        0 => "NULL",
        1 => "LOAD",
        2 => "DYNAMIC",
        3 => "INTERP",
        4 => "NOTE",
        6 => "PHDR",
        7 => "TLS",
        0x6474e550 => "GNU_EH_FRAME",
        0x6474e551 => "GNU_STACK",
        0x6474e552 => "GNU_RELRO",
        0x6474e553 => "GNU_PROPERTY",
        _ => $"0x{type:X}"
    };

    private static string DescribeSegmentFlags(uint flags)
    {
        char read = (flags & 0x4) != 0 ? 'R' : '-';
        char write = (flags & 0x2) != 0 ? 'W' : '-';
        char execute = (flags & 0x1) != 0 ? 'X' : '-';
        return $"{read}{write}{execute}";
    }

    private static string DescribeSymbolType(int type) => type switch
    {
        0 => "NOTYPE",
        1 => "OBJECT",
        2 => "FUNC",
        3 => "SECTION",
        4 => "FILE",
        5 => "COMMON",
        6 => "TLS",
        10 => "IFUNC",
        _ => $"TYPE {type}"
    };

    private static string DescribeSymbolBinding(int binding) => binding switch
    {
        0 => "LOCAL",
        1 => "GLOBAL",
        2 => "WEAK",
        10 => "GNU_UNIQUE",
        _ => $"BIND {binding}"
    };

    private static string DescribeSymbolVisibility(int visibility) => visibility switch
    {
        0 => "DEFAULT",
        1 => "INTERNAL",
        2 => "HIDDEN",
        3 => "PROTECTED",
        _ => "UNKNOWN"
    };

    private sealed class RawSection
    {
        public int Index { get; set; }
        public uint NameOffset { get; set; }
        public string Name { get; set; } = string.Empty;
        public uint Type { get; set; }
        public ulong Flags { get; set; }
        public ulong Address { get; set; }
        public ulong Offset { get; set; }
        public ulong Size { get; set; }
        public uint Link { get; set; }
        public uint Info { get; set; }
        public ulong Alignment { get; set; }
        public ulong EntrySize { get; set; }
    }

    private readonly record struct DynamicEntry(ulong Tag, ulong Value);

    private sealed class DynamicInfo
    {
        public List<DynamicEntry> Entries { get; set; } = [];
        public List<string> NeededLibraries { get; } = [];
        public long StringTableOffset { get; set; } = -1;
        public ulong StringTableSize { get; set; }
        public ulong SymbolTableAddress { get; set; }
        public ulong HashAddress { get; set; }
        public ulong GnuHashAddress { get; set; }
        public bool BindNow { get; set; }
        public bool TextRelocations { get; set; }
        public string? Soname { get; set; }
        public string? RPath { get; set; }
        public string? RunPath { get; set; }

        public ulong ValueOf(ulong tag, ulong fallback = 0)
        {
            foreach (var entry in Entries)
            {
                if (entry.Tag == tag)
                {
                    return entry.Value;
                }
            }

            return fallback;
        }
    }

    private sealed class ElfReader(byte[] data, bool littleEndian)
    {
        public byte[] Data { get; } = data;
        public int Length => Data.Length;
        public bool LittleEndian { get; } = littleEndian;

        public bool CanRead(ulong offset, int length) =>
            offset <= int.MaxValue &&
            length >= 0 &&
            offset + (ulong)length <= (ulong)Length;

        public bool CanRead(long offset, int length) =>
            offset >= 0 && CanRead((ulong)offset, length);

        public byte U8(ulong offset)
        {
            Ensure(offset, 1);
            return Data[(int)offset];
        }

        public ushort U16(ulong offset)
        {
            Ensure(offset, 2);
            var span = Data.AsSpan((int)offset, 2);
            return LittleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(span)
                : BinaryPrimitives.ReadUInt16BigEndian(span);
        }

        public uint U32(ulong offset)
        {
            Ensure(offset, 4);
            var span = Data.AsSpan((int)offset, 4);
            return LittleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(span)
                : BinaryPrimitives.ReadUInt32BigEndian(span);
        }

        public ulong U64(ulong offset)
        {
            Ensure(offset, 8);
            var span = Data.AsSpan((int)offset, 8);
            return LittleEndian
                ? BinaryPrimitives.ReadUInt64LittleEndian(span)
                : BinaryPrimitives.ReadUInt64BigEndian(span);
        }

        public string ReadCString(ulong offset, int maxLength = 4096)
        {
            if (!CanRead(offset, 1) || maxLength <= 0)
            {
                return string.Empty;
            }

            int start = (int)offset;
            int limit = Math.Min(Length, start + maxLength);
            int end = start;
            while (end < limit && Data[end] != 0)
            {
                end++;
            }

            return Encoding.UTF8.GetString(Data, start, end - start);
        }

        public byte[] Slice(ulong offset, int length)
        {
            Ensure(offset, length);
            return Data.AsSpan((int)offset, length).ToArray();
        }

        private void Ensure(ulong offset, int length)
        {
            if (!CanRead(offset, length))
            {
                throw new InvalidDataException("ELF 结构越界或已截断。");
            }
        }
    }
}
