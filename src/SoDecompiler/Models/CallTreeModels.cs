using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SoDecompiler.Models;

public sealed class CallTreeNode : INotifyPropertyChanged
{
    private readonly CallGraph? _graph;
    private readonly HashSet<ulong> _ancestors;
    private bool _childrenLoaded;
    private bool _isExpanded;

    private CallTreeNode()
    {
        DisplayName = "加载中…";
        AddressText = string.Empty;
        BadgeText = string.Empty;
        EdgeText = string.Empty;
        ToolTip = "展开后加载调用关系";
        IsPlaceholder = true;
        _ancestors = [];
    }

    public CallTreeNode(
        CallGraph graph,
        CallGraphFunction function,
        CallGraphFunction? caller,
        CallGraphEdge? edge,
        HashSet<ulong> ancestors)
    {
        _graph = graph;
        _ancestors = ancestors;
        Function = function;
        Caller = caller;
        Edge = edge;
        DisplayName = function.DisplayName;
        AddressText = function.AddressText;
        BadgeText = function.KindText;
        ToolTip = $"{function.Name}\n{function.AddressText} · {function.KindText} · {function.SizeText} bytes";
        EdgeText = edge is null
            ? string.Empty
            : $"{edge.KindText} @ {edge.CallSiteText}" + (edge.Count > 1 ? $" ×{edge.Count}" : string.Empty);
        IsCycle = caller is not null && ancestors.Contains(function.Address);
        if (IsCycle)
        {
            EdgeText = string.IsNullOrEmpty(EdgeText)
                ? "↻ 递归引用"
                : $"{EdgeText} · ↻ 递归";
        }
        else if (!function.IsImport && graph.HasCallees(function.Address))
        {
            Children.Add(new CallTreeNode());
        }
    }

    public CallGraphFunction? Function { get; }
    public CallGraphFunction? Caller { get; }
    public CallGraphEdge? Edge { get; }
    public bool IsPlaceholder { get; }
    public bool IsCycle { get; }
    public string DisplayName { get; }
    public string AddressText { get; }
    public string BadgeText { get; }
    public string EdgeText { get; }
    public string ToolTip { get; }
    public string SearchText =>
        $"{DisplayName} {Function?.Name} {AddressText} {BadgeText}".ToLowerInvariant();
    public ObservableCollection<CallTreeNode> Children { get; } = [];

    public bool CanDecompile => Function is { IsImport: false, Size: > 0 };

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
            if (value)
            {
                LoadChildren();
            }
        }
    }

    public void LoadChildren()
    {
        if (_childrenLoaded || IsPlaceholder || IsCycle || _graph is null || Function is null)
        {
            return;
        }

        _childrenLoaded = true;
        Children.Clear();
        var nextAncestors = new HashSet<ulong>(_ancestors) { Function.Address };
        foreach (var edge in _graph.GetOutgoing(Function.Address))
        {
            Children.Add(new CallTreeNode(_graph, edge.Callee, Function, edge, nextAncestors));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class CallEdgeView
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required CallGraphFunction Target { get; init; }
}
