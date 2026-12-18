using System.Globalization;

namespace SoDecompiler.Models;

public sealed class CallGraph
{
    public required IReadOnlyList<CallGraphFunction> Functions { get; init; }
    public required IReadOnlyList<CallGraphFunction> Imports { get; init; }
    public required IReadOnlyList<CallGraphFunction> Roots { get; init; }
    public required IReadOnlyList<CallGraphEdge> Edges { get; init; }
    public required bool IsSupported { get; init; }
    public required string Note { get; init; }
    public int UnresolvedCallCount { get; init; }

    private Dictionary<ulong, CallGraphFunction>? _byAddress;
    private Dictionary<ulong, List<CallGraphEdge>>? _outgoing;
    private Dictionary<ulong, List<CallGraphEdge>>? _incoming;

    public static CallGraph Empty(string note = "尚未分析调用关系。") => new()
    {
        Functions = [],
        Imports = [],
        Roots = [],
        Edges = [],
        IsSupported = false,
        Note = note
    };

    public CallGraphFunction? FindFunction(ulong address)
    {
        EnsureIndexes();
        return _byAddress!.GetValueOrDefault(address);
    }

    public IReadOnlyList<CallGraphEdge> GetOutgoing(ulong address)
    {
        EnsureIndexes();
        return _outgoing!.GetValueOrDefault(address) ?? [];
    }

    public IReadOnlyList<CallGraphEdge> GetIncoming(ulong address)
    {
        EnsureIndexes();
        return _incoming!.GetValueOrDefault(address) ?? [];
    }

    public bool HasCallees(ulong address) => GetOutgoing(address).Count > 0;

    private void EnsureIndexes()
    {
        if (_byAddress is not null)
        {
            return;
        }

        var byAddress = new Dictionary<ulong, CallGraphFunction>();
        foreach (var function in Functions.Concat(Imports))
        {
            byAddress.TryAdd(function.Address, function);
        }

        var outgoing = new Dictionary<ulong, List<CallGraphEdge>>();
        var incoming = new Dictionary<ulong, List<CallGraphEdge>>();
        foreach (var edge in Edges)
        {
            if (!outgoing.TryGetValue(edge.Caller.Address, out var outEdges))
            {
                outEdges = [];
                outgoing[edge.Caller.Address] = outEdges;
            }

            outEdges.Add(edge);

            if (!incoming.TryGetValue(edge.Callee.Address, out var inEdges))
            {
                inEdges = [];
                incoming[edge.Callee.Address] = inEdges;
            }

            inEdges.Add(edge);
        }

        foreach (var list in outgoing.Values)
        {
            list.Sort((left, right) =>
            {
                int name = string.Compare(left.Callee.DisplayName, right.Callee.DisplayName,
                    StringComparison.OrdinalIgnoreCase);
                return name != 0 ? name : left.CallSite.CompareTo(right.CallSite);
            });
        }

        foreach (var list in incoming.Values)
        {
            list.Sort((left, right) =>
            {
                int name = string.Compare(left.Caller.DisplayName, right.Caller.DisplayName,
                    StringComparison.OrdinalIgnoreCase);
                return name != 0 ? name : left.CallSite.CompareTo(right.CallSite);
            });
        }

        _byAddress = byAddress;
        _outgoing = outgoing;
        _incoming = incoming;
    }
}

public sealed class CallGraphFunction
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public required ulong Address { get; init; }
    public required ulong Size { get; init; }
    public required bool Is64Bit { get; init; }
    public required bool IsImport { get; init; }
    public required string DirectionKey { get; init; }
    public required string Source { get; init; }

    public string AddressText => Address == 0 ? "—" : BinaryAnalysis.FormatAddress(Address, Is64Bit);
    public string SizeText => Size == 0 ? "—" : Size.ToString("N0", CultureInfo.CurrentCulture);
    public string KindText => IsImport
        ? "导入"
        : DirectionKey == "export"
            ? "导出"
            : "本地";
    public string SearchText =>
        $"{Name} {DisplayName} {AddressText} {KindText}".ToLowerInvariant();
}

public sealed class CallGraphEdge
{
    public required CallGraphFunction Caller { get; init; }
    public required CallGraphFunction Callee { get; init; }
    public required ulong CallSite { get; init; }
    public required string Kind { get; init; }
    public required int Count { get; init; }
    public required bool Is64Bit { get; init; }

    public string KindText => Kind switch
    {
        "tail" => "尾调用",
        "plt" => "PLT 导入",
        "iat" => "IAT 导入",
        _ => "调用"
    };

    public string CallSiteText => BinaryAnalysis.FormatAddress(CallSite, Is64Bit);
}
