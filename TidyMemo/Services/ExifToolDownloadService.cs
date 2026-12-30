using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Models;

namespace TidyMemo.Services;

public sealed class ExifToolDownloadService
{
    private const string EmbeddedManifestName = "TidyMemo.exiftool-manifest.json";
    private const string CacheMarkerFileName = ".verified.sha256";

    private static readonly HttpClient DefaultHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    static ExifToolDownloadService()
    {
        DefaultHttpClient.DefaultRequestHeaders.UserAgent.ParseAdd("TidyMemo/1.0 (+https://github.com/agailloty/TidyMemo)");
    }

    private readonly HttpClient _httpClient;
    private readonly string? _cacheRootOverride;
    private readonly Func<string, CancellationToken, Task<string?>> _verifier;
    private readonly ExifToolManifest _manifest;

    public ExifToolDownloadService(
        HttpClient? httpClient = null,
        string? cacheRootOverride = null,
        ExifToolManifest? manifestOverride = null,
        Func<string, CancellationToken, Task<string?>>? verifier = null)
    {
        _httpClient = httpClient ?? DefaultHttpClient;
        _cacheRootOverride = cacheRootOverride;
        _manifest = manifestOverride ?? LoadEmbeddedManifest();
        _verifier = verifier ?? GetExifToolVersionAsync;
    }

    public ExifToolManifest Manifest => _manifest;

    public string ManifestVersion => _manifest.Version;

    public string PlatformRid => DetectCurrentRid();

    public string PlatformDescription =>
        _manifest.Platforms.TryGetValue(PlatformRid, out var asset)
            ? asset.Description
            : $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";

