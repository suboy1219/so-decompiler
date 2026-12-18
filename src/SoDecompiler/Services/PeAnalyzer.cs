using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SoDecompiler.Models;
using StringInfo = SoDecompiler.Models.StringInfo;

namespace SoDecompiler.Services;

public static class PeAnalyzer
{
    private const int MaxSections = 4096;
    private const int MaxSymbols = 200_000;
    private const int MaxStrings = 30_000;
    private const int MaxStringLength = 400;
    private const int MaxExportFunctions = 200_000;
    private const int MaxImportsPerDll = 65_536;
    private const int MaxImportDescriptors = 4096;
    private const int MaxCoffSymbols = 500_000;

    private const ushort MachineX86 = 0x014C;
    private const ushort MachineX64 = 0x8664;

    private const uint ImageFileRelocsStripped = 0x0001;
    private const uint ImageFileSystem = 0x1000;
    private const uint ImageFileDll = 0x2000;

    private const uint ImageScnCntCode = 0x00000020;
    private const uint ImageScnCntInitializedData = 0x00000040;
    private const uint ImageScnCntUninitializedData = 0x00000080;
    private const uint ImageScnMemExecute = 0x20000000;
    private const uint ImageScnMemRead = 0x40000000;
    private const uint ImageScnMemWrite = 0x80000000;

    private const ushort DllCharacteristicsHighEntropyVa = 0x0020;
    private const ushort DllCharacteristicsDynamicBase = 0x0040;
    private const ushort DllCharacteristicsForceIntegrity = 0x0080;
    private const ushort DllCharacteristicsNxCompat = 0x0100;
    private const ushort DllCharacteristicsGuardCf = 0x4000;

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

        if (fileInfo.Length > BinaryAnalyzer.MaxFileSize)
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
        PeImage image = ParseImage(data);
        cancellationToken.ThrowIfCancellationRequested();

        var imports = new List<SymbolInfo>();
        var exports = new List<SymbolInfo>();
        var locals = new List<SymbolInfo>();
        var neededLibraries = new List<string>();
        bool isManaged = ReadClrFlags(image, out uint clrFlags);
        bool isManagedIlOnly = isManaged && (clrFlags & 0x1) != 0;
        Dictionary<uint, uint> pdataFunctions = ReadPdataFunctions(image, cancellationToken);
        ReadImports(image, imports, neededLibraries, cancellationToken);
        ReadExports(image, exports, pdataFunctions, cancellationToken);
        ReadCoffSymbols(image, locals, exports, pdataFunctions, cancellationToken);
        AddPdataSymbols(image, pdataFunctions, exports, locals);

        var symbols = new List<SymbolInfo>(imports.Count + exports.Count + locals.Count);
        symbols.AddRange(exports);
        symbols.AddRange(imports);
        symbols.AddRange(locals);

        var sections = image.Sections
            .Select(section => new SectionInfo
            {
                Index = section.Index,
                Name = string.IsNullOrEmpty(section.Name) ? $"#{section.Index}" : section.Name,
                Type = DescribeSectionType(section.Characteristics),
                Flags = DescribeSectionFlags(section.Characteristics),
                Address = image.ImageBase + section.VirtualAddress,
                Offset = section.RawPointer,
                Size = section.VirtualSize > 0 ? section.VirtualSize : section.RawSize,
                FileSize = section.RawSize,
                HasFileData = section.RawSize > 0 &&
                              section.RawPointer < (ulong)data.Length,
                Is64Bit = image.Is64Bit
            })
            .ToList();

        var strings = ExtractStrings(image, cancellationToken, out bool stringsTruncated);
        string? buildId = ReadDebugInfo(image, out string? pdbPath, out bool hasDebugInfo);
        if (string.IsNullOrWhiteSpace(buildId) && image.TimeDateStamp != 0)
        {
            buildId = $"0x{image.TimeDateStamp:X8}";
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        bool isDll = (image.Characteristics & ImageFileDll) != 0;
        string fileType = isDll
            ? "动态链接库 (DLL)"
            : (image.Characteristics & ImageFileSystem) != 0
                ? "系统驱动 (SYS)"
                : "可执行文件 (EXE)";

        var analysis = new BinaryAnalysis
        {
            FilePath = path,
            FileName = Path.GetFileName(path),
            FileSize = fileSize,
            Sha256 = sha256,
            BinaryFormat = "PE",
            Is64Bit = image.Is64Bit,
            IsLittleEndian = true,
            Architecture = DescribeArchitecture(image.Machine, isManaged, clrFlags),
            FileType = fileType,
            OsAbi = isManaged ? "Windows (.NET/CLI)" : "Windows",
            ElfType = 0,
            Machine = image.Machine,
            EntryPoint = image.AddressOfEntryPoint == 0
                ? 0
                : image.ImageBase + image.AddressOfEntryPoint,
            SectionCount = image.Sections.Count,
            SegmentCount = 0,
            HasDebugInfo = hasDebugInfo || isManaged,
            ImageBase = image.ImageBase,
            Subsystem = DescribeSubsystem(image.Subsystem),
            PdbPath = pdbPath,
            IsManaged = isManaged,
            IsManagedIlOnly = isManagedIlOnly,
            BuildId = buildId,
            ImportCount = imports.Count,
            ExportCount = exports.Count,
            LocalSymbolCount = locals.Count,
            StringsTruncated = stringsTruncated,
            NeededLibraries = neededLibraries,
            Symbols = symbols,
            Sections = sections,
            Segments = [],
            Strings = strings,
            Security = BuildSecurityProperties(image, sections, isManaged, isManagedIlOnly)
        };

        analysis.CallGraph = CallGraphAnalyzer.Build(data, analysis, cancellationToken);
        return analysis;
    }

