using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SoDecompiler.Models;

public enum CodeNodeKind
{
    Namespace,
    Class,
    Struct,
    Union,
    Interface,
    Enum,
    Record,
    Delegate,
    Method,
    Constructor,
    Destructor,
    Property,
    Indexer,
    Field,
    Event,
    Operator,
    EnumMember,
    Function,
    GlobalVariable,
    TypeAlias
}

public sealed class CodeTreeNode : INotifyPropertyChanged
{
    private bool _isExpanded;

    public CodeNodeKind Kind { get; init; }
    public string KindText { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Signature { get; init; } = string.Empty;
    public int StartLine { get; init; }
    public int EndLine { get; init; }
    public int StartColumn { get; init; } = 1;
    public string LineText => $"L{StartLine}";
    public ObservableCollection<CodeTreeNode> Children { get; } = [];

    public string KindKey => Kind switch
    {
        CodeNodeKind.Namespace => "namespace",
        CodeNodeKind.Class or CodeNodeKind.Struct or CodeNodeKind.Union or CodeNodeKind.Interface or
            CodeNodeKind.Enum or CodeNodeKind.Record or CodeNodeKind.Delegate or CodeNodeKind.TypeAlias => "type",
        CodeNodeKind.Field or CodeNodeKind.GlobalVariable => "field",
        _ => "member"
    };

    public string SearchText => $"{DisplayName}\n{Signature}";

    public string ToolTip => string.IsNullOrWhiteSpace(Signature)
        ? $"{KindText} · {DisplayName}\n第 {StartLine} 行"
        : $"{KindText} · {DisplayName}\n第 {StartLine} 行\n{Signature}";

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
        }
    }

    public CodeTreeNode CloneShallow(bool isExpanded = false)
    {
        return new CodeTreeNode
        {
            Kind = Kind,
            KindText = KindText,
            DisplayName = DisplayName,
            Signature = Signature,
            StartLine = StartLine,
            EndLine = EndLine,
            StartColumn = StartColumn,
            IsExpanded = isExpanded
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
