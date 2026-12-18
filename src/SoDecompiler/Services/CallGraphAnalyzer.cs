using System.Buffers.Binary;
using System.Text;
using SoDecompiler.Models;

namespace SoDecompiler.Services;

public static class CallGraphAnalyzer
{
    private const int MaxEdges = 200_000;
    private const int MaxPltEntries = 20_000;
    private const int MaxScanBytes = 96 * 1024 * 1024;

    public static CallGraph Build(byte[] data, BinaryAnalysis analysis, CancellationToken cancellationToken)
    {
        if (analysis.BinaryFormat == "PE")
        {
            return BuildPe(data, analysis, cancellationToken);
        }

        var functions = BuildFunctions(analysis);
        if (!IsSupported(analysis.Machine))
        {
            return new CallGraph
            {
                Functions = functions,
                Imports = [],
                Roots = BuildRoots(functions),
                Edges = [],
                IsSupported = false,
                Note = $"{analysis.Architecture} 暂不支持自动调用图，仍可查看符号和反汇编。"
            };
        }

        var pltFunctions = BuildPltFunctions(data, analysis, cancellationToken);
        var definedByName = functions
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First());
        var pltByAddress = new Dictionary<ulong, CallGraphFunction>();
        var imports = new List<CallGraphFunction>();
        foreach (var pltFunction in pltFunctions
            .GroupBy(f => f.Address)
            .Select(g => g.First()))
        {
            if (definedByName.TryGetValue(pltFunction.Name, out var localFunction))
            {
                pltByAddress[pltFunction.Address] = localFunction;
            }
            else
            {
                pltByAddress[pltFunction.Address] = pltFunction;
                imports.Add(pltFunction);
            }
        }