    private static PeImage ParseImage(byte[] data)
    {
        if (data.Length < 64 || data[0] != (byte)'M' || data[1] != (byte)'Z')
        {
            throw new InvalidDataException("不是有效的 PE 文件（缺少 MZ 头）。");
        }

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x3C, 4));
        if (peOffset < 0 || peOffset > data.Length - 24)
        {
            throw new InvalidDataException("PE 头偏移无效。");
        }

        if (data[peOffset] != (byte)'P' || data[peOffset + 1] != (byte)'E' ||
            data[peOffset + 2] != 0 || data[peOffset + 3] != 0)
        {
            throw new InvalidDataException("不是有效的 PE 文件（缺少 PE 签名）。");
        }

        int coff = peOffset + 4;
        ushort machine = U16(data, coff);
        int sectionCount = U16(data, coff + 2);
        uint timeDateStamp = U32(data, coff + 4);
        uint symbolTablePointer = U32(data, coff + 8);
        uint symbolCount = U32(data, coff + 12);
        int optionalHeaderSize = U16(data, coff + 16);
        ushort characteristics = U16(data, coff + 18);

        if (sectionCount > MaxSections)
        {
            throw new InvalidDataException($"PE 节区数量过多（{sectionCount}）。");
        }

        int optionalOffset = coff + 20;
        if (optionalHeaderSize < 2 || optionalOffset > data.Length - optionalHeaderSize)
        {
            throw new InvalidDataException("PE 可选头不完整。");
        }

        ushort magic = U16(data, optionalOffset);
        if (magic == 0x0107)
        {
            throw new InvalidDataException("暂不支持 PE ROM 映像。");
        }

        if (magic is not (0x010B or 0x020B))
        {
            throw new InvalidDataException($"未知的 PE 可选头 Magic：0x{magic:X4}。");
        }

        bool is64Bit = magic == 0x020B;
        int fixedDirectoryOffset = is64Bit ? 112 : 96;
        if (optionalHeaderSize < fixedDirectoryOffset)
        {
            throw new InvalidDataException("PE 可选头长度不足。");
        }

        uint addressOfEntryPoint = U32(data, optionalOffset + 16);
        ulong imageBase = is64Bit
            ? U64(data, optionalOffset + 24)
            : U32(data, optionalOffset + 28);
        uint sizeOfHeaders = U32(data, optionalOffset + 60);
        ushort subsystem = U16(data, optionalOffset + 68);
        ushort dllCharacteristics = U16(data, optionalOffset + 70);
        uint rvaAndSizeCount = U32(data, optionalOffset + (is64Bit ? 108 : 92));

        int directoryOffset = optionalOffset + fixedDirectoryOffset;
        int maxDirectoryEntries = Math.Min(16, (optionalHeaderSize - fixedDirectoryOffset) / 8);
        int directoryCount = (int)Math.Min(rvaAndSizeCount, (uint)maxDirectoryEntries);
        var dataDirectories = new (uint Rva, uint Size)[16];
        for (int index = 0; index < directoryCount; index++)
        {
            int entryOffset = directoryOffset + index * 8;
            dataDirectories[index] = (U32(data, entryOffset), U32(data, entryOffset + 4));
        }

        int sectionTableOffset = optionalOffset + optionalHeaderSize;
        if (sectionTableOffset > data.Length - sectionCount * 40)
        {
            throw new InvalidDataException("PE 节表不完整。");
        }

        var sections = new List<RawSection>(sectionCount);
        for (int index = 0; index < sectionCount; index++)
        {
            int offset = sectionTableOffset + index * 40;
            int nameLength = 0;
            while (nameLength < 8 && data[offset + nameLength] != 0)
            {
                nameLength++;
            }

            string name = Encoding.UTF8.GetString(data, offset, nameLength).Trim();
            sections.Add(new RawSection
            {
                Index = index + 1,
                Name = name,
                VirtualSize = U32(data, offset + 8),
                VirtualAddress = U32(data, offset + 12),
                RawSize = U32(data, offset + 16),
                RawPointer = U32(data, offset + 20),
                Characteristics = U32(data, offset + 36)
            });
        }

        return new PeImage
        {
            Data = data,
            Machine = machine,
            TimeDateStamp = timeDateStamp,
            SymbolTablePointer = symbolTablePointer,
            SymbolCount = symbolCount,
            Characteristics = characteristics,
            Is64Bit = is64Bit,
            AddressOfEntryPoint = addressOfEntryPoint,
            ImageBase = imageBase,
            SizeOfHeaders = sizeOfHeaders,
            Subsystem = subsystem,
            DllCharacteristics = dllCharacteristics,
            DataDirectories = dataDirectories,
            Sections = sections
        };
    }

    private static Dictionary<uint, uint> ReadPdataFunctions(PeImage image, CancellationToken cancellationToken)
    {
        var functions = new Dictionary<uint, uint>();
        if (!image.Is64Bit || image.Machine != MachineX64)
        {
            return functions;
        }

        (uint Rva, uint Size) exceptionDirectory = image.DataDirectories[3];
        if (exceptionDirectory.Rva == 0 || exceptionDirectory.Size < 12)
        {
            RawSection? pdataSection = image.Sections.FirstOrDefault(section =>
                section.Name.Equals(".pdata", StringComparison.OrdinalIgnoreCase) &&
                section.RawSize >= 12);
            if (pdataSection is null)
            {
                return functions;
            }

            exceptionDirectory = (pdataSection.VirtualAddress, pdataSection.RawSize);
        }

        int offset = image.RvaToOffset(exceptionDirectory.Rva);
        if (offset < 0)
        {
            return functions;
        }

        int availableEntries = Math.Max(0, (image.Data.Length - offset) / 12);
        int count = (int)Math.Min(exceptionDirectory.Size / 12, (uint)Math.Min(availableEntries, 200_000));
        var ranges = new List<(uint Begin, uint End)>(count);
        for (int index = 0; index < count; index++)
        {
            if ((index & 0xfff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int entryOffset = offset + index * 12;
            uint begin = U32(image.Data, entryOffset);
            uint end = U32(image.Data, entryOffset + 4);
            if (begin == 0 || end <= begin || end - begin > 16 * 1024 * 1024)
            {
                continue;
            }

            if (!image.IsExecutableRva(begin, end - begin))
            {
                continue;
            }

            ranges.Add((begin, end));
        }

        ranges.Sort((left, right) => left.Begin.CompareTo(right.Begin));
        uint previousEnd = 0;
        foreach ((uint begin, uint end) in ranges)
        {
            if (begin < previousEnd)
            {
                continue;
            }

            functions[begin] = end - begin;
            previousEnd = end;
        }

        return functions;
    }

    private static void AddPdataSymbols(
        PeImage image,
        Dictionary<uint, uint> pdataFunctions,
        List<SymbolInfo> exports,
        List<SymbolInfo> locals)
    {
        if (pdataFunctions.Count == 0)
        {
            return;
        }

        var existingAddresses = new HashSet<ulong>();
        foreach (SymbolInfo symbol in exports.Concat(locals))
        {
            if (symbol.Value != 0)
            {
                existingAddresses.Add(symbol.Value);
            }
        }

        foreach (var pair in pdataFunctions.OrderBy(pair => pair.Key))
        {
            if (locals.Count >= MaxSymbols)
            {
                break;
            }

            ulong address = image.ImageBase + pair.Key;
            if (!existingAddresses.Add(address))
            {
                continue;
            }

            locals.Add(new SymbolInfo
            {
                Name = $"sub_{address:X}",
                Direction = "本地",
                DirectionKey = "local",
                TypeName = "FUNC",
                Binding = "LOCAL",
                Visibility = "DEFAULT",
                Value = address,
                Size = pair.Value,
                Is64Bit = image.Is64Bit,
                Source = "PDATA"
            });
        }
    }

    private static void ReadImports(
        PeImage image,
        List<SymbolInfo> imports,
        List<string> neededLibraries,
        CancellationToken cancellationToken)
    {
        var importDirectory = image.DataDirectories[1];
        if (importDirectory.Rva == 0 || importDirectory.Size == 0)
        {
            return;
        }

        int descriptorOffset = image.RvaToOffset(importDirectory.Rva);
        if (descriptorOffset < 0)
        {
            return;
        }

        var seen = new HashSet<(string Dll, string Name, ulong Slot)>();
        int descriptorSize = image.Is64Bit ? 8 : 4;
        ulong ordinalFlag = image.Is64Bit ? 0x8000_0000_0000_0000UL : 0x8000_0000UL;
        ulong dataMask = image.Is64Bit ? 0x7FFF_FFFF_FFFF_FFFFUL : 0x7FFF_FFFFUL;

        for (int descriptorIndex = 0; descriptorIndex < MaxImportDescriptors; descriptorIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int offset = descriptorOffset + descriptorIndex * 20;
            if (offset > image.Data.Length - 20)
            {
                break;
            }

            uint originalFirstThunk = U32(image.Data, offset);
            uint timeDateStamp = U32(image.Data, offset + 4);
            uint forwarderChain = U32(image.Data, offset + 8);
            uint nameRva = U32(image.Data, offset + 12);
            uint firstThunk = U32(image.Data, offset + 16);
            if (originalFirstThunk == 0 && timeDateStamp == 0 && forwarderChain == 0 &&
                nameRva == 0 && firstThunk == 0)
            {
                break;
            }

            string dllName = image.ReadCStringAtRva(nameRva, 512) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(dllName))
            {
                continue;
            }

            if (!neededLibraries.Contains(dllName, StringComparer.OrdinalIgnoreCase))
            {
                neededLibraries.Add(dllName);
            }

            uint thunkRva = originalFirstThunk != 0 ? originalFirstThunk : firstThunk;
            if (thunkRva == 0)
            {
                continue;
            }

            int thunkOffset = image.RvaToOffset(thunkRva);
            if (thunkOffset < 0)
            {
                continue;
            }

            uint iatRva = firstThunk != 0 ? firstThunk : thunkRva;
            for (int thunkIndex = 0; thunkIndex < MaxImportsPerDll; thunkIndex++)
            {
                if (imports.Count >= MaxSymbols)
                {
                    return;
                }

                if ((thunkIndex & 0x3ff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (thunkOffset > image.Data.Length - descriptorSize)
                {
                    break;
                }

                ulong rawValue = image.Is64Bit
                    ? U64(image.Data, thunkOffset)
                    : U32(image.Data, thunkOffset);
                if (rawValue == 0)
                {
                    break;
                }

                string name;
                if ((rawValue & ordinalFlag) != 0)
                {
                    name = $"Ordinal_{(rawValue & 0xFFFFUL).ToString(CultureInfo.InvariantCulture)}";
                }
                else
                {
                    ulong nameRvaValue = rawValue & dataMask;
                    if (nameRvaValue > uint.MaxValue)
                    {
                        thunkOffset += descriptorSize;
                        continue;
                    }

                    int nameOffset = image.RvaToOffset((uint)nameRvaValue);
                    if (nameOffset < 0 || nameOffset > image.Data.Length - 2)
                    {
                        thunkOffset += descriptorSize;
                        continue;
                    }

                    string importedName = ReadCStringAtOffset(image.Data, nameOffset + 2, 512);
                    if (string.IsNullOrEmpty(importedName))
                    {
                        thunkOffset += descriptorSize;
                        continue;
                    }

                    name = importedName;
                }

                ulong slot = image.ImageBase + (ulong)iatRva + (ulong)thunkIndex * (ulong)descriptorSize;
                if (seen.Add((dllName, name, slot)))
                {
                    imports.Add(new SymbolInfo
                    {
                        Name = name,
                        Direction = "导入",
                        DirectionKey = "import",
                        TypeName = "FUNC",
                        Binding = "GLOBAL",
                        Visibility = "DEFAULT",
                        Value = slot,
                        Size = 0,
                        Is64Bit = image.Is64Bit,
                        Source = dllName
                    });
                }

                thunkOffset += descriptorSize;
            }
        }
    }

    private static void ReadExports(
        PeImage image,
        List<SymbolInfo> exports,
        Dictionary<uint, uint> pdataFunctions,
        CancellationToken cancellationToken)
    {
        var exportDirectory = image.DataDirectories[0];
        if (exportDirectory.Rva == 0 || exportDirectory.Size == 0)
        {
            return;
        }

        int directoryOffset = image.RvaToOffset(exportDirectory.Rva);
        if (directoryOffset < 0 || directoryOffset > image.Data.Length - 40)
        {
            return;
        }

        uint baseOrdinal = U32(image.Data, directoryOffset + 16);
        uint functionCount = Math.Min(U32(image.Data, directoryOffset + 20), MaxExportFunctions);
        uint nameCount = Math.Min(U32(image.Data, directoryOffset + 24), MaxExportFunctions);
        uint functionTableRva = U32(image.Data, directoryOffset + 28);
        uint nameTableRva = U32(image.Data, directoryOffset + 32);
        uint ordinalTableRva = U32(image.Data, directoryOffset + 36);

        int functionTableOffset = image.RvaToOffset(functionTableRva);
        if (functionTableOffset < 0)
        {
            return;
        }

        int maxFunctionsByFile = Math.Max(0, (image.Data.Length - functionTableOffset) / 4);
        functionCount = (uint)Math.Min(functionCount, (uint)maxFunctionsByFile);

        var namesByFunction = new List<string>[(int)functionCount];
        int nameTableOffset = image.RvaToOffset(nameTableRva);
        int ordinalTableOffset = image.RvaToOffset(ordinalTableRva);
        if (nameTableOffset >= 0 && ordinalTableOffset >= 0)
        {
            int maxNamesByFile = Math.Min(
                Math.Max(0, (image.Data.Length - nameTableOffset) / 4),
                Math.Max(0, (image.Data.Length - ordinalTableOffset) / 2));
            int readableNames = (int)Math.Min(nameCount, (uint)maxNamesByFile);
            for (int index = 0; index < readableNames; index++)
            {
                if ((index & 0x3ff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                uint nameRva = U32(image.Data, nameTableOffset + index * 4);
                ushort ordinalIndex = U16(image.Data, ordinalTableOffset + index * 2);
                if (ordinalIndex >= functionCount)
                {
                    continue;
                }

                string? exportName = image.ReadCStringAtRva(nameRva, 512);
                if (string.IsNullOrEmpty(exportName))
                {
                    continue;
                }

                namesByFunction[ordinalIndex] ??= [];
                if (!namesByFunction[ordinalIndex].Contains(exportName, StringComparer.Ordinal))
                {
                    namesByFunction[ordinalIndex].Add(exportName);
                }
            }
        }

        ulong exportDirectoryEnd = (ulong)exportDirectory.Rva + exportDirectory.Size;
        for (int index = 0; index < functionCount; index++)
        {
            if ((index & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (exports.Count >= MaxSymbols)
            {
                return;
            }

            uint functionRva = U32(image.Data, functionTableOffset + index * 4);
            if (functionRva == 0)
            {
                continue;
            }

            List<string>? names = namesByFunction[index];
            if (names is null || names.Count == 0)
            {
                ulong ordinal = (ulong)baseOrdinal + (ulong)index;
                names = [$"Ordinal_{ordinal.ToString(CultureInfo.InvariantCulture)}"];
            }

            bool isForwarder = exportDirectory.Size > 0 &&
                               functionRva >= exportDirectory.Rva &&
                               functionRva < exportDirectoryEnd;
            string? forwarder = isForwarder ? image.ReadCStringAtRva(functionRva, 1024) : null;
            uint functionSize = !isForwarder && pdataFunctions.TryGetValue(functionRva, out uint pdataSize)
                ? pdataSize
                : 0;
            foreach (string name in names)
            {
                exports.Add(new SymbolInfo
                {
                    Name = name,
                    Direction = "导出",
                    DirectionKey = "export",
                    TypeName = isForwarder ? "FORWARDER" : "FUNC",
                    Binding = "GLOBAL",
                    Visibility = "DEFAULT",
                    Value = isForwarder ? 0 : image.ImageBase + functionRva,
                    Size = functionSize,
                    Is64Bit = image.Is64Bit,
                    Source = isForwarder
                        ? (string.IsNullOrWhiteSpace(forwarder) ? "EXPORT" : $"→ {forwarder}")
                        : "EXPORT"
                });
            }
        }
    }

    private static void ReadCoffSymbols(
        PeImage image,
        List<SymbolInfo> locals,
        List<SymbolInfo> exports,
        Dictionary<uint, uint> pdataFunctions,
        CancellationToken cancellationToken)
    {
        if (image.SymbolTablePointer == 0 || image.SymbolCount == 0)
        {
            return;
        }

        long symbolTableOffset = image.SymbolTablePointer;
        long symbolBytes = (long)Math.Min(image.SymbolCount, (uint)MaxCoffSymbols) * 18;
        if (symbolTableOffset + symbolBytes > image.Data.Length)
        {
            return;
        }

        long stringTableOffset = symbolTableOffset + (long)image.SymbolCount * 18;
        bool hasStringTable = stringTableOffset + 4 <= image.Data.Length;
        var seen = new HashSet<(ulong Value, string Name)>();
        foreach (SymbolInfo export in exports)
        {
            if (export.Value != 0 && export.TypeName == "FUNC")
            {
                seen.Add((export.Value, export.Name));
            }
        }

        int count = (int)Math.Min(image.SymbolCount, (uint)MaxCoffSymbols);
        for (int index = 0; index < count && locals.Count < MaxSymbols; index++)
        {
            if ((index & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int offset = (int)(symbolTableOffset + (long)index * 18);
            byte auxCount = image.Data[offset + 17];
            int nextIndex = index + 1 + auxCount;

            uint nameZero = U32(image.Data, offset);
            string name;
            if (nameZero == 0)
            {
                uint stringOffset = U32(image.Data, offset + 4);
                if (!hasStringTable || stringOffset < 4)
                {
                    index = nextIndex - 1;
                    continue;
                }

                long absolute = stringTableOffset + stringOffset;
                if (absolute < 0 || absolute >= image.Data.Length)
                {
                    index = nextIndex - 1;
                    continue;
                }

                name = ReadCStringAtOffset(image.Data, (int)absolute, 512);
            }
            else
            {
                int nameLength = 0;
                while (nameLength < 8 && image.Data[offset + nameLength] != 0)
                {
                    nameLength++;
                }

                name = Encoding.UTF8.GetString(image.Data, offset, nameLength).Trim();
            }

            uint value = U32(image.Data, offset + 8);
            short sectionNumber = unchecked((short)U16(image.Data, offset + 12));
            ushort type = U16(image.Data, offset + 14);
            byte storageClass = image.Data[offset + 16];

            bool isFunction = (type & 0x20) != 0;
            bool isDefinedInSection = sectionNumber >= 1 && sectionNumber <= image.Sections.Count;
            bool isExternalOrStatic = storageClass is 2 or 3;
            if (isFunction && isDefinedInSection && isExternalOrStatic && !string.IsNullOrWhiteSpace(name))
            {
                RawSection section = image.Sections[sectionNumber - 1];
                ulong sectionSpan = Math.Max(section.VirtualSize, section.RawSize);
                if (value <= sectionSpan)
                {
                    ulong rva = (ulong)section.VirtualAddress + value;
                    ulong address = image.ImageBase + rva;
                    if (seen.Add((address, name)))
                    {
                        uint functionSize = rva <= uint.MaxValue &&
                                            pdataFunctions.TryGetValue((uint)rva, out uint pdataSize)
                            ? pdataSize
                            : 0;
                        locals.Add(new SymbolInfo
                        {
                            Name = name,
                            Direction = "本地",
                            DirectionKey = "local",
                            TypeName = "FUNC",
                            Binding = storageClass == 2 ? "GLOBAL" : "LOCAL",
                            Visibility = "DEFAULT",
                            Value = address,
                            Size = functionSize,
                            Is64Bit = image.Is64Bit,
                            Source = "COFF"
                        });
                    }
                }
            }

            index = nextIndex - 1;
        }
    }

    private static List<StringInfo> ExtractStrings(
        PeImage image,
        CancellationToken cancellationToken,
        out bool truncated)
    {
        var strings = new List<StringInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        truncated = false;

        IEnumerable<RawSection> sections = image.Sections.Count > 0
            ? image.Sections
            : [new RawSection { Index = 1, Name = "(file)", RawPointer = 0, RawSize = (uint)Math.Min(image.Data.Length, int.MaxValue) }];

        foreach (RawSection section in sections)
        {
            if (strings.Count >= MaxStrings)
            {
                truncated = true;
                break;
            }

            if (section.RawSize < 4 || section.RawSize > 64 * 1024 * 1024 ||
                (section.Characteristics & ImageScnMemExecute) != 0 ||
                section.RawPointer >= (ulong)image.Data.Length)
            {
                continue;
            }

            int length = (int)Math.Min(section.RawSize, (ulong)image.Data.Length - section.RawPointer);
            int startOffset = (int)section.RawPointer;
            string sectionName = string.IsNullOrEmpty(section.Name) ? "—" : section.Name;

            int position = 0;
            while (position < length && strings.Count < MaxStrings)
            {
                if ((position & 0x3fff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int zeroIndex = Array.IndexOf(image.Data, (byte)0, startOffset + position, length - position);
                int relativeEnd = zeroIndex < 0 ? length : zeroIndex - startOffset;
                int stringLength = relativeEnd - position;
                if (stringLength is >= 4 and <= MaxStringLength)
                {
                    TryAddString(image.Data, sectionName, startOffset + position, stringLength, strings, seen);
                }

                if (zeroIndex < 0)
                {
                    break;
                }

                position = Math.Max(relativeEnd + 1, position + 1);
            }

            if (strings.Count < MaxStrings)
            {
                ExtractUtf16Strings(image, sectionName, startOffset, length, strings, seen, cancellationToken);
            }
        }

        if (strings.Count >= MaxStrings)
        {
            truncated = true;
        }

        return strings;
    }

    private static void ExtractUtf16Strings(
        PeImage image,
        string sectionName,
        int startOffset,
        int length,
        List<StringInfo> strings,
        HashSet<string> seen,
        CancellationToken cancellationToken)
    {
        int position = 0;
        while (position + 8 <= length && strings.Count < MaxStrings)
        {
            if ((position & 0x3fff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!IsUtf16Ascii(image.Data, startOffset + position))
            {
                position += 2;
                continue;
            }

            int runStart = position;
            while (position + 1 < length && IsUtf16Ascii(image.Data, startOffset + position))
            {
                position += 2;
            }

            int characterCount = (position - runStart) / 2;
            if (characterCount is >= 4 and <= MaxStringLength)
            {
                string text = Encoding.Unicode.GetString(image.Data, startOffset + runStart, position - runStart).Trim();
                if (text.Length >= 4 && seen.Add(text))
                {
                    strings.Add(new StringInfo
                    {
                        Offset = (long)startOffset + runStart,
                        Section = sectionName,
                        Text = text
                    });
                }
            }

            if (position < length && position % 2 != 0)
            {
                position++;
            }
        }
    }

    private static bool IsUtf16Ascii(byte[] data, int offset) =>
        data[offset + 1] == 0 && data[offset] is >= 0x20 and <= 0x7E;

    private static void TryAddString(
        byte[] data,
        string sectionName,
        int offset,
        int length,
        List<StringInfo> strings,
        HashSet<string> seen)
    {
        var span = data.AsSpan(offset, length);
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
            Offset = offset,
            Section = sectionName,
            Text = text
        });
    }

    private static string? ReadDebugInfo(PeImage image, out string? pdbPath, out bool hasDebugInfo)
    {
        pdbPath = null;
        hasDebugInfo = false;
        var debugDirectory = image.DataDirectories[6];
        if (debugDirectory.Rva == 0 || debugDirectory.Size == 0)
        {
            return null;
        }

        int directoryOffset = image.RvaToOffset(debugDirectory.Rva);
        if (directoryOffset < 0 || directoryOffset > image.Data.Length - 28)
        {
            return null;
        }

        int count = (int)Math.Min(debugDirectory.Size / 28, 128u);
        string? buildId = null;
        for (int index = 0; index < count; index++)
        {
            int offset = directoryOffset + index * 28;
            if (offset > image.Data.Length - 28)
            {
                break;
            }

            hasDebugInfo = true;
            uint type = U32(image.Data, offset + 12);
            uint sizeOfData = U32(image.Data, offset + 16);
            uint addressOfRawData = U32(image.Data, offset + 20);
            uint pointerToRawData = U32(image.Data, offset + 24);
            if (type != 2 || sizeOfData < 16)
            {
                continue;
            }

            int codeViewOffset = pointerToRawData != 0 && pointerToRawData < image.Data.Length
                ? (int)pointerToRawData
                : image.RvaToOffset(addressOfRawData);
            if (codeViewOffset < 0 || codeViewOffset > image.Data.Length - (int)Math.Min(sizeOfData, 16u))
            {
                continue;
            }

            int available = (int)Math.Min(sizeOfData, (uint)(image.Data.Length - codeViewOffset));
            if (available >= 24 &&
                image.Data[codeViewOffset] == (byte)'R' &&
                image.Data[codeViewOffset + 1] == (byte)'S' &&
                image.Data[codeViewOffset + 2] == (byte)'D' &&
                image.Data[codeViewOffset + 3] == (byte)'S')
            {
                var guidBytes = image.Data.AsSpan(codeViewOffset + 4, 16);
                var guid = new Guid(guidBytes);
                uint age = U32(image.Data, codeViewOffset + 20);
                buildId = $"{guid:D}+{age:X}";
                pdbPath = ReadCStringAtOffset(image.Data, codeViewOffset + 24, Math.Max(0, available - 24));
                if (string.IsNullOrWhiteSpace(pdbPath))
                {
                    pdbPath = null;
                }

                break;
            }

            if (available >= 16 &&
                image.Data[codeViewOffset] == (byte)'N' &&
                image.Data[codeViewOffset + 1] == (byte)'B' &&
                image.Data[codeViewOffset + 2] == (byte)'1' &&
                image.Data[codeViewOffset + 3] == (byte)'0')
            {
                uint timestamp = U32(image.Data, codeViewOffset + 8);
                uint age = U32(image.Data, codeViewOffset + 12);
                buildId = $"NB10-{timestamp:X8}-{age:X}";
                pdbPath = ReadCStringAtOffset(image.Data, codeViewOffset + 16, Math.Max(0, available - 16));
                if (string.IsNullOrWhiteSpace(pdbPath))
                {
                    pdbPath = null;
                }

                break;
            }
        }

        return buildId;
    }

    private static List<SecurityProperty> BuildSecurityProperties(
        PeImage image,
        List<SectionInfo> sections,
        bool isManaged,
        bool isManagedIlOnly)
    {
        var properties = new List<SecurityProperty>();
        bool relocsStripped = (image.Characteristics & ImageFileRelocsStripped) != 0 ||
                              image.DataDirectories[5].Size == 0;
        bool dynamicBase = (image.DllCharacteristics & DllCharacteristicsDynamicBase) != 0;
        if (dynamicBase && !relocsStripped)
        {
            properties.Add(new SecurityProperty
            {
                Name = "ASLR",
                Value = "Enabled",
                Detail = "设置了 DYNAMIC_BASE，且包含基址重定位信息。",
                Level = "good"
            });
        }
        else if (dynamicBase)
        {
            properties.Add(new SecurityProperty
            {
                Name = "ASLR",
                Value = "Partial",
                Detail = "设置了 DYNAMIC_BASE，但重定位信息被剥离，实际可能仍按首选基址加载。",
                Level = "warn"
            });
        }
        else
        {
            properties.Add(new SecurityProperty
            {
                Name = "ASLR",
                Value = "Disabled",
                Detail = "未设置 DYNAMIC_BASE。",
                Level = "warn"
            });
        }

        if (image.Is64Bit)
        {
            bool highEntropy = (image.DllCharacteristics & DllCharacteristicsHighEntropyVa) != 0;
            properties.Add(new SecurityProperty
            {
                Name = "High Entropy VA",
                Value = highEntropy ? "Enabled" : "Disabled",
                Detail = highEntropy
                    ? "支持 64 位高熵地址空间随机化。"
                    : "未设置 HIGH_ENTROPY_VA。",
                Level = highEntropy ? "good" : "info"
            });
        }

        bool dep = (image.DllCharacteristics & DllCharacteristicsNxCompat) != 0;
        properties.Add(new SecurityProperty
        {
            Name = "DEP / NX",
            Value = dep ? "Enabled" : "Disabled",
            Detail = dep ? "设置了 NX_COMPAT，数据页默认不可执行。" : "未设置 NX_COMPAT。",
            Level = dep ? "good" : "bad"
        });

        bool cfg = (image.DllCharacteristics & DllCharacteristicsGuardCf) != 0;
        properties.Add(new SecurityProperty
        {
            Name = "CFG",
            Value = cfg ? "Enabled" : "Not Enabled",
            Detail = cfg ? "设置了 GUARD_CF，支持控制流保护。" : "未设置 GUARD_CF。",
            Level = cfg ? "good" : "info"
        });

        bool forceIntegrity = (image.DllCharacteristics & DllCharacteristicsForceIntegrity) != 0;
        if (forceIntegrity)
        {
            properties.Add(new SecurityProperty
            {
                Name = "Force Integrity",
                Value = "Enabled",
                Detail = "设置了 FORCE_INTEGRITY，加载时要求代码签名有效。",
                Level = "good"
            });
        }

        ReadLoadConfig(image, out bool hasSecurityCookie, out bool safeSeh);
        properties.Add(new SecurityProperty
        {
            Name = "Stack Cookie",
            Value = hasSecurityCookie ? "Detected" : "Not Detected",
            Detail = hasSecurityCookie
                ? "加载配置中设置了 SecurityCookie。"
                : "未在加载配置中发现 SecurityCookie。",
            Level = hasSecurityCookie ? "good" : "info"
        });

        if (!image.Is64Bit)
        {
            properties.Add(new SecurityProperty
            {
                Name = "SafeSEH",
                Value = safeSeh ? "Enabled" : "Not Detected",
                Detail = safeSeh
                    ? "加载配置中提供了 SEHandlerTable。"
                    : "未发现 SEHandlerTable，可能未启用 SafeSEH。",
                Level = safeSeh ? "good" : "info"
            });
        }

        bool signed = image.DataDirectories[4].Size != 0;
        properties.Add(new SecurityProperty
        {
            Name = "Authenticode",
            Value = signed ? "Present" : "Not Signed",
            Detail = signed ? "存在证书表数据。" : "未发现 Authenticode 签名。",
            Level = signed ? "good" : "info"
        });

        string? writableExecutableSection = sections
            .FirstOrDefault(section => section.Flags.Contains('W') && section.Flags.Contains('X'))
            ?.Name;
        properties.Add(new SecurityProperty
        {
            Name = "W^X",
            Value = writableExecutableSection is null ? "OK" : "Violation",
            Detail = writableExecutableSection is null
                ? "未发现同时可写且可执行的节区。"
                : $"节区 {writableExecutableSection} 同时具有写和执行权限。",
            Level = writableExecutableSection is null ? "good" : "bad"
        });

        properties.Add(new SecurityProperty
        {
            Name = "Relocations",
            Value = relocsStripped ? "Stripped" : "Present",
            Detail = relocsStripped ? "未发现基址重定位表。" : "包含基址重定位表。",
            Level = relocsStripped ? "warn" : "info"
        });

        properties.Add(new SecurityProperty
        {
            Name = "Symbols",
            Value = image.SymbolCount > 0 ? "Present" : "Stripped",
            Detail = image.SymbolCount > 0
                ? $"COFF 符号表包含 {image.SymbolCount} 项。"
                : "未发现 COFF 符号表，内部符号已被剥离。",
            Level = "info"
        });

        if (isManaged)
        {
            properties.Add(new SecurityProperty
            {
                Name = "CLR / .NET",
                Value = "Managed",
                Detail = isManagedIlOnly
                    ? "检测到 .NET/CLI IL-only 元数据；可使用内置 .NET 反编译引擎还原 C# 代码。"
                    : "检测到 .NET/CLI 混合模式元数据；可还原托管 C# 代码，本机部分不在 .NET 反编译范围内。",
                Level = "info"
            });
        }

        return properties;
    }

    private static void ReadLoadConfig(PeImage image, out bool hasSecurityCookie, out bool safeSeh)
    {
        hasSecurityCookie = false;
        safeSeh = false;
        var loadConfigDirectory = image.DataDirectories[10];
        if (loadConfigDirectory.Rva == 0 || loadConfigDirectory.Size == 0)
        {
            return;
        }

        int offset = image.RvaToOffset(loadConfigDirectory.Rva);
        if (offset < 0 || offset >= image.Data.Length)
        {
            return;
        }

        int available = (int)Math.Min(loadConfigDirectory.Size, (uint)(image.Data.Length - offset));
        if (image.Is64Bit)
        {
            if (available >= 96)
            {
                hasSecurityCookie = U64(image.Data, offset + 88) != 0;
            }
        }
        else if (available >= 72)
        {
            hasSecurityCookie = U32(image.Data, offset + 60) != 0;
            uint handlerTable = U32(image.Data, offset + 64);
            uint handlerCount = U32(image.Data, offset + 68);
            safeSeh = handlerTable != 0 && handlerCount != 0;
        }
    }

    private static string ReadCStringAtOffset(byte[] data, int offset, int maxLength)
    {
        if (offset < 0 || offset >= data.Length || maxLength <= 0)
        {
            return string.Empty;
        }

        int limit = (int)Math.Min((long)data.Length, (long)offset + Math.Min(maxLength, 4096));
        int end = offset;
        while (end < limit && data[end] != 0)
        {
            end++;
        }

        if (end == offset)
        {
            return string.Empty;
        }

        return Encoding.UTF8.GetString(data, offset, end - offset).Trim();
    }

    private static bool ReadClrFlags(PeImage image, out uint flags)
    {
        flags = 0;
        var clrDirectory = image.DataDirectories[14];
        if (clrDirectory.Rva == 0 || clrDirectory.Size < 20)
        {
            return false;
        }

        int offset = image.RvaToOffset(clrDirectory.Rva);
        if (offset < 0 || offset > image.Data.Length - 20)
        {
            return false;
        }

        flags = U32(image.Data, offset + 16);
        return true;
    }

    private static string DescribeArchitecture(
        ushort machine,
        bool isManaged,
        uint clrFlags)
    {
        if (isManaged)
        {
            if ((clrFlags & 0x1) != 0)
            {
                if ((clrFlags & 0x2) != 0)
                {
                    return "x86 (.NET IL)";
                }

                if ((clrFlags & 0x20000) != 0)
                {
                    return "AnyCPU (32 位优先, IL)";
                }

                return "AnyCPU (.NET IL)";
            }

            return $"{DescribeNativeArchitecture(machine)} (.NET 混合模式)";
        }

        return DescribeNativeArchitecture(machine);
    }

    private static string DescribeNativeArchitecture(ushort machine) => machine switch
    {
        0x014C => "x86",
        0x0166 or 0x0266 or 0x0366 or 0x0466 => "MIPS",
        0x0184 => "Alpha",
        0x01A2 => "SuperH 3",
        0x01A6 => "SuperH 4",
        0x01C0 or 0x01C4 => "ARM32",
        0x01F0 or 0x01F2 => "PowerPC",
        0x0200 => "IA-64",
        0x0284 => "Alpha64",
        0x5032 => "RISC-V 32",
        0x5064 => "RISC-V 64",
        0x8664 => "x86-64",
        0xAA64 => "ARM64",
        0x0EBC => "EFI Byte Code",
        _ => $"Machine 0x{machine:X4}"
    };

    private static string DescribeSubsystem(ushort subsystem) => subsystem switch
    {
        1 => "Native (1)",
        2 => "Windows GUI (2)",
        3 => "Windows CUI (3)",
        5 => "OS/2 CUI (5)",
        7 => "POSIX CUI (7)",
        9 => "Windows CE GUI (9)",
        10 => "EFI Application (10)",
        11 => "EFI Boot Service Driver (11)",
        12 => "EFI Runtime Driver (12)",
        13 => "EFI ROM (13)",
        14 => "Xbox (14)",
        16 => "Windows Boot Application (16)",
        _ => $"Subsystem {subsystem}"
    };

    private static string DescribeSectionType(uint characteristics)
    {
        if ((characteristics & ImageScnCntCode) != 0)
        {
            return "CODE";
        }

        if ((characteristics & ImageScnCntUninitializedData) != 0)
        {
            return "BSS";
        }

        if ((characteristics & ImageScnCntInitializedData) != 0)
        {
            return "DATA";
        }

        return "SEC";
    }

    private static string DescribeSectionFlags(uint characteristics)
    {
        char read = (characteristics & ImageScnMemRead) != 0 ? 'R' : '-';
        char write = (characteristics & ImageScnMemWrite) != 0 ? 'W' : '-';
        char execute = (characteristics & ImageScnMemExecute) != 0 ? 'X' : '-';
        return $"{read}{write}{execute}";
    }

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static ulong U64(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset, 8));

    private sealed class RawSection
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public uint VirtualSize { get; init; }
        public uint VirtualAddress { get; init; }
        public uint RawSize { get; init; }
        public uint RawPointer { get; init; }
        public uint Characteristics { get; init; }
    }

    private sealed class PeImage
    {
        public required byte[] Data { get; init; }
        public required ushort Machine { get; init; }
        public required uint TimeDateStamp { get; init; }
        public required uint SymbolTablePointer { get; init; }
        public required uint SymbolCount { get; init; }
        public required ushort Characteristics { get; init; }
        public required bool Is64Bit { get; init; }
        public required uint AddressOfEntryPoint { get; init; }
        public required ulong ImageBase { get; init; }
        public required uint SizeOfHeaders { get; init; }
        public required ushort Subsystem { get; init; }
        public required ushort DllCharacteristics { get; init; }
        public required (uint Rva, uint Size)[] DataDirectories { get; init; }
        public required List<RawSection> Sections { get; init; }

        public int RvaToOffset(uint rva)
        {
            if (rva < SizeOfHeaders && rva < (uint)Data.Length)
            {
                return (int)rva;
            }

            foreach (RawSection section in Sections)
            {
                ulong span = Math.Max(section.VirtualSize, section.RawSize);
                if (rva < section.VirtualAddress || (ulong)(rva - section.VirtualAddress) >= span)
                {
                    continue;
                }

                uint delta = rva - section.VirtualAddress;
                if (delta >= section.RawSize)
                {
                    return -1;
                }

                ulong offset = (ulong)section.RawPointer + delta;
                return offset < (ulong)Data.Length ? (int)offset : -1;
            }

            return -1;
        }

        public string? ReadCStringAtRva(uint rva, int maxLength)
        {
            int offset = RvaToOffset(rva);
            if (offset < 0)
            {
                return null;
            }

            string value = ReadCStringAtOffset(Data, offset, maxLength);
            return string.IsNullOrEmpty(value) ? null : value;
        }

        public bool IsExecutableRva(uint rva, uint size)
        {
            ulong rangeStart = rva;
            ulong rangeEnd = rangeStart + size;
            foreach (RawSection section in Sections)
            {
                if ((section.Characteristics & ImageScnMemExecute) == 0)
                {
                    continue;
                }

                ulong sectionStart = section.VirtualAddress;
                ulong sectionEnd = sectionStart + Math.Max(section.VirtualSize, section.RawSize);
                if (rangeStart >= sectionStart && rangeEnd <= sectionEnd)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
