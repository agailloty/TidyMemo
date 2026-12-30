using System;
using System.Linq;
using System.Reflection;

namespace TidyMemo.Services;

public static class AppVersionInfo
{
    public static string Version { get; } = ResolveVersion();
    public static string Commit { get; } = ResolveCommit();
    public static string Author => "Axel-Cleris Gailloty";
    public static string WebsiteUrl => "https://gailloty.net";
    public static string GitHubUrl => "https://github.com/agailloty/TidyMemo";
    public static string CommitUrl => string.IsNullOrWhiteSpace(Commit) || Commit == "dev"
        ? GitHubUrl
        : $"{GitHubUrl}/commit/{Commit}";
    public static string ReleasesUrl => $"{GitHubUrl}/releases";

    private static string ResolveVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIdx = infoVersion.IndexOf('+');
            var clean = plusIdx > 0 ? infoVersion[..plusIdx] : infoVersion;
            if (!string.IsNullOrWhiteSpace(clean) && clean != "0.0.0")
                return clean;
        }

        var v = assembly.GetName().Version;
        if (v is not null && (v.Major > 0 || v.Minor > 0 || v.Build > 0))
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

        return "3.0.0";
    }

    private static string ResolveCommit()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "GitCommit", StringComparison.OrdinalIgnoreCase))
            ?.Value;
        return string.IsNullOrWhiteSpace(commit) ? "dev" : commit.Trim();
    }
}
