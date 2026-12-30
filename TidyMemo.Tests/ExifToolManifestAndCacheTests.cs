using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Models;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public class ExifToolManifestAndCacheTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tidymemo-et-tests-{Guid.NewGuid():N}");

    public ExifToolManifestAndCacheTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void EmbeddedManifest_HasValidSchemaAndAllSupportedPlatforms()
    {
        var manifest = ExifToolDownloadService.LoadEmbeddedManifest();

        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal("exiftool", manifest.Tool);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Version));

        var expectedRids = new[] { "win-x64", "win-x86", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64" };
        foreach (var rid in expectedRids)
        {
            Assert.True(manifest.Platforms.TryGetValue(rid, out var asset), $"Missing platform '{rid}'");
            Assert.NotNull(asset);
            Assert.Equal(64, asset!.Sha256.Length);
            Assert.True(asset.Sha256.All(c => Uri.IsHexDigit(c)), $"Invalid SHA-256 for {rid}");
            Assert.NotEmpty(asset.Urls);
            Assert.False(string.IsNullOrWhiteSpace(asset.ExecutableRelativePath));
        }

        Assert.Equal("exiftool(-k).exe", manifest.Platforms["win-x64"].RenameExecutableFrom);
        Assert.Equal("zip", manifest.Platforms["win-x64"].ArchiveType);
        Assert.Equal("tar.gz", manifest.Platforms["osx-arm64"].ArchiveType);
    }

    [Fact]
    public async Task EnsureDownloadedAsync_DownloadsVerifiesExtractsAndCachesZip()
    {
        var ct = TestContext.Current.CancellationToken;
        var archiveBytes = CreateTestZipArchive("exiftool-13.71_64/exiftool(-k).exe", "fake-exiftool-binary");
        var sha = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant();

        var manifest = new ExifToolManifest
        {
            Version = "13.71",
            Platforms = new Dictionary<string, ExifToolPlatformAsset>
            {
                ["win-x64"] = new()
                {
                    Description = "Windows x64",
                    ArchiveType = "zip",
                    ArchiveName = "exiftool-13.71_64.zip",
                    Sha256 = sha,
                    ExecutableRelativePath = "exiftool.exe",
                    RenameExecutableFrom = "exiftool(-k).exe",
                    Urls = new List<string> { "https://example.test/exiftool-13.71_64.zip" }
                }
            }
        };

        var handler = new CountingHttpMessageHandler(archiveBytes);
        var client = new HttpClient(handler);
        var cacheDir = Path.Combine(_tempRoot, "cache-zip");
        var service = new ExifToolDownloadService(
            httpClient: client,
            cacheRootOverride: cacheDir,
            manifestOverride: manifest,
            verifier: (_, _) => Task.FromResult<string?>("13.71"));

        var firstPath = await service.EnsureDownloadedAsync(cancellationToken: ct, ridOverride: "win-x64");
        Assert.True(File.Exists(firstPath));
        Assert.EndsWith("exiftool.exe", firstPath);
        Assert.Equal(1, handler.RequestCount);

        // Second call must hit the verified extracted cache with zero HTTP calls
        var secondPath = await service.EnsureDownloadedAsync(cancellationToken: ct, ridOverride: "win-x64");
        Assert.Equal(firstPath, secondPath);
        Assert.Equal(1, handler.RequestCount);

        // Removing install folder should still re-extract from the cached archive with zero HTTP calls!
        Directory.Delete(Path.GetDirectoryName(firstPath)!, recursive: true);
        var thirdPath = await service.EnsureDownloadedAsync(cancellationToken: ct, ridOverride: "win-x64");
        Assert.True(File.Exists(thirdPath));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task EnsureDownloadedAsync_ExtractsTarGzForUnixPlatforms()
    {
        var ct = TestContext.Current.CancellationToken;
        var tarGzBytes = CreateTestTarGzArchive("Image-ExifTool-13.71/exiftool", "#!/usr/bin/env perl\nprint \"13.71\\n\";\n");
        var sha = Convert.ToHexString(SHA256.HashData(tarGzBytes)).ToLowerInvariant();

        var manifest = new ExifToolManifest
        {
            Version = "13.71",
            Platforms = new Dictionary<string, ExifToolPlatformAsset>
            {
                ["osx-arm64"] = new()
                {
                    Description = "macOS Apple Silicon",
                    ArchiveType = "tar.gz",
                    ArchiveName = "Image-ExifTool-13.71.tar.gz",
                    Sha256 = sha,
                    ExecutableRelativePath = "exiftool",
                    Urls = new List<string> { "https://example.test/Image-ExifTool-13.71.tar.gz" }
                }
            }
        };

        var handler = new CountingHttpMessageHandler(tarGzBytes);
        var service = new ExifToolDownloadService(
            httpClient: new HttpClient(handler),
            cacheRootOverride: Path.Combine(_tempRoot, "cache-targz"),
            manifestOverride: manifest,
            verifier: (_, _) => Task.FromResult<string?>("13.71"));

        var execPath = await service.EnsureDownloadedAsync(cancellationToken: ct, ridOverride: "osx-arm64");
        Assert.True(File.Exists(execPath));
        Assert.EndsWith("exiftool", execPath);
        Assert.Contains("13.71", await File.ReadAllTextAsync(execPath, ct));
    }

    [Fact]
    public async Task EnsureDownloadedAsync_RejectsCorruptedChecksum()
    {
        var ct = TestContext.Current.CancellationToken;
        var archiveBytes = CreateTestZipArchive("exiftool-13.71_64/exiftool(-k).exe", "tampered");
        var wrongSha = new string('a', 64);

        var manifest = new ExifToolManifest
        {
            Version = "13.71",
            Platforms = new Dictionary<string, ExifToolPlatformAsset>
            {
                ["win-x64"] = new()
                {
                    Description = "Windows x64",
                    ArchiveType = "zip",
                    ArchiveName = "exiftool-13.71_64.zip",
                    Sha256 = wrongSha,
                    ExecutableRelativePath = "exiftool.exe",
                    Urls = new List<string> { "https://example.test/tampered.zip" }
                }
            }
        };

        var service = new ExifToolDownloadService(
            httpClient: new HttpClient(new CountingHttpMessageHandler(archiveBytes)),
            cacheRootOverride: Path.Combine(_tempRoot, "cache-bad"),
            manifestOverride: manifest,
            verifier: (_, _) => Task.FromResult<string?>("13.71"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.EnsureDownloadedAsync(cancellationToken: ct, ridOverride: "win-x64"));
        Assert.Contains("SHA-256 mismatch", ex.Message);
    }

    [Fact]
    public void ExtractArchive_BlocksPathTraversalZipSlip()
    {
        var zipPath = Path.Combine(_tempRoot, "evil.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../escape.txt");
            using var sw = new StreamWriter(entry.Open());
            sw.Write("nope");
        }

        var dest = Path.Combine(_tempRoot, "safe-dest");
        Directory.CreateDirectory(dest);

        Assert.Throws<InvalidDataException>(() => ExifToolDownloadService.ExtractArchive(zipPath, "zip", dest));
    }

    private static byte[] CreateTestZipArchive(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return ms.ToArray();
    }

    private static byte[] CreateTestTarGzArchive(string entryName, string content)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: true))
        {
            var data = Encoding.UTF8.GetBytes(content);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
            {
                DataStream = new MemoryStream(data)
            };
            tar.WriteEntry(entry);
        }
        return ms.ToArray();
    }

    private sealed class CountingHttpMessageHandler(byte[] payload) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            response.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(response);
        }
    }
}
