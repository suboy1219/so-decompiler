using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Highlighting;
using Microsoft.Win32;
using SoDecompiler.Models;
using SoDecompiler.Services;

namespace SoDecompiler;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService = new();
    private readonly RetDecRunner _runner = new();
    private readonly DotNetDecompiler _dotNetDecompiler = new();
    private readonly DispatcherTimer _elapsedTimer;
    private AppSettings _settings;
    private BackendInfo _backend = BackendInfo.Missing;
    private BinaryAnalysis? _analysis;
    private IFixPatchResult? _ifixAnalysis;
    private ICollectionView? _symbolView;
    private ICollectionView? _stringView;
    private ICollectionView? _callRootView;
    private readonly ObservableCollection<CallTreeNode> _callRoots = [];
    private const int MaxRecentFiles = 5;
    private readonly ObservableCollection<RecentFileItem> _recentFiles = [];
    private CallTreeNode? _selectedCallNode;
    private string _callGraphBaseNote = string.Empty;
    private CancellationTokenSource? _analysisCancellation;
    private CancellationTokenSource? _decompileCancellation;
    private IHighlightingDefinition? _codeHighlighting;
    private IHighlightingDefinition? _cSharpHighlighting;
    private string? _outputDirectory;
    private string? _codeOutputPath;
    private bool _codeIsCSharp;
    private const double DefaultCodeStructureWidth = 300;
    private const int MaxCodeOutlineLength = 8_000_000;
    private List<CodeTreeNode> _codeOutlineRoots = [];
    private int _codeOutlineTotalCount;
    private bool _suppressCodeOutlineFilter;
    private bool _codeStructureVisible;
    private DateTime _operationStarted;
    private bool _isBusy;
    private bool _isClosing;

    public MainWindow()
    {
        _settings = _settingsService.Load();
        _settings.RecentFiles ??= [];
        ThemeManager.Apply(ThemeManager.Parse(_settings.Theme));
        InitializeComponent();
        AppVersionText.Text = $"v{ProjectConstants.CurrentVersionText}";
        RecentFilesList.ItemsSource = _recentFiles;
        RefreshRecentFiles();
        Activated += (_, _) => RefreshRecentFiles();
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => UpdateElapsedText();
        InitializeCodeEditor();
        RefreshBackendUi();
        UpdateThemeUi();
        AppendLog($"SO Decompiler v{ProjectConstants.CurrentVersionText} 已启动。");
        AppendLog(_backend.IsReady
            ? $"已载入反编译内核：{_backend.ExecutablePath}"
            : "未找到 RetDec 后端，可点击左下角“配置”手工指定。");
    }

    private void InitializeCodeEditor()
    {
        try
        {
            IHighlightingDefinition? cpp = HighlightingManager.Instance.GetDefinition("C++");
            IHighlightingDefinition? csharp = HighlightingManager.Instance.GetDefinition("C#");
            _codeHighlighting = cpp ?? csharp;
            _cSharpHighlighting = csharp ?? cpp;
            CodeEditor.SyntaxHighlighting = _codeHighlighting;
            CodeEditor.Options.EnableHyperlinks = false;
            CodeEditor.Options.EnableEmailHyperlinks = false;
            CodeEditor.Options.EnableTextDragDrop = false;
            CodeEditor.Options.HighlightCurrentLine = false;
            CodeEditor.Options.ShowEndOfLine = false;
            CodeEditor.Options.ShowSpaces = false;
            CodeEditor.Options.ShowTabs = false;
        }
        catch
        {
            _codeHighlighting = null;
            _cSharpHighlighting = null;
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        WindowThemeService.ApplyTitleBar(this);

        string? commandLineFile = Environment
            .GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(path => !path.StartsWith('-') && File.Exists(path));

        if (commandLineFile is not null)
        {
            await LoadFileAsync(commandLineFile);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isBusy && !_isClosing)
        {
            var result = MessageBox.Show(
                this,
                "当前任务仍在运行。退出会终止分析进程，确定要退出吗？",
                "SO Decompiler",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        _isClosing = true;
        _analysisCancellation?.Cancel();
        _decompileCancellation?.Cancel();
        _elapsedTimer.Stop();
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        await ChooseFileAsync();
    }

    private async Task ChooseFileAsync()
    {
        if (_isBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择要分析的 ELF 共享库、PE DLL/EXE 或 IFix 补丁",
            Filter =
                "支持的文件 (*.so;*.elf;*.dll;*.exe;*.sys;*.bytes;*.patch)|*.so;*.elf;*.dll;*.exe;*.sys;*.bytes;*.patch|" +
                "ELF 共享库 (*.so;*.elf)|*.so;*.elf|" +
                "PE 可执行文件 (*.dll;*.exe;*.sys)|*.dll;*.exe;*.sys|" +
                "IFix 补丁 (*.patch.bytes;*.bytes)|*.patch.bytes;*.bytes|" +
                "所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (_analysis is not null)
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_analysis.FilePath);
        }
        else if (_ifixAnalysis is not null)
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_ifixAnalysis.FilePath);
        }

        if (dialog.ShowDialog(this) == true)
        {
            await LoadFileAsync(dialog.FileName);
        }
    }

    private void RememberRecentFile(string path, bool? lastAnalysisSucceeded = null)
    {
        string? fullPath = NormalizeFullPath(path);
        if (fullPath is null)
        {
            return;
        }

        var entries = _settings.RecentFiles;
        entries.RemoveAll(entry =>
        {
            string? existingPath = NormalizeFullPath(entry.Path);
            return existingPath is null || !File.Exists(existingPath);
        });
        entries.RemoveAll(entry =>
            string.Equals(NormalizeFullPath(entry.Path), fullPath, StringComparison.OrdinalIgnoreCase));
        entries.Add(new RecentFileEntry
        {
            Path = fullPath,
            LastOpenedAt = DateTimeOffset.Now,
            LastAnalysisSucceeded = lastAnalysisSucceeded
        });

        if (entries.Count > MaxRecentFiles)
        {
            _settings.RecentFiles = entries
                .OrderByDescending(entry => entry.LastOpenedAt)
                .Take(MaxRecentFiles)
                .ToList();
        }

        SaveRecentFiles();
        RefreshRecentFiles();
    }

    private void RefreshRecentFiles()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<RecentFileItem>();
        foreach (var entry in _settings.RecentFiles.OrderByDescending(entry => entry.LastOpenedAt))
        {
            string? fullPath = NormalizeFullPath(entry.Path);
            if (fullPath is null || !File.Exists(fullPath) || !seen.Add(fullPath))
            {
                continue;
            }

            items.Add(new RecentFileItem(fullPath, entry.LastOpenedAt, entry.LastAnalysisSucceeded));
            if (items.Count >= MaxRecentFiles)
            {
                break;
            }
        }

        _recentFiles.Clear();
        foreach (var item in items)
        {
            _recentFiles.Add(item);
        }

        bool hasRecentFiles = _recentFiles.Count > 0;
        RecentFilesList.Visibility = hasRecentFiles ? Visibility.Visible : Visibility.Collapsed;
        RecentFilesEmpty.Visibility = hasRecentFiles ? Visibility.Collapsed : Visibility.Visible;
        ClearRecentButton.Visibility = hasRecentFiles ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveRecentFiles()
    {
        try
        {
            _settingsService.Save(_settings);
        }
        catch (Exception exception)
        {
            AppendLog($"保存最近文件失败：{exception.Message}");
        }
    }

    private static string? NormalizeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private async void RecentFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button { DataContext: RecentFileItem item })
        {
            return;
        }

        if (!File.Exists(item.FullPath))
        {
            _settings.RecentFiles.RemoveAll(entry =>
                string.Equals(NormalizeFullPath(entry.Path), item.FullPath, StringComparison.OrdinalIgnoreCase));
            SaveRecentFiles();
            RefreshRecentFiles();
            MessageBox.Show(
                this,
                "该文件已被移动或删除，已从最近文件中移除。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await LoadFileAsync(item.FullPath);
    }

    private void ClearRecentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.RecentFiles.Count == 0)
        {
            return;
        }

        _settings.RecentFiles.Clear();
        SaveRecentFiles();
        RefreshRecentFiles();
    }

    private async Task LoadFileAsync(string path)
    {
        if (_isBusy || _isClosing)
        {
            return;
        }

        if (!File.Exists(path))
        {
            MessageBox.Show(this, "文件不存在。", "SO Decompiler", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        RememberRecentFile(path);
        if (IFixPatchAnalyzer.HasIFixMagic(path))
        {
            await LoadIFixAsync(path);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _analysisCancellation = cancellation;
        ResetForLoad(path);
        SetBusy(true, "正在分析文件", "读取文件头、节表、符号与安全属性…");

        try
        {
            var analysis = await BinaryAnalyzer.AnalyzeAsync(path, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ApplyAnalysis(analysis);
            RememberRecentFile(analysis.FilePath, true);
            SetBusy(
                false,
                "分析完成",
                $"{analysis.Architecture} · {analysis.NeededLibraries.Count} 个依赖 · {analysis.Symbols.Count} 个符号");
            AppendLog(
                $"分析完成：{analysis.BinaryFormat} {analysis.Architecture}，{analysis.SectionCount} 个节区，" +
                $"{analysis.SegmentCount} 个程序段，{analysis.ImportCount} 个导入，{analysis.ExportCount} 个导出，" +
                $"{analysis.NeededLibraries.Count} 个依赖。");
            AppendLog(
                $"调用关系：{analysis.CallGraph.Functions.Count} 个函数，" +
                $"{analysis.CallGraph.Edges.Count} 条调用边，" +
                $"{analysis.CallGraph.Imports.Count} 个{(analysis.BinaryFormat == "PE" ? " IAT" : " PLT")}导入" +
                (analysis.CallGraph.UnresolvedCallCount > 0
                    ? $"，{analysis.CallGraph.UnresolvedCallCount} 个未解析目标。"
                    : "。"));
            if (analysis.IsManaged)
            {
                AppendLog(analysis.IsManagedIlOnly
                    ? "检测到 .NET/CLI IL-only 程序集：将使用内置 .NET 反编译引擎还原 C# 代码。"
                    : "检测到 .NET/CLI 混合模式程序集：将使用内置 .NET 反编译引擎还原托管 C# 代码。");
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing)
            {
                SetBusy(false, "已取消", "文件分析已取消。");
                AppendLog("用户取消了文件分析。");
            }
        }
        catch (Exception exception)
        {
            RememberRecentFile(path, false);
            _analysis = null;
            OverviewContent.Visibility = Visibility.Collapsed;
            OverviewEmptyState.Visibility = Visibility.Visible;
            OverviewEmptyTitle.Text = "无法解析此文件";
            OverviewEmptyDetail.Text = exception.Message;
            HeaderBadgeText.Text = "无效文件";
            SelectedFileMeta.Text = "文件解析失败";
            SetBusy(false, "分析失败", exception.Message);
            AppendLog($"分析失败：{exception.Message}");
            if (!_isClosing)
            {
                MessageBox.Show(
                    this,
                    $"无法分析该文件：\n\n{exception.Message}\n\n请确认它是有效的 ELF 共享库或 PE（DLL/EXE）文件。",
                    "SO Decompiler",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
                cancellation.Dispose();
            }

            UpdateActionStates();
        }
    }

    private void ResetForLoad(string path)
    {
        _analysis = null;
        _ifixAnalysis = null;
        _symbolView = null;
        _stringView = null;
        _callRootView = null;
        _selectedCallNode = null;
        _callGraphBaseNote = string.Empty;
        _callRoots.Clear();
        SymbolGrid.ItemsSource = null;
        StringGrid.ItemsSource = null;
        SectionsGrid.ItemsSource = null;
        SegmentsGrid.ItemsSource = null;
        SecurityItems.ItemsSource = null;
        DependenciesItems.ItemsSource = null;
        CallTreeView.ItemsSource = null;
        IFixMethodList.ItemsSource = null;
        IFixMethodCountText.Text = "0 个方法";
        IFixSummaryText.Text = "尚未载入补丁";
        IFixProfileText.Text = "IFIXPKG1";
        IFixMethodTitle.Text = "选择一个方法";
        IFixMethodMeta.Text = "载入 IFix 补丁后在此查看方法体";
        IFixPseudoCodeBox.Clear();
        IFixIlBox.Clear();
        IFixTab.Visibility = Visibility.Collapsed;
        SelectedFileKindText.Text = "BIN";
        DependencyTitleText.Text = "动态依赖";
        DependenciesEmpty.Text = "无 DT_NEEDED 动态依赖";
        BuildIdLabelText.Text = "BUILD ID";
        SonameLabelText.Text = "SONAME";
        RunpathLabelText.Text = "RUNPATH";
        DependenciesEmpty.Visibility = Visibility.Visible;
        SymbolFilterBox.Text = string.Empty;
        StringFilterBox.Text = string.Empty;
        CallTreeFilterBox.Text = string.Empty;
        CallGraphSummaryText.Text = "调用关系";
        CallGraphNoteText.Text = string.Empty;
        CallTreeEmptyText.Text = "正在等待文件分析…";
        CallTreeEmptyText.Visibility = Visibility.Visible;
        UpdateCallSelection(null);
        OverviewContent.Visibility = Visibility.Collapsed;
        OverviewEmptyState.Visibility = Visibility.Visible;
        OverviewEmptyTitle.Text = "正在解析文件…";
        OverviewEmptyDetail.Text = path;
        TitleFileText.Text = Path.GetFileName(path);
        TitlePathText.Text = path;
        TitlePathText.ToolTip = path;
        Title = $"SO Decompiler · {Path.GetFileName(path)}";
        HeaderBadgeText.Text = "解析中";
        SelectedFileCard.Visibility = Visibility.Visible;
        SelectedFileName.Text = Path.GetFileName(path);
        SelectedFileMeta.Text = "正在读取文件结构…";
        SelectedFileName.ToolTip = path;
        SelectedFileMeta.ToolTip = path;
        ResetOutputState();
        LogBox.Clear();
        AppendLog($"开始分析：{path}");
        MainTabs.SelectedItem = OverviewTab;
    }

    private async Task LoadIFixAsync(string path)
    {
        var cancellation = new CancellationTokenSource();
        _analysisCancellation = cancellation;
        ResetForLoad(path);
        SelectedFileKindText.Text = "IFX";
        SelectedFileMeta.Text = "正在读取 IFix 补丁…";
        OverviewEmptyTitle.Text = "正在解析 IFix 补丁…";
        OverviewEmptyDetail.Text = path;
        HeaderBadgeText.Text = "IFix";
        SetBusy(true, "正在分析 IFix 补丁", "读取指令表、类型、方法体与热更方法…");

        try
        {
            IFixPatchResult result = await IFixPatchAnalyzer.AnalyzeAsync(path, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ApplyIFixAnalysis(result);
            RememberRecentFile(result.FilePath, true);
            SetBusy(
                false,
                "分析完成",
                $"IFix 补丁 · {result.FixCount} 个热更方法 · {result.MethodBodyCount} 个方法体");
            AppendLog(
                $"IFix 补丁解析完成：v{result.Version}，{result.Blocks.Count} 个补丁块，" +
                $"{result.FixCount} 个热更方法，{result.MethodBodyCount} 个方法体，" +
                $"{result.Methods.Count} 个可查看方法。");
            foreach (IFixPatchBlock block in result.Blocks)
            {
                AppendLog(
                    $"  {block.AssemblyName}: 指令表 {block.ProfileName}，" +
                    $"{block.ExternMethods.Count} 个外部方法，{block.Fields.Count} 个字段，" +
                    $"{block.Fixes.Count} 个热更。");
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing)
            {
                IFixTab.Visibility = Visibility.Collapsed;
                OverviewEmptyTitle.Text = "已取消";
                OverviewEmptyDetail.Text = "IFix 补丁解析已取消。";
                HeaderBadgeText.Text = "已取消";
                SelectedFileMeta.Text = "IFix 解析已取消";
                SetBusy(false, "已取消", "IFix 补丁解析已取消。");
                AppendLog("用户取消了 IFix 补丁解析。");
            }
        }
        catch (Exception exception)
        {
            RememberRecentFile(path, false);
            _analysis = null;
            _ifixAnalysis = null;
            IFixTab.Visibility = Visibility.Collapsed;
            MainTabs.SelectedItem = OverviewTab;
            OverviewContent.Visibility = Visibility.Collapsed;
            OverviewEmptyState.Visibility = Visibility.Visible;
            OverviewEmptyTitle.Text = "无法解析此 IFix 补丁";
            OverviewEmptyDetail.Text = exception.Message;
            HeaderBadgeText.Text = "无效补丁";
            SelectedFileKindText.Text = "IFX";
            SelectedFileMeta.Text = "IFix 解析失败";
            SetBusy(false, "分析失败", exception.Message);
            AppendLog($"IFix 解析失败：{exception.Message}");
            if (!_isClosing)
            {
                MessageBox.Show(
                    this,
                    $"无法解析该 IFix 补丁：\n\n{exception.Message}\n\n" +
                    "请确认它是 InjectFix 生成的 IFIXPKG1 补丁，且指令表版本受支持。",
                    "SO Decompiler",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
                cancellation.Dispose();
            }

            UpdateActionStates();
        }
    }

    private void ApplyIFixAnalysis(IFixPatchResult result)
    {
        _analysis = null;
        _ifixAnalysis = result;
        string profiles = string.Join(
            " / ",
            result.Blocks
                .Select(block => block.ProfileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        if (profiles.Length == 0)
        {
            profiles = "未识别指令表";
        }

        string profileSources = string.Join(
            "；",
            result.Blocks
                .Select(block => IFixOpcodeProfile.Find(block.Magic)?.Source)
                .Where(source => !string.IsNullOrWhiteSpace(source))
                .Distinct(StringComparer.OrdinalIgnoreCase));

        string blockSummary = string.Join(
            "；",
            result.Blocks.Select(block =>
                $"{block.AssemblyName}: {block.Fixes.Count} 热更 / {block.Methods.Count} 方法体 / " +
                $"{block.ExternMethods.Count} 外部方法 / {block.Fields.Count} 字段"));

        IFixSummaryText.Text =
            $"v{result.Version} · {result.Blocks.Count} 个补丁块 · " +
            $"{result.FixCount} 个热更方法 · {result.MethodBodyCount} 个方法体 · " +
            $"{FileSizeFormatter.Format(result.FileSize)}\n{blockSummary}";
        IFixSummaryText.ToolTip = blockSummary;
        IFixProfileText.Text = profiles;
        IFixProfileText.ToolTip = profileSources.Length > 0
            ? $"指令表来源：{profileSources}"
            : profiles;
        IFixMethodCountText.Text = $"{result.Methods.Count} 个方法";
        IFixMethodList.ItemsSource = result.Methods;

        TitleFileText.Text = result.FileName;
        TitlePathText.Text = result.FilePath;
        TitlePathText.ToolTip = result.FilePath;
        Title = $"SO Decompiler · {result.FileName}";
        HeaderBadgeText.Text = "IFIXPKG1";
        SelectedFileCard.Visibility = Visibility.Visible;
        SelectedFileKindText.Text = "IFX";
        SelectedFileName.Text = result.FileName;
        SelectedFileMeta.Text =
            $"IFix 补丁 v{result.Version} · {result.FixCount} 个热更方法 · " +
            $"{FileSizeFormatter.Format(result.FileSize)}";
        SelectedFileName.ToolTip = result.FilePath;
        SelectedFileMeta.ToolTip = result.FilePath;

        OverviewContent.Visibility = Visibility.Collapsed;
        OverviewEmptyState.Visibility = Visibility.Visible;
        OverviewEmptyTitle.Text = "IFix 补丁已解析";
        OverviewEmptyDetail.Text =
            $"{result.FixCount} 个热更方法已载入“IFix 补丁”页。\n{blockSummary}";
        IFixTab.Visibility = Visibility.Visible;
        MainTabs.SelectedItem = IFixTab;

        if (result.Methods.Count > 0)
        {
            IFixMethodList.SelectedIndex = 0;
        }
        else
        {
            ShowIFixMethod(null);
        }
    }

    private void IFixMethodList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowIFixMethod(IFixMethodList.SelectedItem as IFixMethodView);
    }

    private void ShowIFixMethod(IFixMethodView? method)
    {
        if (method is null)
        {
            IFixMethodTitle.Text = "没有可显示的方法";
            IFixMethodMeta.Text = "该补丁不包含方法体，或补丁结构未能解析出方法。";
            IFixPseudoCodeBox.Clear();
            IFixIlBox.Clear();
            return;
        }

        IFixMethodTitle.Text = method.Title;
        IFixMethodTitle.ToolTip = method.Title;
        IFixMethodMeta.Text = (method.IsFixed ? "热更覆盖 · " : "附加方法体 · ") + method.Subtitle;
        IFixMethodMeta.ToolTip = method.Subtitle;
        IFixPseudoCodeBox.Text = method.PseudoCode;
        IFixIlBox.Text = method.Disassembly;
        IFixPseudoCodeBox.ScrollToHome();
        IFixIlBox.ScrollToHome();
    }

    private void CopyIFixCodeButton_Click(object sender, RoutedEventArgs e)
    {
        CopyIFixText(IFixPseudoCodeBox.Text, "IFix 伪 C# 已复制到剪贴板");
    }

    private void CopyIFixIlButton_Click(object sender, RoutedEventArgs e)
    {
        CopyIFixText(IFixIlBox.Text, "IFix IL 已复制到剪贴板");
    }

    private void CopyIFixText(string text, string status)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            StatusFooterText.Text = status;
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"复制失败：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ApplyAnalysis(BinaryAnalysis analysis)
    {
        _analysis = analysis;
        bool isPe = analysis.BinaryFormat == "PE";
        CodeTab.Header = analysis.IsManaged ? "C# 代码" : "C 伪代码";
        ResetCodeView(
            "尚未生成反编译结果",
            analysis.IsManaged
                ? "点击左侧“开始反编译”还原 .NET C# 代码"
                : "点击左侧“开始反编译”生成 C 伪代码");
        OverviewEmptyState.Visibility = Visibility.Collapsed;
        OverviewContent.Visibility = Visibility.Visible;
        TitleFileText.Text = analysis.FileName;
        TitlePathText.Text = analysis.FilePath;
        TitlePathText.ToolTip = analysis.FilePath;
        HeaderBadgeText.Text = $"{analysis.ClassText} · {analysis.Architecture}";
        Title = $"SO Decompiler · {analysis.FileName}";
        SelectedFileCard.Visibility = Visibility.Visible;
        SelectedFileKindText.Text = analysis.BinaryFormat;
        SelectedFileName.Text = analysis.FileName;
        SelectedFileMeta.Text = $"{analysis.ClassText} · {analysis.Architecture} · {analysis.FileSizeText}";

        ArchValue.Text = analysis.Architecture;
        ArchDetail.Text = analysis.ArchitectureLine;
        TypeValue.Text = analysis.FileType;
        TypeDetail.Text = analysis.OsAbi;
        SizeValue.Text = analysis.FileSizeText;
        SizeDetail.Text = isPe
            ? $"{analysis.SectionCount} 个节区 · {analysis.BinaryFormat}"
            : $"{analysis.SectionCount} 个节区 · {analysis.SegmentCount} 个程序段";
        CountsValue.Text = $"{analysis.ImportCount} / {analysis.ExportCount}";
        CountsDetail.Text = "导入 / 导出";

        ShaText.Text = analysis.Sha256;
        ShaText.ToolTip = analysis.Sha256;
        EntryText.Text = analysis.EntryPointHex;

        BuildIdLabelText.Text = isPe ? "PDB GUID / 时间戳" : "BUILD ID";
        SonameLabelText.Text = isPe ? "IMAGE BASE" : "SONAME";
        RunpathLabelText.Text = isPe ? "子系统" : "RUNPATH";
        DependencyTitleText.Text = isPe ? "导入 DLL" : "动态依赖";
        DependenciesEmpty.Text = isPe ? "无导入 DLL" : "无 DT_NEEDED 动态依赖";

        if (isPe)
        {
            SonameText.Text = BinaryAnalysis.FormatAddress(analysis.ImageBase, analysis.Is64Bit);
            SonameText.ToolTip = "首选加载基址，界面中的地址均按该基址显示。";
            RunpathText.Text = string.IsNullOrWhiteSpace(analysis.Subsystem) ? "—" : analysis.Subsystem;
            RunpathText.ToolTip = "PE Subsystem";
        }
        else
        {
            SonameText.Text = string.IsNullOrWhiteSpace(analysis.Soname) ? "—" : analysis.Soname;
            SonameText.ToolTip = analysis.Soname;
            RunpathText.Text = !string.IsNullOrWhiteSpace(analysis.RunPath)
                ? analysis.RunPath
                : !string.IsNullOrWhiteSpace(analysis.RPath)
                    ? $"RPATH · {analysis.RPath}"
                    : "—";
            RunpathText.ToolTip = RunpathText.Text;
        }

        BuildIdText.Text = analysis.BuildId ?? "—";
        BuildIdText.ToolTip = isPe && !string.IsNullOrWhiteSpace(analysis.PdbPath)
            ? analysis.PdbPath
            : analysis.BuildId;
        AbiText.Text = isPe
            ? $"Windows PE · {analysis.SectionCount} 节" +
              (analysis.HasDebugInfo ? " · 含调试信息" : string.Empty) +
              (analysis.IsManaged ? " · .NET/CLI" : string.Empty)
            : $"{analysis.OsAbi} · {analysis.SectionCount} 节 / {analysis.SegmentCount} 段" +
              (analysis.HasDebugInfo ? " · 含调试信息" : string.Empty);

        DependencyCountText.Text = $"{analysis.NeededLibraries.Count} 项";
        if (analysis.NeededLibraries.Count > 0)
        {
            DependenciesItems.ItemsSource = analysis.NeededLibraries;
            DependenciesItems.Visibility = Visibility.Visible;
            DependenciesEmpty.Visibility = Visibility.Collapsed;
        }
        else
        {
            DependenciesItems.ItemsSource = null;
            DependenciesItems.Visibility = Visibility.Collapsed;
            DependenciesEmpty.Visibility = Visibility.Visible;
        }

        SecurityItems.ItemsSource = analysis.Security;

        SymbolCountText.Text =
            $"{analysis.Symbols.Count} 个符号 · {analysis.ImportCount} 导入 / {analysis.ExportCount} 导出";
        _symbolView = CollectionViewSource.GetDefaultView(analysis.Symbols);
        _symbolView.Filter = FilterSymbol;
        SymbolGrid.ItemsSource = _symbolView;

        SectionCountText.Text = $"节区 · {analysis.SectionCount}";
        SectionsGrid.ItemsSource = analysis.Sections;
        SegmentCountText.Text = isPe ? "程序段 · PE 无段表" : $"程序段 · {analysis.SegmentCount}";
        SegmentsGrid.ItemsSource = analysis.Segments;

        StringCountText.Text = $"{analysis.Strings.Count} 条字符串";
        StringTruncatedText.Text = analysis.StringsTruncated
            ? $"  ·  已截断到 {analysis.Strings.Count} 条"
            : string.Empty;
        _stringView = CollectionViewSource.GetDefaultView(analysis.Strings);
        _stringView.Filter = FilterString;
        StringGrid.ItemsSource = _stringView;

        var callGraph = analysis.CallGraph;
        _callGraphBaseNote = callGraph.Note +
            (callGraph.UnresolvedCallCount > 0
                ? $" · {callGraph.UnresolvedCallCount} 个未解析调用目标"
                : string.Empty);
        _callRootView = CollectionViewSource.GetDefaultView(_callRoots);
        _callRootView.Filter = null;
        CallTreeView.ItemsSource = _callRootView;
        CallGraphSummaryText.Text =
            $"{callGraph.Functions.Count} 个函数 · {callGraph.Edges.Count} 条调用边 · {callGraph.Imports.Count} 个导入";
        RebuildCallRoots(CallTreeFilterBox.Text.Trim());

        MainTabs.SelectedItem = OverviewTab;
        UpdateActionStates();
    }

    private bool FilterSymbol(object item)
    {
        if (item is not SymbolInfo symbol)
        {
            return false;
        }

        string filter = SymbolFilterBox.Text.Trim();
        return filter.Length == 0 ||
               symbol.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private bool FilterString(object item)
    {
        if (item is not StringInfo text)
        {
            return false;
        }

        string filter = StringFilterBox.Text.Trim();
        return filter.Length == 0 ||
               text.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void SymbolFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _symbolView?.Refresh();
    }

    private void StringFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _stringView?.Refresh();
    }

    private void RebuildCallRoots(string filter)
    {
        if (_analysis is null)
        {
            return;
        }

        var callGraph = _analysis.CallGraph;
        _callRoots.Clear();

        IEnumerable<CallGraphFunction> functions = filter.Length == 0
            ? callGraph.Roots
            : callGraph.Functions
                .Concat(callGraph.Imports)
                .Where(function =>
                    function.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .GroupBy(function => function.Address)
                .Select(group => group.First())
                .OrderBy(function =>
                    function.IsImport ? 2 : function.DirectionKey == "export" ? 0 : 1)
                .ThenBy(function => function.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(function => function.Address);

        foreach (var function in functions)
        {
            _callRoots.Add(new CallTreeNode(callGraph, function, null, null, []));
        }

        CallGraphNoteText.Text = filter.Length == 0
            ? _callGraphBaseNote
            : $"搜索整个调用图：{_callRoots.Count} 个匹配";
        CallTreeEmptyText.Text = filter.Length == 0
            ? "没有可展开的函数根节点"
            : "没有匹配的函数";
        CallTreeEmptyText.Visibility = _callRoots.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateCallSelection(null);
        if (filter.Length > 0 && _callRoots.Count > 0)
        {
            SelectCallResult(_callRoots[0]);
        }
    }

    private void SelectCallResult(CallTreeNode node)
    {
        SelectCallNode(node, node);
    }

    private void SelectCallNode(CallTreeNode node, CallTreeNode? root = null)
    {
        UpdateCallSelection(node);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            int rootIndex = root is null ? -1 : _callRoots.IndexOf(root);
            if (rootIndex >= 0 &&
                FindVisualChild<VirtualizingStackPanel>(CallTreeView) is { } itemsPanel)
            {
                itemsPanel.BringIndexIntoViewPublic(rootIndex);
            }

            CallTreeView.UpdateLayout();
            if (FindCallTreeItem(CallTreeView, node) is { } item)
            {
                item.IsSelected = true;
                item.BringIntoView();
                item.Focus();
            }
        });
    }

    private static TreeViewItem? FindCallTreeItem(ItemsControl parent, object item)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem exact)
        {
            return exact;
        }

        foreach (object child in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(child) is not TreeViewItem childItem)
            {
                continue;
            }

            if (FindCallTreeItem(childItem, item) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private void CallTreeFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_analysis is null)
        {
            return;
        }

        RebuildCallRoots(CallTreeFilterBox.Text.Trim());
    }

    private void CallTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        UpdateCallSelection(e.NewValue as CallTreeNode);
    }

    private void CallTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (ItemsControl.ContainerFromElement(CallTreeView, source) is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void LocateCallEdgeButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CallEdgeView edge)
        {
            return;
        }

        NavigateToCallFunction(edge.Target);
    }

    private void NavigateToCallFunction(CallGraphFunction target)
    {
        if (_analysis is null)
        {
            return;
        }

        var graph = _analysis.CallGraph;
        if (TrySelectCallFunction(graph, target))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(CallTreeFilterBox.Text))
        {
            CallTreeFilterBox.Text = string.Empty;
            if (TrySelectCallFunction(graph, target))
            {
                return;
            }
        }

        var naturalPath = FindCallPath(graph, target, null);
        if (naturalPath is not null && TryExpandCallPath(graph, target, naturalPath))
        {
            return;
        }

        SelectCallNode(EnsureCallRoot(graph, target));
    }

    private bool TrySelectCallFunction(CallGraph graph, CallGraphFunction target)
    {
        var roots = _callRoots
            .Select(node => node.Function)
            .OfType<CallGraphFunction>()
            .Select(function => function.Address)
            .ToHashSet();
        var path = FindCallPath(graph, target, roots);
        return path is not null && TryExpandCallPath(graph, target, path);
    }

    private bool TryExpandCallPath(
        CallGraph graph,
        CallGraphFunction target,
        List<CallGraphEdge> path)
    {
        CallTreeNode node;
        CallTreeNode root;
        if (path.Count == 0)
        {
            root = EnsureCallRoot(graph, target);
            node = root;
        }
        else
        {
            root = EnsureCallRoot(graph, path[0].Caller);
            node = root;
            foreach (var edge in path)
            {
                node.IsExpanded = true;
                node.LoadChildren();
                var next = node.Children.FirstOrDefault(child =>
                    child.Function?.Address == edge.Callee.Address);
                if (next is null)
                {
                    return false;
                }

                node = next;
            }
        }

        if (node.Function?.Address != target.Address)
        {
            return false;
        }

        SelectCallNode(node, root);
        return true;
    }

    private CallTreeNode EnsureCallRoot(CallGraph graph, CallGraphFunction function)
    {
        var existing = _callRoots.FirstOrDefault(node =>
            node.Function?.Address == function.Address);
        if (existing is not null)
        {
            return existing;
        }

        var root = new CallTreeNode(graph, function, null, null, []);
        _callRoots.Insert(0, root);
        return root;
    }

    private static List<CallGraphEdge>? FindCallPath(
        CallGraph graph,
        CallGraphFunction target,
        HashSet<ulong>? roots)
    {
        if (roots is not null && roots.Contains(target.Address))
        {
            return [];
        }

        if (roots is null && graph.GetIncoming(target.Address).Count == 0)
        {
            return [];
        }

        var queue = new Queue<ulong>();
        var visited = new HashSet<ulong> { target.Address };
        var parentEdges = new Dictionary<ulong, CallGraphEdge>();
        queue.Enqueue(target.Address);

        while (queue.Count > 0)
        {
            ulong current = queue.Dequeue();
            foreach (var edge in graph.GetIncoming(current))
            {
                var caller = edge.Caller;
                if (!visited.Add(caller.Address))
                {
                    continue;
                }

                parentEdges[caller.Address] = edge;
                bool isRoot = roots is not null
                    ? roots.Contains(caller.Address)
                    : graph.GetIncoming(caller.Address).Count == 0;
                if (isRoot)
                {
                    return BuildCallPath(caller.Address, target.Address, parentEdges);
                }

                queue.Enqueue(caller.Address);
            }
        }

        return null;
    }

    private static List<CallGraphEdge> BuildCallPath(
        ulong rootAddress,
        ulong targetAddress,
        Dictionary<ulong, CallGraphEdge> parentEdges)
    {
        var path = new List<CallGraphEdge>();
        ulong current = rootAddress;
        while (current != targetAddress &&
               parentEdges.TryGetValue(current, out var edge))
        {
            path.Add(edge);
            current = edge.Callee.Address;
        }

        return path;
    }

    private void CopyCallNodeText_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedCallNode?.Function is null)
        {
            return;
        }

        var node = _selectedCallNode;
        string? tag = (sender as MenuItem)?.Tag as string;
        string text = tag switch
        {
            "name" => node.DisplayName,
            "address" => node.AddressText,
            "edge" => node.EdgeText,
            "row" => $"{node.BadgeText}\t{node.DisplayName}\t{node.AddressText}\t{node.EdgeText}".TrimEnd(),
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            MessageBox.Show(
                this,
                "剪贴板当前被其他程序占用，请稍后重试。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void CollapseCallTreeButton_Click(object sender, RoutedEventArgs e)
    {
        CollapseNodes(_callRoots);
        CallTreeView.Focus();
    }

    private static void CollapseNodes(IEnumerable<CallTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            node.IsExpanded = false;
            CollapseNodes(node.Children);
        }
    }

    private void UpdateCallSelection(CallTreeNode? node)
    {
        _selectedCallNode = node;
        var graph = _analysis?.CallGraph;
        if (node?.Function is not { } function || graph is null)
        {
            CallSelectionTitle.Text = "—";
            CallSelectionMeta.Text = "在左侧选择函数查看调用关系";
            CallSelectionHint.Text = string.Empty;
            CallIncomingItems.ItemsSource = null;
            CallOutgoingItems.ItemsSource = null;
            CallIncomingEmpty.Visibility = Visibility.Visible;
            CallOutgoingEmpty.Visibility = Visibility.Visible;
            DecompileSelectionButton.IsEnabled = false;
            return;
        }

        CallSelectionTitle.Text = function.DisplayName;
        CallSelectionMeta.Text =
            $"{function.AddressText} · {function.KindText} · {function.SizeText} bytes\n{function.Name}";
        CallSelectionHint.Text = function.IsImport
            ? (_analysis?.BinaryFormat == "PE"
                ? "这是 IAT 导入符号，没有本地函数体。"
                : "这是 PLT 导入符号，没有本地函数体。")
            : node.IsCycle
                ? "该节点是祖先函数的递归引用，不再继续展开。"
                : graph.HasCallees(function.Address)
                    ? "展开左侧节点查看下一层；也可以只反编译当前函数。"
                    : "没有解析到直接调用目标。";

        var incoming = graph.GetIncoming(function.Address)
            .Select(edge => new CallEdgeView
            {
                Title = $"← {edge.Caller.DisplayName}",
                Detail = $"{edge.KindText} @ {edge.CallSiteText}" +
                         (edge.Count > 1 ? $" ×{edge.Count}" : string.Empty),
                Target = edge.Caller
            })
            .ToList();
        var outgoing = graph.GetOutgoing(function.Address)
            .Select(edge => new CallEdgeView
            {
                Title = $"→ {edge.Callee.DisplayName}",
                Detail = $"{edge.KindText} @ {edge.CallSiteText} · {edge.Callee.KindText}" +
                         (edge.Count > 1 ? $" ×{edge.Count}" : string.Empty),
                Target = edge.Callee
            })
            .ToList();

        CallIncomingItems.ItemsSource = incoming;
        CallOutgoingItems.ItemsSource = outgoing;
        CallIncomingEmpty.Visibility = incoming.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CallOutgoingEmpty.Visibility = outgoing.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DecompileSelectionButton.IsEnabled = !_isBusy && node.CanDecompile;
    }

    private async void DecompileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            _decompileCancellation?.Cancel();
            _analysisCancellation?.Cancel();
            return;
        }

        if (_analysis is null)
        {
            await ChooseFileAsync();
            return;
        }

        if (!_analysis.IsManaged && !_backend.IsReady && !ConfigureBackend())
        {
            return;
        }

        string jobDirectory;
        string outputPath;
        try
        {
            jobDirectory = AppPaths.CreateJobDirectory(_analysis.FilePath);
            string baseName = AppPaths.SanitizeFileName(Path.GetFileNameWithoutExtension(_analysis.FileName));
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "decompiled";
            }

            outputPath = Path.Combine(jobDirectory, baseName + (_analysis.IsManaged ? ".cs" : ".c"));
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"无法创建输出目录：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        if (_analysis.IsManaged)
        {
            await RunDecompileAsync(
                jobDirectory,
                outputPath,
                null,
                false,
                "正在反编译 .NET 程序集",
                "解析程序集元数据并还原 C# 类型与方法…",
                "========== 开始反编译 .NET 程序集 ==========");
        }
        else
        {
            await RunDecompileAsync(jobDirectory, outputPath, null, false);
        }
    }

    private async void DecompileSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _analysis is null)
        {
            return;
        }

        if (_analysis.IsManaged)
        {
            MessageBox.Show(
                this,
                "这是 .NET/CLI 托管程序集。\n\n请直接点击左侧“开始反编译”，使用内置 .NET 反编译引擎还原完整 C# 代码。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_selectedCallNode?.Function is not { IsImport: false } function ||
            function.Size == 0)
        {
            return;
        }

        if (!_backend.IsReady && !ConfigureBackend())
        {
            return;
        }

        string jobDirectory;
        string outputPath;
        try
        {
            jobDirectory = AppPaths.CreateJobDirectory(_analysis.FilePath);
            string baseName = AppPaths.SanitizeFileName(Path.GetFileNameWithoutExtension(_analysis.FileName));
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "decompiled";
            }

            string functionName = AppPaths.SanitizeFileName(
                function.DisplayName.Replace("::", "_", StringComparison.Ordinal));
            if (string.IsNullOrWhiteSpace(functionName))
            {
                functionName = "function";
            }

            outputPath = Path.Combine(
                jobDirectory,
                $"{baseName}_{functionName}_{function.Address:X}.c");
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"无法创建输出目录：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        ulong rangeEnd = function.Address + function.Size;
        if (function.Size <= 16)
        {
            var tailTarget = _analysis.CallGraph
                .GetOutgoing(function.Address)
                .FirstOrDefault(edge => edge.Kind == "tail" && !edge.Callee.IsImport);
            if (tailTarget is not null)
            {
                rangeEnd = Math.Max(rangeEnd, tailTarget.Callee.Address + tailTarget.Callee.Size);
            }
        }

        string range = $"0x{function.Address:X}-0x{rangeEnd:X}";
        await RunDecompileAsync(
            jobDirectory,
            outputPath,
            range,
            true,
            $"正在反编译 {function.DisplayName}",
            $"只处理 {range}，跳过全量函数分析…",
            $"========== 反编译选中函数：{function.DisplayName} ==========");
    }

    private async Task RunDecompileAsync(
        string jobDirectory,
        string outputPath,
        string? selectRange,
        bool decodeOnly,
        string busyTitle = "正在反编译",
        string busyDetail = "恢复函数、类型与控制流，耗时取决于文件大小和优化程度…",
        string logTitle = "========== 开始反编译 ==========")
    {
        if (_analysis is null)
        {
            return;
        }

        bool managed = _analysis.IsManaged;
        string outputKind = managed ? "C# 代码" : "C 伪代码";
        var cancellation = new CancellationTokenSource();
        _decompileCancellation = cancellation;
        _outputDirectory = jobDirectory;
        HeaderOpenOutputButton.IsEnabled = true;
        OpenOutputFromCodeButton.IsEnabled = true;
        ResetCodeView(
            string.Empty,
            managed
                ? "正在使用内置 .NET 反编译引擎还原 C# 代码…"
                : decodeOnly ? "RetDec 正在反编译选中函数…" : "RetDec 正在生成 C 伪代码…");
        CodePathText.Text = outputPath;
        CodePathText.ToolTip = outputPath;
        SetBusy(true, busyTitle, busyDetail);
        AppendLog(logTitle);

        var progress = new Progress<string>(line =>
        {
            AppendLog(line);
            string trimmed = line.Trim();
            if (trimmed.Length > 0 && trimmed.Length < 160 && !trimmed.Contains("error", StringComparison.OrdinalIgnoreCase))
            {
                StatusDetail.Text = trimmed;
            }
        });

        try
        {
            DecompileResult result = managed
                ? await _dotNetDecompiler.DecompileAsync(
                    _analysis.FilePath,
                    outputPath,
                    progress,
                    cancellation.Token)
                : await _runner.DecompileAsync(
                    _analysis.FilePath,
                    outputPath,
                    _backend,
                    progress,
                    cancellation.Token,
                    selectRange,
                    decodeOnly);

            if (result.Success && result.OutputPath is not null)
            {
                _outputDirectory = Path.GetDirectoryName(result.OutputPath) ?? jobDirectory;
                HeaderOpenOutputButton.IsEnabled = true;
                OpenOutputFromCodeButton.IsEnabled = true;
                await LoadGeneratedCodeAsync(result.OutputPath);
                SetBusy(
                    false,
                    "反编译完成",
                    $"已生成 {outputKind} · {result.Duration.TotalSeconds:0.0} 秒 · {Path.GetFileName(result.OutputPath)}");
                StatusFooterText.Text = $"反编译完成 · {Path.GetFileName(result.OutputPath)}";
                AppendLog($"反编译成功：{result.OutputPath}");
                MainTabs.SelectedItem = CodeTab;
            }
            else
            {
                bool simdFailure = !managed &&
                    (result.Log.Contains("extractVectorValue", StringComparison.OrdinalIgnoreCase) ||
                     result.Log.Contains("Unknown VESS type", StringComparison.OrdinalIgnoreCase));
                SetBusy(
                    false,
                    "反编译失败",
                    managed
                        ? "C# 反编译失败，请查看运行日志。"
                        : $"RetDec 退出码 {result.ExitCode}，请查看运行日志。");
                AppendLog(managed
                    ? $"C# 反编译失败，ExitCode={result.ExitCode}"
                    : $"反编译失败，ExitCode={result.ExitCode}");
                if (!string.IsNullOrWhiteSpace(result.Log))
                {
                    AppendLog(result.Log.TrimEnd());
                }

                MainTabs.SelectedItem = simdFailure ? CallTreeTab : LogTab;
                MessageBox.Show(
                    this,
                    managed
                        ? "未能从该 .NET 程序集生成 C# 代码。请切换到“日志”页查看详细输出。\n\n" +
                          "若目标程序集依赖其他 DLL，请确保依赖文件与目标位于同一目录。"
                        : simdFailure
                        ? "RetDec 在当前架构遇到了不支持的 SIMD 指令。\n\n" +
                          "请切换到“调用树”页，选中需要看的函数后点击“反编译选中函数”，" +
                          "只处理该函数区间通常可以绕过这个限制。"
                        : "RetDec 未生成 C 伪代码。请切换到“日志”页查看详细输出，或尝试其他文件。",
                    "SO Decompiler",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing)
            {
                SetBusy(false, "反编译已取消", managed ? "未生成 C# 代码。" : "输出目录中可能保留了部分中间文件。");
                AppendLog("用户取消了反编译。");
            }
        }
        catch (Exception exception)
        {
            SetBusy(false, "反编译失败", exception.Message);
            AppendLog($"反编译异常：{exception}");
            if (!_isClosing)
            {
                MainTabs.SelectedItem = LogTab;
                MessageBox.Show(
                    this,
                    $"反编译过程中发生错误：\n\n{exception.Message}",
                    "SO Decompiler",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_decompileCancellation, cancellation))
            {
                _decompileCancellation = null;
                cancellation.Dispose();
            }

            UpdateActionStates();
        }
    }

    private async Task LoadGeneratedCodeAsync(string path)
    {
        bool isCSharp = string.Equals(Path.GetExtension(path), ".cs", StringComparison.OrdinalIgnoreCase);
        _codeIsCSharp = isCSharp;
        CodeTab.Header = isCSharp ? "C# 代码" : "C 伪代码";
        var info = new FileInfo(path);
        if (info.Length > 64L * 1024 * 1024)
        {
            ResetCodeView("生成结果超过 64 MB，请打开输出目录查看。", "结果过大，未载入编辑器");
            _codeOutputPath = path;
            CodePathText.Text = path;
            CodePathText.ToolTip = path;
            OpenOutputFromCodeButton.IsEnabled = true;
            return;
        }

        string code = await File.ReadAllTextAsync(path);
        List<CodeTreeNode>? outline = null;
        if (code.Length <= MaxCodeOutlineLength)
        {
            try
            {
                outline = await Task.Run(() => CodeOutlineParser.Parse(code, isCSharp));
            }
            catch
            {
                outline = [];
            }
        }

        _codeOutputPath = path;
        CodeEditor.SyntaxHighlighting = code.Length <= 8_000_000
            ? (isCSharp ? _cSharpHighlighting ?? _codeHighlighting : _codeHighlighting)
            : null;
        CodeEditor.Text = code;
        CodeEditor.Visibility = Visibility.Visible;
        CodeEmptyState.Visibility = Visibility.Collapsed;
        CodePathText.Text = path;
        CodePathText.ToolTip = path;
        CopyCodeButton.IsEnabled = true;
        SaveCodeButton.IsEnabled = true;
        OpenOutputFromCodeButton.IsEnabled = true;
        if (outline is not null)
        {
            ApplyCodeOutline(outline);
        }
        else
        {
            ClearCodeOutline();
            HideCodeStructurePanel();
        }

        StatusFooterText.Text = $"{(isCSharp ? "C# 代码" : "C 伪代码")}已载入 · {FileSizeFormatter.Format(info.Length)}";
    }

    private void ResetOutputState()
    {
        _outputDirectory = null;
        _codeOutputPath = null;
        _codeIsCSharp = false;
        CodeTab.Header = "反编译代码";
        HeaderOpenOutputButton.IsEnabled = false;
        OpenOutputFromCodeButton.IsEnabled = false;
        CopyCodeButton.IsEnabled = false;
        SaveCodeButton.IsEnabled = false;
        ResetCodeView("尚未生成反编译结果", "载入 .so / .dll / .exe 文件后点击左侧“开始反编译”");
    }

    private void ResetCodeView(string emptyTitle, string emptyDescription)
    {
        ClearCodeOutline();
        HideCodeStructurePanel();
        CodeEditor.Text = string.Empty;
        CodeEditor.SyntaxHighlighting = _codeHighlighting;
        CodeEditor.Visibility = Visibility.Collapsed;
        CopyCodeButton.IsEnabled = false;
        SaveCodeButton.IsEnabled = false;
        CodeEmptyState.Visibility = Visibility.Visible;
        if (CodeEmptyState.Children.Count >= 3)
        {
            if (CodeEmptyState.Children[1] is TextBlock title)
            {
                title.Text = emptyTitle;
            }

            if (CodeEmptyState.Children[2] is TextBlock description)
            {
                description.Text = emptyDescription;
            }
        }

        CodePathText.Text = "尚未生成";
        CodePathText.ToolTip = null;
    }

    private void ApplyCodeOutline(List<CodeTreeNode> roots)
    {
        _codeOutlineRoots = roots;
        _codeOutlineTotalCount = CountCodeOutlineNodes(roots);
        _suppressCodeOutlineFilter = true;
        CodeOutlineFilterBox.Text = string.Empty;
        _suppressCodeOutlineFilter = false;
        ShowCodeStructurePanel();
        RebuildCodeOutline(string.Empty);
    }

    private void ClearCodeOutline()
    {
        _suppressCodeOutlineFilter = true;
        CodeOutlineFilterBox.Text = string.Empty;
        _suppressCodeOutlineFilter = false;
        _codeOutlineRoots = [];
        _codeOutlineTotalCount = 0;
        CodeTreeView.ItemsSource = null;
        CodeOutlineCountText.Text = "0 项";
        CodeOutlineExpandAllButton.IsEnabled = false;
        CodeOutlineCollapseAllButton.IsEnabled = false;
        CodeTreeEmptyText.Text = "生成代码后显示结构";
        CodeTreeEmptyText.Visibility = Visibility.Visible;
    }

    private void ShowCodeStructurePanel()
    {
        _codeStructureVisible = true;
        CodeStructureColumn.MinWidth = 220;
        CodeStructureColumn.MaxWidth = 460;
        CodeStructureColumn.Width = new GridLength(DefaultCodeStructureWidth);
        CodeStructureSplitterColumn.MinWidth = 10;
        CodeStructureSplitterColumn.Width = new GridLength(10);
        CodeStructurePanel.Visibility = Visibility.Visible;
        CodeStructureSplitter.Visibility = Visibility.Visible;
    }

    private void HideCodeStructurePanel()
    {
        _codeStructureVisible = false;
        CodeStructureColumn.MinWidth = 0;
        CodeStructureColumn.MaxWidth = double.PositiveInfinity;
        CodeStructureColumn.Width = new GridLength(0);
        CodeStructureSplitterColumn.MinWidth = 0;
        CodeStructureSplitterColumn.Width = new GridLength(0);
        CodeStructurePanel.Visibility = Visibility.Collapsed;
        CodeStructureSplitter.Visibility = Visibility.Collapsed;
    }

    private void RebuildCodeOutline(string filter)
    {
        filter = filter.Trim();
        bool filtering = filter.Length > 0;
        List<CodeTreeNode> displayRoots;
        int visibleCount;
        if (filtering)
        {
            displayRoots = FilterCodeOutline(_codeOutlineRoots, filter, out visibleCount);
        }
        else
        {
            ApplyDefaultCodeOutlineExpansion(_codeOutlineRoots);
            displayRoots = _codeOutlineRoots;
            visibleCount = _codeOutlineTotalCount;
        }

        CodeTreeView.ItemsSource = null;
        CodeTreeView.ItemsSource = displayRoots;
        CodeOutlineCountText.Text = filtering
            ? $"{visibleCount} 项匹配"
            : $"{_codeOutlineTotalCount} 项";
        bool hasStructure = _codeOutlineTotalCount > 0;
        CodeOutlineExpandAllButton.IsEnabled = hasStructure;
        CodeOutlineCollapseAllButton.IsEnabled = hasStructure;
        CodeTreeEmptyText.Text = hasStructure
            ? "没有匹配的代码结构"
            : "未识别到可导航的代码结构";
        CodeTreeEmptyText.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplyDefaultCodeOutlineExpansion(List<CodeTreeNode> roots)
    {
        if (roots.Count == 0)
        {
            return;
        }

        bool expandSingleRoot = roots.Count == 1;
        foreach (CodeTreeNode root in roots)
        {
            root.IsExpanded = root.Children.Count > 0 &&
                (root.Kind == CodeNodeKind.Namespace || expandSingleRoot);
        }
    }

    private static List<CodeTreeNode> FilterCodeOutline(
        List<CodeTreeNode> source,
        string filter,
        out int visibleCount)
    {
        visibleCount = 0;
        var result = new List<CodeTreeNode>();
        foreach (CodeTreeNode node in source)
        {
            CodeTreeNode? filtered = FilterCodeOutlineNode(node, filter, ref visibleCount);
            if (filtered is not null)
            {
                result.Add(filtered);
            }
        }

        return result;
    }

    private static CodeTreeNode? FilterCodeOutlineNode(
        CodeTreeNode node,
        string filter,
        ref int visibleCount)
    {
        if (node.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase))
        {
            CodeTreeNode clone = node.CloneShallow(isExpanded: node.Children.Count > 0);
            int subtreeCount = 0;
            foreach (CodeTreeNode child in node.Children)
            {
                clone.Children.Add(CloneCodeOutlineSubtree(child, ref subtreeCount));
            }

            visibleCount += 1 + subtreeCount;
            return clone;
        }

        var matchedChildren = new List<CodeTreeNode>();
        int childCount = 0;
        foreach (CodeTreeNode child in node.Children)
        {
            CodeTreeNode? filteredChild = FilterCodeOutlineNode(child, filter, ref childCount);
            if (filteredChild is not null)
            {
                matchedChildren.Add(filteredChild);
            }
        }

        if (matchedChildren.Count == 0)
        {
            return null;
        }

        CodeTreeNode parentClone = node.CloneShallow(isExpanded: true);
        foreach (CodeTreeNode child in matchedChildren)
        {
            parentClone.Children.Add(child);
        }

        visibleCount += 1 + childCount;
        return parentClone;
    }

    private static CodeTreeNode CloneCodeOutlineSubtree(CodeTreeNode node, ref int count)
    {
        CodeTreeNode clone = node.CloneShallow(isExpanded: false);
        count++;
        foreach (CodeTreeNode child in node.Children)
        {
            clone.Children.Add(CloneCodeOutlineSubtree(child, ref count));
        }

        return clone;
    }

    private static int CountCodeOutlineNodes(IEnumerable<CodeTreeNode> nodes)
    {
        int count = 0;
        foreach (CodeTreeNode node in nodes)
        {
            count += 1 + CountCodeOutlineNodes(node.Children);
        }

        return count;
    }

    private void CodeOutlineFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressCodeOutlineFilter || CodeTreeView is null)
        {
            return;
        }

        RebuildCodeOutline(CodeOutlineFilterBox.Text);
    }

    private void CodeTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        LocateCodeNode(e.NewValue as CodeTreeNode);
    }

    private void CodeTreeView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ToggleButton>(source) is not null)
        {
            return;
        }

        if (ItemsControl.ContainerFromElement(CodeTreeView, source) is TreeViewItem item &&
            ReferenceEquals(item.DataContext, CodeTreeView.SelectedItem) &&
            item.DataContext is CodeTreeNode node)
        {
            LocateCodeNode(node);
        }
    }

    private void LocateCodeNode(CodeTreeNode? node)
    {
        if (node is null || !_codeStructureVisible)
        {
            return;
        }

        var document = CodeEditor.Document;
        if (document is null || document.LineCount == 0)
        {
            return;
        }

        int lineNumber = Math.Clamp(node.StartLine, 1, document.LineCount);
        var line = document.GetLineByNumber(lineNumber);
        string lineText = document.GetText(line.Offset, line.Length);
        int indent = 0;
        while (indent < lineText.Length && char.IsWhiteSpace(lineText[indent]))
        {
            indent++;
        }

        if (line.Length > indent)
        {
            CodeEditor.Select(line.Offset + indent, line.Length - indent);
        }
        else
        {
            CodeEditor.Select(line.Offset, 0);
        }

        CodeEditor.ScrollTo(lineNumber, Math.Clamp(node.StartColumn, 1, Math.Max(1, line.Length)));
        StatusFooterText.Text = $"已定位到第 {lineNumber} 行 · {node.KindText} {node.DisplayName}";
    }

    private void CodeOutlineExpandAllButton_Click(object sender, RoutedEventArgs e)
    {
        SetCodeOutlineExpanded(GetDisplayedCodeOutlineRoots(), expanded: true);
    }

    private void CodeOutlineCollapseAllButton_Click(object sender, RoutedEventArgs e)
    {
        SetCodeOutlineExpanded(GetDisplayedCodeOutlineRoots(), expanded: false);
    }

    private IEnumerable<CodeTreeNode> GetDisplayedCodeOutlineRoots()
    {
        return CodeTreeView.ItemsSource as IEnumerable<CodeTreeNode> ?? [];
    }

    private static void SetCodeOutlineExpanded(IEnumerable<CodeTreeNode> nodes, bool expanded)
    {
        foreach (CodeTreeNode node in nodes)
        {
            if (node.Children.Count == 0)
            {
                continue;
            }

            node.IsExpanded = expanded;
            SetCodeOutlineExpanded(node.Children, expanded);
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = current is ContentElement content
                ? ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent
                : VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void SetBusy(bool busy, string status, string detail)
    {
        _isBusy = busy;
        JobStatusPanel.Visibility = Visibility.Visible;
        JobProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        JobProgress.IsIndeterminate = busy;
        StatusText.Text = status;
        StatusDetail.Text = detail;
        StatusFooterText.Text = status;

        if (busy)
        {
            if (!_elapsedTimer.IsEnabled)
            {
                _operationStarted = DateTime.Now;
                _elapsedTimer.Start();
            }

            UpdateElapsedText();
        }
        else
        {
            _elapsedTimer.Stop();
            UpdateElapsedText();
        }

        UpdateActionStates();
    }

    private void UpdateElapsedText()
    {
        if (_operationStarted == default)
        {
            ElapsedText.Text = string.Empty;
            return;
        }

        TimeSpan elapsed = DateTime.Now - _operationStarted;
        ElapsedText.Text = elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss")
            : elapsed.ToString(@"m\:ss");
    }

    private void UpdateActionStates()
    {
        BrowseButton.IsEnabled = !_isBusy;
        DecompileButton.IsEnabled = _isBusy ? _decompileCancellation is not null || _analysisCancellation is not null : _analysis is not null;
        DecompileButtonText.Text = _isBusy
            ? _decompileCancellation is not null
                ? "取消反编译"
                : "取消分析"
            : _ifixAnalysis is not null
                ? "补丁无需反编译"
                : "开始反编译";
        AutomationProperties.SetName(DecompileButton, DecompileButtonText.Text);
        DropZone.Opacity = _isBusy ? 0.55 : 1;
        DecompileSelectionButton.IsEnabled = !_isBusy && _selectedCallNode?.CanDecompile == true;
        DecompileButton.ToolTip = _isBusy
            ? "取消当前任务"
            : _ifixAnalysis is not null
                ? "IFix 补丁已直接解析为 IL 与伪 C#，不需要 RetDec。"
                : _analysis?.IsManaged == true
                    ? "使用内置 .NET 反编译引擎生成 C# 代码"
                    : !_backend.IsReady && _analysis is not null
                        ? "尚未配置 RetDec 后端，点击后可选择"
                        : null;
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var next = ThemeManager.Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        ThemeManager.Apply(next);
        _settings.Theme = ThemeManager.ToSettingValue(next);
        try
        {
            _settingsService.Save(_settings);
        }
        catch (Exception exception)
        {
            AppendLog($"主题设置保存失败：{exception.Message}");
        }

        WindowThemeService.ApplyTitleBar(this);
        RefreshBackendUi();
        UpdateThemeUi();
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var helpWindow = new HelpWindow
        {
            Owner = this
        };
        helpWindow.ShowDialog();
    }

    private void UpdateThemeUi()
    {
        bool isLight = ThemeManager.Current == AppTheme.Light;
        ThemeIconText.Text = isLight ? "☾" : "☀";
        ThemeButtonText.Text = isLight ? "暗色" : "亮色";
        ThemeToggleButton.ToolTip = isLight ? "切换到暗色主题" : "切换到亮色主题";
    }

    private void RefreshBackendUi()
    {
        _backend = BackendLocator.Locate(_settings);
        if (_backend.IsReady)
        {
            BackendDot.Fill = (Brush)FindResource("GreenBrush");
            BackendText.Text = "反编译内核就绪";
            BackendDetail.Text = $"{_backend.Version} · 本地离线运行";
            BackendDetail.ToolTip = _backend.ExecutablePath;
            BackendConfigButton.Content = "更换";
        }
        else
        {
            BackendDot.Fill = (Brush)FindResource("AmberBrush");
            BackendText.Text = "未找到反编译内核";
            BackendDetail.Text = "点击“配置”选择 retdec-decompiler.exe";
            BackendDetail.ToolTip = null;
            BackendConfigButton.Content = "配置";
        }

        UpdateActionStates();
    }

    private void BackendConfigButton_Click(object sender, RoutedEventArgs e)
    {
        ConfigureBackend();
    }

    private bool ConfigureBackend()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 retdec-decompiler.exe",
            Filter = "RetDec 反编译内核 (retdec-decompiler.exe)|retdec-decompiler.exe|可执行文件 (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };

        if (_backend.IsReady && !string.IsNullOrWhiteSpace(_backend.Directory))
        {
            dialog.InitialDirectory = _backend.Directory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return _backend.IsReady;
        }

        BackendInfo selected = BackendLocator.SetCustomPath(dialog.FileName);
        if (!selected.IsReady)
        {
            MessageBox.Show(
                this,
                "请选择文件名严格为 retdec-decompiler.exe 的后端程序。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        _settings.RetDecPath = selected.ExecutablePath;
        try
        {
            _settingsService.Save(_settings);
        }
        catch (Exception exception)
        {
            AppendLog($"保存后端设置失败：{exception.Message}");
        }

        RefreshBackendUi();
        AppendLog($"已配置 RetDec 后端：{selected.ExecutablePath}");
        return true;
    }

    private void OpenOutputButton_Click(object sender, RoutedEventArgs e)
    {
        string? directory = _outputDirectory;
        if (string.IsNullOrWhiteSpace(directory) && !string.IsNullOrWhiteSpace(_codeOutputPath))
        {
            directory = Path.GetDirectoryName(_codeOutputPath);
        }

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MessageBox.Show(
                this,
                "还没有可打开的输出目录。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"无法打开输出目录：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CopyCodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(CodeEditor.Text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(CodeEditor.Text);
            StatusFooterText.Text = $"{(_codeIsCSharp ? "C# 代码" : "C 伪代码")}已复制到剪贴板";
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"复制失败：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void SaveCodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(CodeEditor.Text))
        {
            return;
        }

        string baseName = _analysis is not null
            ? Path.GetFileNameWithoutExtension(_analysis.FileName)
            : Path.GetFileNameWithoutExtension(_codeOutputPath) ?? "decompiled";
        string kind = _codeIsCSharp ? "C# 代码" : "C 伪代码";
        string extension = _codeIsCSharp ? ".cs" : ".c";
        var dialog = new SaveFileDialog
        {
            Title = $"保存 {kind}",
            Filter = _codeIsCSharp
                ? "C# 源文件 (*.cs)|*.cs|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
                : "C 源文件 (*.c)|*.c|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            DefaultExt = extension,
            FileName = baseName + extension,
            AddExtension = true
        };

        if (!string.IsNullOrWhiteSpace(_outputDirectory))
        {
            dialog.InitialDirectory = _outputDirectory;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(dialog.FileName, CodeEditor.Text, new UTF8Encoding(false));
            StatusFooterText.Text = $"已保存：{dialog.FileName}";
            AppendLog($"{kind}已另存为：{dialog.FileName}");
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"保存失败：\n\n{exception.Message}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ClearLogButton_Click(object sender, RoutedEventArgs e)
    {
        LogBox.Clear();
        StatusFooterText.Text = "日志已清空";
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(message));
            return;
        }

        if (LogBox.Text.Length > 1_500_000)
        {
            LogBox.Clear();
            LogBox.AppendText("[日志过长，已清理旧内容]" + Environment.NewLine);
        }

        foreach (string line in message.Replace("\r\n", "\n").Split('\n'))
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        }

        LogBox.ScrollToEnd();
    }

    private async void DropZone_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        await ChooseFileAsync();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!_isBusy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            HighlightDropZone(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            HighlightDropZone(false);
        }

        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        HighlightDropZone(false);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        HighlightDropZone(false);
        if (_isBusy || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        string path = files[0];
        if (Directory.Exists(path))
        {
            MessageBox.Show(
                this,
                "请拖入 .so / .dll / .exe 文件或 IFix 补丁，而不是文件夹。",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await LoadFileAsync(path);
    }

    private void HighlightDropZone(bool active)
    {
        DropZone.SetResourceReference(
            Border.BorderBrushProperty,
            active ? "AccentBrush" : "BorderStrongBrush");
        DropZone.SetResourceReference(
            Border.BackgroundProperty,
            active ? "DropZoneActiveBrush" : "DropZoneBrush");
    }

}
