using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SoDecompiler.Services;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoRelease,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string Message,
    Version? CurrentVersion = null,
    Version? LatestVersion = null,
    string? ReleaseUrl = null);

public static class UpdateService
{
    private static readonly HttpClient Client = CreateClient();

    public static async Task<UpdateCheckResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ProjectConstants.LatestReleaseApi);
            using var response = await Client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            string body = response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync(timeout.Token)
                : string.Empty;

            var result = InterpretResponse(
                response.StatusCode,
                body,
                ProjectConstants.CurrentVersion);
            if (result.Status == UpdateCheckStatus.NoRelease &&
                response.StatusCode == HttpStatusCode.NotFound)
            {
                return await ConfirmRepositoryStateAsync(result, timeout.Token);
            }

            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed("检测更新超时（10 秒），请检查网络后重试。");
        }
        catch (OperationCanceledException)
        {
            return Failed("检测更新已取消。");
        }
        catch (HttpRequestException exception)
        {
            return Failed($"网络请求失败：{exception.Message}");
        }
        catch (Exception exception)
        {
            return Failed($"检测更新失败：{exception.Message}");
        }
    }

    private static async Task<UpdateCheckResult> ConfirmRepositoryStateAsync(
        UpdateCheckResult noReleaseResult,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await Client.GetAsync(
                ProjectConstants.RepositoryApi,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => noReleaseResult,
                HttpStatusCode.NotFound => Failed(
                    "未找到 GitHub 项目仓库（HTTP 404），请确认仓库已公开。",
                    noReleaseResult.CurrentVersion),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => Failed(
                    $"GitHub 仓库不可访问或请求受限（HTTP {(int)response.StatusCode}）。",
                    noReleaseResult.CurrentVersion),
                _ => Failed(
                    $"无法确认 GitHub 仓库状态（HTTP {(int)response.StatusCode}）。",
                    noReleaseResult.CurrentVersion)
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed("检测更新超时（10 秒），请检查网络后重试。", noReleaseResult.CurrentVersion);
        }
        catch (HttpRequestException exception)
        {
            return Failed($"网络请求失败：{exception.Message}", noReleaseResult.CurrentVersion);
        }
    }

    public static UpdateCheckResult InterpretResponse(
        HttpStatusCode statusCode,
        string? body,
        Version currentVersion)
    {
        if (statusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.NoRelease,
                "暂无正式发布版。",
                currentVersion);
        }

        if (statusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            return Failed(
                $"GitHub 请求受限（HTTP {(int)statusCode}），请稍后重试。",
                currentVersion);
        }

        if (!IsSuccess(statusCode))
        {
            return Failed(
                $"GitHub 返回 HTTP {(int)statusCode}，暂时无法检测更新。",
                currentVersion);
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return Failed("GitHub 返回了空响应，无法检测更新。", currentVersion);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failed("GitHub 返回的数据格式无效。", currentVersion);
            }

            bool draft = root.TryGetProperty("draft", out var draftElement) &&
                         draftElement.ValueKind == JsonValueKind.True;
            bool prerelease = root.TryGetProperty("prerelease", out var prereleaseElement) &&
                              prereleaseElement.ValueKind == JsonValueKind.True;
            if (draft || prerelease)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoRelease,
                    "暂无正式发布版。",
                    currentVersion);
            }

            string? tag = GetString(root, "tag_name");
            string? htmlUrl = GetString(root, "html_url");

            if (!ProjectConstants.TryParseReleaseTag(tag, out var latestVersion))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoRelease,
                    "暂无正式发布版（最新发布不是有效的版本号）。",
                    currentVersion);
            }

            var normalizedLatest = ProjectConstants.NormalizeVersion(latestVersion);
            var normalizedCurrent = ProjectConstants.NormalizeVersion(currentVersion);
            string releaseUrl = ProjectConstants.IsTrustedReleaseUrl(htmlUrl)
                ? htmlUrl!
                : ProjectConstants.LatestReleasePage;

            if (normalizedLatest.CompareTo(normalizedCurrent) > 0)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpdateAvailable,
                    $"发现新版本 v{ProjectConstants.FormatVersion(latestVersion)}" +
                    $"（当前 v{ProjectConstants.FormatVersion(currentVersion)}）。",
                    currentVersion,
                    latestVersion,
                    releaseUrl);
            }

            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                $"当前已是最新版本（v{ProjectConstants.FormatVersion(currentVersion)}）。",
                currentVersion,
                latestVersion,
                releaseUrl);
        }
        catch (JsonException)
        {
            return Failed("GitHub 返回的数据格式无效。", currentVersion);
        }
        catch (InvalidOperationException)
        {
            return Failed("GitHub 返回的数据格式无效。", currentVersion);
        }
    }

    private static bool IsSuccess(HttpStatusCode statusCode) =>
        (int)statusCode is >= 200 and < 300;

    private static UpdateCheckResult Failed(string message, Version? currentVersion = null) =>
        new(UpdateCheckStatus.Failed, message, currentVersion);

    private static string? GetString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element) &&
        element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"SoDecompiler/{ProjectConstants.CurrentVersionText}");
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
