using System.Reflection;

namespace SoDecompiler.Services;

public static class ProjectConstants
{
    public const string RepositorySlug = "suboy1219/so-decompiler";
    public const string RepositoryUrl = "https://github.com/" + RepositorySlug;
    public const string UsageUrl = RepositoryUrl + "#readme";
    public const string RepositoryApi = "https://api.github.com/repos/" + RepositorySlug;
    public const string LatestReleaseApi = "https://api.github.com/repos/" + RepositorySlug + "/releases/latest";
    public const string LatestReleasePage = RepositoryUrl + "/releases/latest";

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0, 0);

    public static string CurrentVersionText => FormatVersion(CurrentVersion);

    public static Version NormalizeVersion(Version version) =>
        new(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0),
            Math.Max(version.Revision, 0));

    public static string FormatVersion(Version version)
    {
        var normalized = NormalizeVersion(version);
        return normalized.Revision > 0
            ? normalized.ToString(4)
            : normalized.ToString(3);
    }

    public static bool TryParseReleaseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        string value = tag.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        if (value.Length == 0 ||
            value.IndexOfAny(['-', '+']) >= 0 ||
            value.Any(character => !char.IsDigit(character) && character != '.'))
        {
            return false;
        }

        if (Version.TryParse(value, out var parsed))
        {
            version = parsed;
            return true;
        }

        version = new Version(0, 0, 0, 0);
        return false;
    }

    public static bool IsTrustedRepositoryUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string path = uri.AbsolutePath.TrimEnd('/');
        return string.Equals(path, "/" + RepositorySlug, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("/" + RepositorySlug + "/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedReleaseUrl(string? url)
    {
        if (!IsTrustedRepositoryUrl(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.AbsolutePath.StartsWith(
            "/" + RepositorySlug + "/releases/",
            StringComparison.OrdinalIgnoreCase);
    }
}
