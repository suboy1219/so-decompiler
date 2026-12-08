using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SoDecompiler.Services;

namespace SoDecompiler;

public partial class HelpWindow : Window
{
    private CancellationTokenSource? _updateCancellation;
    private string? _releaseUrl;
    private bool _isClosed;

    public HelpWindow()
    {
        InitializeComponent();
        VersionText.Text = $"当前版本：v{ProjectConstants.CurrentVersionText}";
        RepositoryUrlText.Text = ProjectConstants.RepositoryUrl;
    }

    private void HelpWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowThemeService.ApplyTitleBar(this);
    }

    private void HelpWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _updateCancellation?.Cancel();
    }

    private void OpenProjectPage_Click(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(ProjectConstants.RepositoryUrl, "GitHub 项目主页", requireRelease: false);
    }

    private void OpenUsage_Click(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(ProjectConstants.UsageUrl, "使用说明", requireRelease: false);
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updateCancellation is not null)
        {
            return;
        }

        _releaseUrl = null;
        OpenReleaseButton.Visibility = Visibility.Collapsed;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "正在检测更新…";
        SetStatus("正在连接 GitHub 检测最新正式发布版…", "MutedBrush");

        var cancellation = new CancellationTokenSource();
        _updateCancellation = cancellation;
        try
        {
            UpdateCheckResult result = await UpdateService.CheckAsync(cancellation.Token);
            if (!_isClosed && !cancellation.IsCancellationRequested)
            {
                ApplyUpdateResult(result);
            }
        }
        catch (Exception exception)
        {
            if (!_isClosed)
            {
                SetStatus($"检测更新失败：{exception.Message}", "RedBrush");
            }
        }
        finally
        {
            if (ReferenceEquals(_updateCancellation, cancellation))
            {
                _updateCancellation = null;
            }

            cancellation.Dispose();
            if (!_isClosed)
            {
                CheckUpdateButton.IsEnabled = true;
                CheckUpdateButton.Content = "检测更新…";
            }
        }
    }

    private void ApplyUpdateResult(UpdateCheckResult result)
    {
        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable:
                _releaseUrl = result.ReleaseUrl;
                OpenReleaseButton.Content = result.LatestVersion is null
                    ? "打开发布页"
                    : $"打开发布页 v{ProjectConstants.FormatVersion(result.LatestVersion)}";
                OpenReleaseButton.Visibility = Visibility.Visible;
                SetStatus(result.Message, "AccentBrush");
                break;

            case UpdateCheckStatus.UpToDate:
                SetStatus(result.Message, "GreenBrush");
                break;

            case UpdateCheckStatus.NoRelease:
                SetStatus(result.Message, "AmberBrush");
                break;

            default:
                SetStatus(result.Message, "RedBrush");
                break;
        }
    }

    private void OpenReleaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_releaseUrl is null)
        {
            return;
        }

        OpenExternalUrl(_releaseUrl, "发布页", requireRelease: true);
    }

    private void OpenExternalUrl(string url, string label, bool requireRelease)
    {
        bool trusted = requireRelease
            ? ProjectConstants.IsTrustedReleaseUrl(url)
            : ProjectConstants.IsTrustedRepositoryUrl(url);
        if (!trusted)
        {
            MessageBox.Show(
                this,
                $"{label}地址未通过仓库校验，已阻止打开：\n\n{url}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            bool copied = false;
            try
            {
                Clipboard.SetText(url);
                copied = true;
            }
            catch
            {
            }

            string hint = copied
                ? "地址已复制到剪贴板，可手动粘贴到浏览器。"
                : "请手动复制下面的完整地址：";
            MessageBox.Show(
                this,
                $"无法打开{label}：{exception.Message}\n\n{hint}\n\n{url}",
                "SO Decompiler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void SetStatus(string message, string brushKey)
    {
        UpdateStatusText.Text = message;
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