    public static ExifToolManifest LoadEmbeddedManifest()
    {
        var assembly = typeof(ExifToolDownloadService).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedManifestName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedManifestName}' was not found.");
        return JsonSerializer.Deserialize(stream, ExifToolManifestJsonContext.Default.ExifToolManifest)
            ?? throw new InvalidDataException("ExifTool manifest could not be deserialized.");
    }

    public static ExifToolManifest LoadManifestFromFile(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, ExifToolManifestJsonContext.Default.ExifToolManifest)
            ?? throw new InvalidDataException($"ExifTool manifest at '{path}' could not be deserialized.");
    }

    public string GetCacheRoot()
    {
        if (!string.IsNullOrWhiteSpace(_cacheRootOverride))
            return _cacheRootOverride;

        var envOverride = Environment.GetEnvironmentVariable("TIDYMEMO_EXIFTOOL_CACHE");
        if (!string.IsNullOrWhiteSpace(envOverride))
            return envOverride;

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            throw new InvalidOperationException("The local application data folder is unavailable.");

        return Path.Combine(appData, "TidyMemo", "cache", "exiftool");
    }

    public string GetCachedExecutablePath(string? rid = null)
    {
        var resolvedRid = rid ?? PlatformRid;
        var asset = GetPlatformAsset(resolvedRid);
        return Path.Combine(GetInstallDirectory(resolvedRid), asset.ExecutableRelativePath);
    }

    public string? TryFindCachedOrSystemExifTool()
    {
        try
        {
            var rid = PlatformRid;
            if (_manifest.Platforms.TryGetValue(rid, out var asset))
            {
                var installDir = GetInstallDirectory(rid);
                var cachedExec = Path.Combine(installDir, asset.ExecutableRelativePath);
                var markerPath = Path.Combine(installDir, CacheMarkerFileName);
                if (File.Exists(cachedExec) && File.Exists(markerPath) &&
                    string.Equals(File.ReadAllText(markerPath).Trim(), asset.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return cachedExec;
                }
            }
        }
        catch
        {
            // Fall through to PATH lookup.
        }

        return TryFindOnPath();
    }

    public async Task<string> EnsureDownloadedAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        string? ridOverride = null)
    {
        var rid = ridOverride ?? PlatformRid;
        var asset = GetPlatformAsset(rid);
        var expectedSha = asset.Sha256.Trim().ToLowerInvariant();
        if (expectedSha.Length != 64)
            throw new InvalidDataException($"Invalid SHA-256 checksum in manifest for '{rid}'.");

        var installDir = GetInstallDirectory(rid);
        var executablePath = Path.Combine(installDir, asset.ExecutableRelativePath);
        var markerPath = Path.Combine(installDir, CacheMarkerFileName);

        // 1. Verified extracted cache hit
        if (File.Exists(executablePath) && File.Exists(markerPath))
        {
            var markerSha = (await File.ReadAllTextAsync(markerPath, cancellationToken)).Trim().ToLowerInvariant();
            if (markerSha == expectedSha && !string.IsNullOrWhiteSpace(await _verifier(executablePath, cancellationToken)))
            {
                progress?.Report(1);
                return executablePath;
            }
        }

        // 2. Archive cache check or verified download
        var archiveDir = Path.Combine(GetCacheRoot(), "archives", _manifest.Version);
        Directory.CreateDirectory(archiveDir);
        var archivePath = Path.Combine(archiveDir, asset.ArchiveName);

        var hasValidArchive = false;
        if (File.Exists(archivePath))
        {
            var cachedSha = await ComputeSha256Async(archivePath, cancellationToken);
            if (string.Equals(cachedSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                hasValidArchive = true;
                progress?.Report(0.8);
            }
            else
            {
                File.Delete(archivePath);
            }
        }

        if (!hasValidArchive)
        {
            await DownloadVerifiedArchiveAsync(asset, expectedSha, archivePath, progress, cancellationToken);
        }

        // 3. Extract safely into staging directory and atomically move into install directory
        var stagingDir = $"{installDir}.staging.{Guid.NewGuid():N}";
        try
        {
            Directory.CreateDirectory(stagingDir);
            ExtractArchive(archivePath, asset.ArchiveType, stagingDir);
            FlattenSingleRootDirectory(stagingDir);

            if (!string.IsNullOrWhiteSpace(asset.RenameExecutableFrom))
            {
                var sourceExe = Path.Combine(stagingDir, asset.RenameExecutableFrom);
                var targetExe = Path.Combine(stagingDir, asset.ExecutableRelativePath);
                if (File.Exists(sourceExe) && !File.Exists(targetExe))
                    File.Move(sourceExe, targetExe, overwrite: true);
            }

            var stagedExecutable = Path.Combine(stagingDir, asset.ExecutableRelativePath);
            if (!File.Exists(stagedExecutable))
                throw new FileNotFoundException($"Expected executable '{asset.ExecutableRelativePath}' was not found inside '{asset.ArchiveName}'.");

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(stagedExecutable,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            var version = await _verifier(stagedExecutable, cancellationToken);
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidDataException("The extracted ExifTool binary failed verification (-ver).");

            await File.WriteAllTextAsync(Path.Combine(stagingDir, CacheMarkerFileName), expectedSha, cancellationToken);

            var parentDir = Path.GetDirectoryName(installDir);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            if (Directory.Exists(installDir))
                Directory.Delete(installDir, recursive: true);

            Directory.Move(stagingDir, installDir);
            progress?.Report(1);
            return executablePath;
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { /* ignore cleanup */ }
            }
        }
    }

    private async Task DownloadVerifiedArchiveAsync(
        ExifToolPlatformAsset asset,
        string expectedSha,
        string destinationArchivePath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (asset.Urls.Count == 0)
            throw new InvalidOperationException($"No download URLs are listed for '{asset.ArchiveName}'.");

        var errors = new List<string>();
        var tempPath = $"{destinationArchivePath}.download.{Guid.NewGuid():N}";

        foreach (var url in asset.Urls)
        {
            try
            {
                using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength;
                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        downloaded += read;
                        if (totalBytes > 0)
                            progress?.Report(Math.Min(0.85, (double)downloaded / totalBytes.Value * 0.85));
                    }
                    await target.FlushAsync(cancellationToken);
                }

                var actualSha = await ComputeSha256Async(tempPath, cancellationToken);
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{url}: SHA-256 mismatch (expected {expectedSha}, got {actualSha})");
                    File.Delete(tempPath);
                    continue;
                }

                File.Move(tempPath, destinationArchivePath, overwrite: true);
                return;
            }
            catch (OperationCanceledException)
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{url}: {ex.Message}");
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore */ }
                }
            }
        }

        throw new InvalidOperationException(
            $"Unable to download verified ExifTool {_manifest.Version} archive: {string.Join(" | ", errors)}");
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void ExtractArchive(string archivePath, string archiveType, string destinationDirectory)
    {
        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            fullDestRoot += Path.DirectorySeparatorChar;

        if (string.Equals(archiveType, "zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries)
            {
                var targetPath = ResolveSafePath(fullDestRoot, entry.FullName);
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                var dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                entry.ExtractToFile(targetPath, overwrite: true);
            }
            return;
        }

        if (string.Equals(archiveType, "tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            using var fileStream = File.OpenRead(archivePath);
            using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
            using var tarReader = new TarReader(gzipStream);

            while (tarReader.GetNextEntry() is { } entry)
            {
                if (string.IsNullOrWhiteSpace(entry.Name))
                    continue;

                var targetPath = ResolveSafePath(fullDestRoot, entry.Name);
                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(targetPath);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    var dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    if (entry.DataStream != null)
                    {
                        using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
                        entry.DataStream.CopyTo(output);
                    }
                }
            }
            return;
        }

        throw new NotSupportedException($"Unsupported archive type '{archiveType}'.");
    }

    private static string ResolveSafePath(string fullDestRootWithSeparator, string entryName)
    {
        var normalizedEntry = entryName.Replace('\\', '/').TrimStart('/');
        var combined = Path.GetFullPath(Path.Combine(fullDestRootWithSeparator, normalizedEntry));
        if (!combined.StartsWith(fullDestRootWithSeparator, StringComparison.Ordinal))
            throw new InvalidDataException($"Archive entry '{entryName}' attempts path traversal outside extraction directory.");
        return combined;
    }

    private static void FlattenSingleRootDirectory(string directory)
    {
        var entries = Directory.GetFileSystemEntries(directory);
        if (entries.Length != 1 || !Directory.Exists(entries[0]))
            return;

        var singleSubdir = entries[0];
        var tempMove = Path.Combine(directory, $"__flatten_{Guid.NewGuid():N}");
        Directory.Move(singleSubdir, tempMove);

        foreach (var child in Directory.GetFileSystemEntries(tempMove))
        {
            var name = Path.GetFileName(child);
            var target = Path.Combine(directory, name);
            if (Directory.Exists(child))
                Directory.Move(child, target);
            else
                File.Move(child, target, overwrite: true);
        }

        Directory.Delete(tempMove, recursive: true);
    }

    public static async Task<string?> GetExifToolVersionAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = path,
                ArgumentList = { "-ver" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null)
                return null;

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? TryFindOnPath()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        var candidates = OperatingSystem.IsWindows()
            ? new[] { "exiftool.exe", "exiftool(-k).exe" }
            : new[] { "exiftool" };

        var searchDirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!OperatingSystem.IsWindows())
        {
            searchDirs.Add("/opt/homebrew/bin");
            searchDirs.Add("/usr/local/bin");
            searchDirs.Add("/usr/bin");
        }

        foreach (var dir in searchDirs.Distinct())
        {
            foreach (var name in candidates)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                    return full;
            }
        }

        return null;
    }

    private string GetInstallDirectory(string rid) =>
        Path.Combine(GetCacheRoot(), "install", _manifest.Version, rid);

    private ExifToolPlatformAsset GetPlatformAsset(string rid)
    {
        if (_manifest.Platforms.TryGetValue(rid, out var asset))
            return asset;

        throw new PlatformNotSupportedException(
            $"Automatic ExifTool download is not available for '{rid}' ({RuntimeInformation.OSDescription} / {RuntimeInformation.OSArchitecture}). You can still select an existing exiftool executable.");
    }

    public static string DetectCurrentRid()
    {
        var arch = RuntimeInformation.OSArchitecture;
        if (OperatingSystem.IsWindows())
        {
            return arch switch
            {
                Architecture.X64 => "win-x64",
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-x64", // Windows ARM64 runs x64 binaries seamlessly
                _ => "win-x64"
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return arch switch
            {
                Architecture.Arm64 => "osx-arm64",
                Architecture.X64 => "osx-x64",
                _ => "osx-x64"
            };
        }

        if (OperatingSystem.IsLinux())
        {
            return arch switch
            {
                Architecture.Arm64 => "linux-arm64",
                Architecture.X64 => "linux-x64",
                _ => "linux-x64"
            };
        }

        return "unknown";
    }
}