        var functionIndex = new FunctionIndex(functions);
        var edges = ScanCalls(
            data,
            analysis,
            functionIndex,
            pltByAddress,
            cancellationToken,
            out int unresolved);
        imports = imports
            .OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CallGraph
        {
            Functions = functions,
            Imports = imports,
            Roots = BuildRoots(functions),
            Edges = edges,
            IsSupported = true,
            Note = DescribeAnalysisMode(analysis),
            UnresolvedCallCount = unresolved
        };
    }

    private static CallGraph BuildPe(byte[] data, BinaryAnalysis analysis, CancellationToken cancellationToken)
    {
        if (analysis.IsManaged)
        {
            return new CallGraph
            {
                Functions = [],
                Imports = [],
                Roots = [],
                Edges = [],
                IsSupported = false,
                Note = "这是 .NET/CLI 托管程序集，调用树不解析 IL；请点击“开始反编译”生成 C# 代码。"
            };
        }

        var functions = BuildFunctions(analysis);
        if (!IsPeSupported(analysis.Machine))
        {
            return new CallGraph
            {
                Functions = functions,
                Imports = [],
                Roots = BuildRoots(functions),
                Edges = [],
                IsSupported = false,
                Note = $"{analysis.Architecture} PE 暂不支持自动调用图，仍可查看符号和反汇编。"
            };
        }

        var importBySlot = new Dictionary<ulong, CallGraphFunction>();
        var imports = new List<CallGraphFunction>();
        foreach (SymbolInfo symbol in analysis.Symbols
            .Where(s => s.DirectionKey == "import" && s.Value != 0)
            .OrderBy(s => s.Value))
        {
            if (importBySlot.ContainsKey(symbol.Value))
            {
                continue;
            }

            var import = new CallGraphFunction
            {
                Name = symbol.Name,
                DisplayName = CppDemangler.Demangle(symbol.Name),
                Address = symbol.Value,
                Size = 0,
                Is64Bit = analysis.Is64Bit,
                IsImport = true,
                DirectionKey = "import",
                Source = symbol.Source
            };
            importBySlot[symbol.Value] = import;
            imports.Add(import);
        }

        var importTargets = new Dictionary<ulong, CallGraphFunction>(importBySlot);
        ScanPeImportThunks(data, analysis, importBySlot, importTargets, cancellationToken);

        var functionIndex = new FunctionIndex(functions);
        var edges = ScanPeCalls(
            data,
            analysis,
            functionIndex,
            importTargets,
            cancellationToken,
            out int unresolved);

        return new CallGraph
        {
            Functions = functions,
            Imports = imports
                .OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Roots = BuildRoots(functions),
            Edges = edges,
            IsSupported = true,
            Note = DescribePeAnalysisMode(analysis),
            UnresolvedCallCount = unresolved
        };
    }

    private static void ScanPeImportThunks(
        byte[] data,
        BinaryAnalysis analysis,
        Dictionary<ulong, CallGraphFunction> importBySlot,
        Dictionary<ulong, CallGraphFunction> importTargets,
        CancellationToken cancellationToken)
    {
        int scannedBytes = 0;
        foreach (SectionInfo section in analysis.Sections.Where(IsExecutableSection))
        {
            ulong scanSpan = section.ScanSize;
            if (scanSpan == 0 || section.Offset >= (ulong)data.Length)
            {
                continue;
            }

            int length = (int)Math.Min(scanSpan, (ulong)data.Length - section.Offset);
            length = Math.Min(length, MaxScanBytes - scannedBytes);
            if (length <= 0)
            {
                break;
            }

            scannedBytes += length;
            for (int index = 0; index + 6 <= length; index++)
            {
                if ((index & 0xffff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int absolute = (int)section.Offset + index;
                if (data[absolute] != 0xFF || data[absolute + 1] != 0x25)
                {
                    continue;
                }

                if (!TryReadI32(data, (ulong)absolute + 2, true, out int displacement))
                {
                    break;
                }

                ulong callSite = section.Address + (ulong)index;
                if (TryResolvePeImport(analysis, callSite, displacement, importBySlot, out var import))
                {
                    importTargets.TryAdd(callSite, import);
                    index += 5;
                }
            }
        }
    }

    private static List<CallGraphEdge> ScanPeCalls(
        byte[] data,
        BinaryAnalysis analysis,
        FunctionIndex functions,
        Dictionary<ulong, CallGraphFunction> importTargets,
        CancellationToken cancellationToken,
        out int unresolved)
    {
        var accumulators = new Dictionary<(ulong Caller, ulong Callee, string Kind), EdgeAccumulator>();
        unresolved = 0;
        int scannedBytes = 0;
        foreach (SectionInfo section in analysis.Sections.Where(IsExecutableSection))
        {
            ulong scanSpan = section.ScanSize;
            if (scanSpan == 0 || section.Offset >= (ulong)data.Length)
            {
                continue;
            }

            int length = (int)Math.Min(scanSpan, (ulong)data.Length - section.Offset);
            length = Math.Min(length, MaxScanBytes - scannedBytes);
            if (length <= 0)
            {
                break;
            }

            scannedBytes += length;
            ScanPeSection(data, analysis, section, length, functions, importTargets,
                accumulators, cancellationToken, ref unresolved);
            if (accumulators.Count >= MaxEdges)
            {
                break;
            }
        }

        return accumulators.Values
            .Select(edge => new CallGraphEdge
            {
                Caller = edge.Caller,
                Callee = edge.Callee,
                CallSite = edge.CallSite,
                Kind = edge.Kind,
                Count = edge.Count,
                Is64Bit = analysis.Is64Bit
            })
            .OrderBy(edge => edge.Caller.Address)
            .ThenBy(edge => edge.CallSite)
            .ToList();
    }

    private static void ScanPeSection(
        byte[] data,
        BinaryAnalysis analysis,
        SectionInfo section,
        int length,
        FunctionIndex functions,
        Dictionary<ulong, CallGraphFunction> importTargets,
        Dictionary<(ulong Caller, ulong Callee, string Kind), EdgeAccumulator> accumulators,
        CancellationToken cancellationToken,
        ref int unresolved)
    {
        for (int index = 0; index < length; index++)
        {
            if ((index & 0xffff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int absolute = (int)section.Offset + index;
            byte opcode = data[absolute];
            ulong callSite = section.Address + (ulong)index;
            if ((opcode is 0xE8 or 0xE9) && index + 5 <= length)
            {
                if (TryReadI32(data, (ulong)absolute + 1, true, out int displacement))
                {
                    ulong target = unchecked((ulong)((long)callSite + 5 + displacement));
                    AddEdge(callSite, target, opcode == 0xE8 ? "call" : "tail",
                        functions, importTargets, "iat", accumulators, ref unresolved);
                }

                index += 4;
            }
            else if (opcode == 0xEB && index + 2 <= length)
            {
                sbyte displacement = unchecked((sbyte)data[absolute + 1]);
                ulong target = unchecked((ulong)((long)callSite + 2 + displacement));
                AddEdge(callSite, target, "tail", functions, importTargets, "iat",
                    accumulators, ref unresolved);
                index += 1;
            }
            else if (opcode == 0xFF && index + 6 <= length &&
                     data[absolute + 1] is 0x15 or 0x25)
            {
                int displacement = BinaryPrimitives.ReadInt32LittleEndian(
                    data.AsSpan(absolute + 2, 4));
                if (TryResolvePeImport(analysis, callSite, displacement, importTargets, out var import))
                {
                    AddEdge(callSite, import.Address,
                        data[absolute + 1] == 0x15 ? "iat" : "tail",
                        functions, importTargets, "iat", accumulators, ref unresolved);
                }

                index += 5;
            }
        }
    }

    private static bool TryResolvePeImport(
        BinaryAnalysis analysis,
        ulong instructionAddress,
        int displacement,
        Dictionary<ulong, CallGraphFunction> importTargets,
        out CallGraphFunction import)
    {
        if (analysis.Is64Bit)
        {
            ulong slot = unchecked((ulong)((long)instructionAddress + 6 + displacement));
            return importTargets.TryGetValue(slot, out import!);
        }

        uint absolute = unchecked((uint)displacement);
        if (importTargets.TryGetValue(absolute, out import!))
        {
            return true;
        }

        return importTargets.TryGetValue(analysis.ImageBase + absolute, out import!);
    }

    private static List<CallGraphFunction> BuildFunctions(BinaryAnalysis analysis)
    {
        var grouped = analysis.Symbols
            .Where(s => s.TypeName == "FUNC" && s.DirectionKey != "import" && s.Value != 0)
            .GroupBy(s => s.Value)
            .Select(group => group
                .OrderBy(s => s.DirectionKey == "export" ? 0 : 1)
                .ThenBy(s => s.Binding == "GLOBAL" ? 0 : 1)
                .ThenByDescending(s => s.Size)
                .ThenBy(s => s.Name, StringComparer.Ordinal)
                .First())
            .OrderBy(s => s.Value)
            .ToList();

        var functionRanges = InferRanges(grouped, analysis);
        var functions = functionRanges
            .Select(range => new CallGraphFunction
            {
                Name = range.Symbol.Name,
                DisplayName = CppDemangler.Demangle(range.Symbol.Name),
                Address = range.Symbol.Value,
                Size = range.Size,
                Is64Bit = analysis.Is64Bit,
                IsImport = false,
                DirectionKey = range.Symbol.DirectionKey,
                Source = range.Symbol.Source
            })
            .ToList();

        if (analysis.EntryPoint != 0 &&
            !functionRanges.Any(range =>
                analysis.EntryPoint >= range.Symbol.Value &&
                analysis.EntryPoint < range.Symbol.Value + range.Size))
        {
            ulong next = functionRanges
                .Select(range => range.Symbol.Value)
                .Where(value => value > analysis.EntryPoint)
                .DefaultIfEmpty(analysis.EntryPoint + 4)
                .Min();
            functions.Add(new CallGraphFunction
            {
                Name = "<entry>",
                DisplayName = "<entry>",
                Address = analysis.EntryPoint,
                Size = Math.Max(4, next - analysis.EntryPoint),
                Is64Bit = analysis.Is64Bit,
                IsImport = false,
                DirectionKey = "local",
                Source = analysis.BinaryFormat
            });
            functions = functions.OrderBy(f => f.Address).ToList();
        }

        return functions;
    }

    private static List<(SymbolInfo Symbol, ulong Size)> InferRanges(
        List<SymbolInfo> symbols,
        BinaryAnalysis analysis)
    {
        ulong executableEnd = analysis.Sections
            .Where(s => s.Flags.Contains('X') && s.Size > 0)
            .Select(s => s.Address + s.Size)
            .DefaultIfEmpty(0UL)
            .Max();
        var ranges = new List<(SymbolInfo Symbol, ulong Size)>(symbols.Count);
        for (int index = 0; index < symbols.Count; index++)
        {
            var symbol = symbols[index];
            ulong size = symbol.Size;
            if (size == 0)
            {
                ulong next = index + 1 < symbols.Count
                    ? symbols[index + 1].Value
                    : executableEnd;
                size = next > symbol.Value ? next - symbol.Value : 4;
            }

            if (size < 4)
            {
                size = 4;
            }

            ranges.Add((symbol, size));
        }

        return ranges;
    }

    private static List<CallGraphFunction> BuildRoots(List<CallGraphFunction> functions)
    {
        var roots = functions
            .Where(f => f.DirectionKey == "export")
            .OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (roots.Count > 0)
        {
            return roots;
        }

        roots = functions
            .Where(f => !f.IsImport && f.Source != "PDATA")
            .OrderBy(f => f.Address)
            .ToList();
        if (roots.Count > 0)
        {
            return roots;
        }

        roots = functions
            .Where(f => !f.IsImport)
            .OrderBy(f => f.Address)
            .ToList();
        return roots;
    }

    private static List<CallGraphFunction> BuildPltFunctions(
        byte[] data,
        BinaryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var pltSections = analysis.Sections
            .Where(s => s.Name is ".plt" or ".plt.sec" or ".plt.got")
            .Where(s => s.Size > 0 && s.Offset < (ulong)data.Length)
            .ToList();
        if (pltSections.Count == 0)
        {
            return [];
        }

        var symbolNames = ReadDynamicSymbolNames(data, analysis, cancellationToken);
        var gotToSymbol = ReadPltRelocations(data, analysis, symbolNames, cancellationToken);
        if (gotToSymbol.Count == 0)
        {
            return [];
        }

        var result = new List<CallGraphFunction>();
        var seen = new HashSet<ulong>();
        foreach (var section in pltSections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (analysis.Machine == 183)
            {
                ReadAArch64Plt(data, analysis, section, gotToSymbol, result, seen, cancellationToken);
            }
            else if (analysis.Machine is 3 or 62)
            {
                ReadX86Plt(data, analysis, section, gotToSymbol, result, seen, cancellationToken);
            }
        }

        return result;
    }

    private static List<string> ReadDynamicSymbolNames(
        byte[] data,
        BinaryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var dynsym = analysis.Sections.FirstOrDefault(s => s.Name == ".dynsym" && s.Size > 0);
        var dynstr = analysis.Sections.FirstOrDefault(s => s.Name == ".dynstr" && s.Size > 0);
        var names = new List<string>();
        if (dynsym is null || dynstr is null || dynstr.Offset >= (ulong)data.Length)
        {
            return names;
        }

        int entrySize = analysis.Is64Bit ? 24 : 16;
        ulong available = Math.Min(dynsym.Size, (ulong)data.Length - dynsym.Offset);
        int count = (int)Math.Min(available / (ulong)entrySize, 1_000_000);
        for (int index = 0; index < count; index++)
        {
            if ((index & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ulong entry = dynsym.Offset + (ulong)(index * entrySize);
            if (!TryReadU32(data, entry, analysis.IsLittleEndian, out uint nameOffset))
            {
                break;
            }

            names.Add(nameOffset < dynstr.Size
                ? ReadCString(data, dynstr.Offset + nameOffset, dynstr.Size - nameOffset)
                : string.Empty);
        }

        return names;
    }

    private static Dictionary<ulong, string> ReadPltRelocations(
        byte[] data,
        BinaryAnalysis analysis,
        List<string> symbolNames,
        CancellationToken cancellationToken)
    {
        var section = analysis.Sections.FirstOrDefault(s => s.Name is ".rela.plt" or ".rel.plt")
                      ?? analysis.Sections.FirstOrDefault(s =>
                          s.Name.Contains(".rela.plt", StringComparison.Ordinal) ||
                          s.Name.Contains(".rel.plt", StringComparison.Ordinal));
        var result = new Dictionary<ulong, string>();
        if (section is null || section.Size == 0 || section.Offset >= (ulong)data.Length)
        {
            return result;
        }

        bool isRela = section.Name.Contains("rela", StringComparison.OrdinalIgnoreCase);
        int entrySize = analysis.Is64Bit
            ? (isRela ? 24 : 16)
            : (isRela ? 12 : 8);
        ulong available = Math.Min(section.Size, (ulong)data.Length - section.Offset);
        int count = (int)Math.Min(available / (ulong)entrySize, MaxPltEntries);
        for (int index = 0; index < count; index++)
        {
            if ((index & 0xff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ulong entry = section.Offset + (ulong)(index * entrySize);
            ulong relocationOffset;
            ulong info;
            if (analysis.Is64Bit)
            {
                if (!TryReadU64(data, entry, analysis.IsLittleEndian, out relocationOffset) ||
                    !TryReadU64(data, entry + 8, analysis.IsLittleEndian, out info))
                {
                    break;
                }
            }
            else
            {
                if (!TryReadU32(data, entry, analysis.IsLittleEndian, out uint offset32) ||
                    !TryReadU32(data, entry + 4, analysis.IsLittleEndian, out uint info32))
                {
                    break;
                }

                relocationOffset = offset32;
                info = info32;
            }

            int symbolIndex = analysis.Is64Bit
                ? (int)(info >> 32)
                : (int)((info >> 8) & 0x00ffffff);
            if (symbolIndex <= 0 || symbolIndex >= symbolNames.Count)
            {
                continue;
            }

            string name = symbolNames[symbolIndex];
            if (!string.IsNullOrWhiteSpace(name))
            {
                result[relocationOffset] = name;
            }
        }

        return result;
    }

    private static void ReadAArch64Plt(
        byte[] data,
        BinaryAnalysis analysis,
        SectionInfo section,
        Dictionary<ulong, string> gotToSymbol,
        List<CallGraphFunction> result,
        HashSet<ulong> seen,
        CancellationToken cancellationToken)
    {
        int length = (int)Math.Min(section.Size, (ulong)data.Length - section.Offset);
        for (int relative = 0; relative + 16 <= length; relative += 16)
        {
            if ((relative & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            for (int shift = 0; shift <= 4; shift += 4)
            {
                if (!TryReadU32(data, section.Offset + (ulong)(relative + shift),
                        analysis.IsLittleEndian, out uint adrp) ||
                    !TryReadU32(data, section.Offset + (ulong)(relative + shift + 4),
                        analysis.IsLittleEndian, out uint ldr))
                {
                    break;
                }

                if ((adrp & 0x9F000000) != 0x90000000 ||
                    (ldr & 0xFFC00000) != 0xF9400000)
                {
                    continue;
                }

                int adrpRegister = (int)(adrp & 0x1F);
                int ldrBase = (int)((ldr >> 5) & 0x1F);
                if (adrpRegister != ldrBase)
                {
                    continue;
                }

                long immediate = ((long)((adrp >> 5) & 0x7FFFF) << 2) |
                                 ((adrp >> 29) & 0x3);
                immediate = SignExtend(immediate, 21) << 12;
                ulong page = (section.Address + (ulong)(relative + shift)) & ~0xFFFUL;
                ulong got = unchecked((ulong)((long)page + immediate)) +
                            ((ulong)((ldr >> 10) & 0xFFF) * 8);
                ulong stub = section.Address + (ulong)relative;
                if (gotToSymbol.TryGetValue(got, out string? name) &&
                    seen.Add(stub))
                {
                    result.Add(CreateImport(name, stub, analysis));
                }
            }
        }
    }

    private static void ReadX86Plt(
        byte[] data,
        BinaryAnalysis analysis,
        SectionInfo section,
        Dictionary<ulong, string> gotToSymbol,
        List<CallGraphFunction> result,
        HashSet<ulong> seen,
        CancellationToken cancellationToken)
    {
        int length = (int)Math.Min(section.Size, (ulong)data.Length - section.Offset);
        int step = section.Name == ".plt.got" ? 8 : 16;
        for (int relative = 0; relative + 6 <= length; relative += step)
        {
            if ((relative & 0x3ff) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            for (int offset = 0; offset <= 6 && relative + offset + 6 <= length; offset++)
            {
                int absolute = (int)section.Offset + relative + offset;
                if (data[absolute] != 0xFF || data[absolute + 1] != 0x25)
                {
                    continue;
                }

                ulong got;
                if (analysis.Is64Bit)
                {
                    if (!TryReadI32(data, (ulong)absolute + 2, analysis.IsLittleEndian, out int displacement))
                    {
                        continue;
                    }

                    got = unchecked((ulong)((long)section.Address + relative + offset + 6 + displacement));
                }
                else
                {
                    if (!TryReadU32(data, (ulong)absolute + 2, analysis.IsLittleEndian, out uint absoluteGot))
                    {
                        continue;
                    }

                    got = absoluteGot;
                }

                ulong stub = section.Address + (ulong)relative;
                if (gotToSymbol.TryGetValue(got, out string? name) && seen.Add(stub))
                {
                    result.Add(CreateImport(name, stub, analysis));
                }
            }
        }
    }

    private static CallGraphFunction CreateImport(string name, ulong address, BinaryAnalysis analysis) => new()
    {
        Name = name,
        DisplayName = CppDemangler.Demangle(name),
        Address = address,
        Size = 0,
        Is64Bit = analysis.Is64Bit,
        IsImport = true,
        DirectionKey = "import",
        Source = "PLT"
    };

    private static List<CallGraphEdge> ScanCalls(
        byte[] data,
        BinaryAnalysis analysis,
        FunctionIndex functions,
        Dictionary<ulong, CallGraphFunction> pltByAddress,
        CancellationToken cancellationToken,
        out int unresolved)
    {
        var accumulators = new Dictionary<(ulong Caller, ulong Callee, string Kind), EdgeAccumulator>();
        unresolved = 0;
        int scannedBytes = 0;
        foreach (var section in analysis.Sections.Where(IsExecutableSection))
        {
            ulong scanSpan = section.ScanSize;
            if (scanSpan == 0 || section.Offset >= (ulong)data.Length)
            {
                continue;
            }

            int length = (int)Math.Min(scanSpan, (ulong)data.Length - section.Offset);
            length = Math.Min(length, MaxScanBytes - scannedBytes);
            if (length <= 0)
            {
                break;
            }

            scannedBytes += length;
            ScanSection(data, analysis, section, length, functions, pltByAddress, "plt",
                accumulators, cancellationToken, ref unresolved);
            if (accumulators.Count >= MaxEdges)
            {
                break;
            }
        }

        return accumulators.Values
            .Select(edge => new CallGraphEdge
            {
                Caller = edge.Caller,
                Callee = edge.Callee,
                CallSite = edge.CallSite,
                Kind = edge.Kind,
                Count = edge.Count,
                Is64Bit = analysis.Is64Bit
            })
            .OrderBy(edge => edge.Caller.Address)
            .ThenBy(edge => edge.CallSite)
            .ToList();
    }

    private static void ScanSection(
        byte[] data,
        BinaryAnalysis analysis,
        SectionInfo section,
        int length,
        FunctionIndex functions,
        Dictionary<ulong, CallGraphFunction> pltByAddress,
        string importKind,
        Dictionary<(ulong Caller, ulong Callee, string Kind), EdgeAccumulator> accumulators,
        CancellationToken cancellationToken,
        ref int unresolved)
    {
        if (analysis.Machine == 183)
        {
            for (int index = 0; index + 4 <= length; index += 4)
            {
                if ((index & 0xffff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!TryReadU32(data, section.Offset + (ulong)index,
                        analysis.IsLittleEndian, out uint instruction))
                {
                    break;
                }

                bool isCall = (instruction & 0xFC000000) == 0x94000000;
                bool isTail = (instruction & 0xFC000000) == 0x14000000;
                if (!isCall && !isTail)
                {
                    continue;
                }

                long immediate = SignExtend(instruction & 0x03FFFFFF, 26) << 2;
                ulong callSite = section.Address + (ulong)index;
                ulong target = unchecked((ulong)((long)callSite + immediate));
                AddEdge(callSite, target, isCall ? "call" : "tail", functions, pltByAddress, importKind,
                    accumulators, ref unresolved);
            }
        }
        else if (analysis.Machine == 40)
        {
            for (int index = 0; index + 4 <= length; index += 4)
            {
                if ((index & 0xffff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!TryReadU32(data, section.Offset + (ulong)index,
                        analysis.IsLittleEndian, out uint instruction))
                {
                    break;
                }

                bool isCall = (instruction & 0x0F000000) == 0x0B000000;
                bool isTail = (instruction & 0x0F000000) == 0x0A000000;
                if (!isCall && !isTail)
                {
                    continue;
                }

                long immediate = SignExtend(instruction & 0x00FFFFFF, 24) << 2;
                ulong callSite = section.Address + (ulong)index;
                ulong target = unchecked((ulong)((long)callSite + 8 + immediate));
                AddEdge(callSite, target, isCall ? "call" : "tail", functions, pltByAddress, importKind,
                    accumulators, ref unresolved);
            }
        }
        else
        {
            for (int index = 0; index < length; index++)
            {
                if ((index & 0xffff) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int absolute = (int)section.Offset + index;
                byte opcode = data[absolute];
                if ((opcode is 0xE8 or 0xE9) && index + 5 <= length)
                {
                    if (TryReadI32(data, (ulong)absolute + 1, analysis.IsLittleEndian,
                            out int displacement))
                    {
                        ulong callSite = section.Address + (ulong)index;
                        ulong target = unchecked((ulong)((long)callSite + 5 + displacement));
                        AddEdge(callSite, target, opcode == 0xE8 ? "call" : "tail",
                            functions, pltByAddress, importKind, accumulators, ref unresolved);
                    }

                    index += 4;
                }
                else if (opcode == 0xEB && index + 2 <= length)
                {
                    sbyte displacement = unchecked((sbyte)data[absolute + 1]);
                    ulong callSite = section.Address + (ulong)index;
                    ulong target = unchecked((ulong)((long)callSite + 2 + displacement));
                    AddEdge(callSite, target, "tail", functions, pltByAddress, importKind,
                        accumulators, ref unresolved);
                    index += 1;
                }
            }
        }
    }

    private static void AddEdge(
        ulong callSite,
        ulong target,
        string kind,
        FunctionIndex functions,
        Dictionary<ulong, CallGraphFunction> pltByAddress,
        string importKind,
        Dictionary<(ulong Caller, ulong Callee, string Kind), EdgeAccumulator> accumulators,
        ref int unresolved)
    {
        var caller = functions.FindContaining(callSite);
        if (caller is null)
        {
            return;
        }

        CallGraphFunction? callee;
        string finalKind = kind;
        if (pltByAddress.TryGetValue(target, out callee))
        {
            if (callee.IsImport)
            {
                finalKind = importKind;
            }
        }
        else if (!functions.TryGetStart(target, out callee))
        {
            if (kind == "call")
            {
                unresolved++;
            }

            return;
        }

        if (callee.Address == caller.Address && finalKind == "tail")
        {
            return;
        }

        var key = (caller.Address, callee.Address, finalKind);
        if (accumulators.TryGetValue(key, out var existing))
        {
            existing.Count++;
        }
        else
        {
            accumulators[key] = new EdgeAccumulator
            {
                Caller = caller,
                Callee = callee,
                CallSite = callSite,
                Kind = finalKind,
                Count = 1
            };
        }
    }

    private static bool IsExecutableSection(SectionInfo section) =>
        section.ScanSize > 0 &&
        section.Type is not ("BSS" or "NOBITS") &&
        section.Flags.Contains('X');

    private static bool IsSupported(ushort machine) => machine is 3 or 40 or 62 or 183;

    private static bool IsPeSupported(ushort machine) => machine is 0x014C or 0x8664;

    private static string DescribeAnalysisMode(BinaryAnalysis analysis) => analysis.Machine switch
    {
        183 => "ARM64：BL/B 直接调用 + PLT/GOT 导入解析",
        62 => "x86-64：E8/E9/EB 直接调用启发式 + PLT/GOT",
        3 => "x86：E8/E9/EB 直接调用启发式 + PLT/GOT",
        40 => "ARM32：ARM 模式 BL/B；Thumb 代码暂不解析",
        _ => "暂不支持自动调用图"
    };

    private static string DescribePeAnalysisMode(BinaryAnalysis analysis) => analysis.Machine switch
    {
        0x8664 => "PE x86-64：E8/E9/EB 直接调用启发式 + IAT 导入 + .pdata 函数边界",
        0x014C => "PE x86：E8/E9/EB 直接调用启发式 + IAT 导入解析",
        _ => "暂不支持自动调用图"
    };

    private static long SignExtend(long value, int bits)
    {
        long sign = 1L << (bits - 1);
        return (value ^ sign) - sign;
    }

    private static string ReadCString(byte[] data, ulong offset, ulong available)
    {
        if (offset >= (ulong)data.Length || available == 0)
        {
            return string.Empty;
        }

        int start = (int)offset;
        int limit = (int)Math.Min((ulong)data.Length, offset + Math.Min(available, 4096));
        int end = start;
        while (end < limit && data[end] != 0)
        {
            end++;
        }

        return Encoding.UTF8.GetString(data, start, end - start);
    }

    private static bool TryReadU32(byte[] data, ulong offset, bool littleEndian, out uint value)
    {
        value = 0;
        if (offset > int.MaxValue || offset + 4 > (ulong)data.Length)
        {
            return false;
        }

        var span = data.AsSpan((int)offset, 4);
        value = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(span)
            : BinaryPrimitives.ReadUInt32BigEndian(span);
        return true;
    }

    private static bool TryReadI32(byte[] data, ulong offset, bool littleEndian, out int value)
    {
        value = 0;
        if (!TryReadU32(data, offset, littleEndian, out uint raw))
        {
            return false;
        }

        value = unchecked((int)raw);
        return true;
    }

    private static bool TryReadU64(byte[] data, ulong offset, bool littleEndian, out ulong value)
    {
        value = 0;
        if (offset > int.MaxValue || offset + 8 > (ulong)data.Length)
        {
            return false;
        }

        var span = data.AsSpan((int)offset, 8);
        value = littleEndian
            ? BinaryPrimitives.ReadUInt64LittleEndian(span)
            : BinaryPrimitives.ReadUInt64BigEndian(span);
        return true;
    }

    private sealed class EdgeAccumulator
    {
        public required CallGraphFunction Caller { get; init; }
        public required CallGraphFunction Callee { get; init; }
        public required ulong CallSite { get; init; }
        public required string Kind { get; init; }
        public int Count { get; set; }
    }

    private sealed class FunctionIndex
    {
        private readonly List<CallGraphFunction> _functions;
        private readonly Dictionary<ulong, CallGraphFunction> _starts;

        public FunctionIndex(List<CallGraphFunction> functions)
        {
            _functions = functions.OrderBy(f => f.Address).ToList();
            _starts = _functions
                .GroupBy(f => f.Address)
                .ToDictionary(g => g.Key, g => g.First());
        }

        public bool TryGetStart(ulong address, out CallGraphFunction function)
        {
            if (_starts.TryGetValue(address, out var found))
            {
                function = found;
                return true;
            }

            function = null!;
            return false;
        }

        public CallGraphFunction? FindContaining(ulong address)
        {
            int low = 0;
            int high = _functions.Count - 1;
            CallGraphFunction? candidate = null;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                var function = _functions[middle];
                if (function.Address <= address)
                {
                    candidate = function;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return candidate is not null &&
                   address < candidate.Address + candidate.Size
                ? candidate
                : null;
        }
    }
}
