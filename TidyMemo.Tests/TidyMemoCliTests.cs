using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Cli;
using TidyMemo.Models;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public sealed class TidyMemoCliTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"tidymemo-cli-{Guid.NewGuid():N}");

    public TidyMemoCliTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task RootHelpAndUnknownCommandReturnExpectedExitCodes()
    {
        var ct = TestContext.Current.CancellationToken;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var cli = new TidyMemoCli(stdout, stderr);

        var helpExit = await cli.RunAsync(["--help"], ct);
        Assert.Equal(0, helpExit);
        Assert.Contains("images", stdout.ToString());
        Assert.Contains("exif", stdout.ToString());
        Assert.Contains("video", stdout.ToString());
        Assert.Contains("slideshow", stdout.ToString());
        Assert.Contains("config", stdout.ToString());

        var badExit = await cli.RunAsync(["does-not-exist"], ct);
        Assert.Equal(2, badExit);
        Assert.Contains("Unknown command", stderr.ToString());
    }

    [Fact]
    public async Task ImagesPreviewAndRenameWorkEndToEndWithOrganizationAndDisambiguation()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Path.Combine(_tempDir, "photos");
        Directory.CreateDirectory(dir);
        var img1 = Path.Combine(dir, "a.jpg");
        var img2 = Path.Combine(dir, "b.jpg");
        await File.WriteAllBytesAsync(img1, [0xFF, 0xD8, 0xFF, 0xD9], ct);
        await File.WriteAllBytesAsync(img2, [0xFF, 0xD8, 0xFF, 0xD9], ct);
        var stamp = new DateTime(2026, 8, 14, 15, 30, 0);
        File.SetLastWriteTime(img1, stamp);
        File.SetLastWriteTime(img2, stamp);

        // 1. Preview JSON
        var previewOut = new StringWriter();
        var cli = new TidyMemoCli(previewOut, new StringWriter());
        var previewExit = await cli.RunAsync(
            ["images", "preview", dir, "--date-source", "modified", "--pattern", "YYYY-MM-DD", "--organize", "--folder-pattern", "%year%/%month%", "--json"],
            ct);
        Assert.Equal(0, previewExit);

        using (var doc = JsonDocument.Parse(previewOut.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("totalFiles").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("disambiguatedFiles").GetInt32());
        }
        Assert.True(File.Exists(img1)); // Dry run did not modify files

        // 2. Real rename + organize
        var renameOut = new StringWriter();
        var cli2 = new TidyMemoCli(renameOut, new StringWriter());
        var renameExit = await cli2.RunAsync(
            ["images", "rename", dir, "--date-source", "modified", "--pattern", "YYYY-MM-DD", "--organize", "--folder-pattern", "%year%/%month%", "--json"],
            ct);
        Assert.Equal(0, renameExit);

        using (var doc = JsonDocument.Parse(renameOut.ToString()))
        {
            Assert.False(doc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("renamedFiles").GetInt32());
        }
        Assert.False(File.Exists(img1));
        Assert.False(File.Exists(img2));
        Assert.Equal(2, Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task ExifCommandsSupportInspectSetGpsTrackSyncAndFavorites()
    {
        var ct = TestContext.Current.CancellationToken;
        var photo = Path.Combine(_tempDir, "IMG_100.jpg");
        var fakeExifTool = Path.Combine(_tempDir, "exiftool");
        await File.WriteAllTextAsync(photo, "jpg", ct);
        await File.WriteAllTextAsync(fakeExifTool, "bin", ct);

        var gpxPath = Path.Combine(_tempDir, "walk.gpx");
        await File.WriteAllTextAsync(gpxPath, """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
              <trk><name>Walk</name><trkseg>
                <trkpt lat="48.8500" lon="2.2900"><ele>30</ele><time>2026-06-15T10:00:00Z</time></trkpt>
                <trkpt lat="48.8600" lon="2.3000"><ele>40</ele><time>2026-06-15T10:10:00Z</time></trkpt>
              </trkseg></trk>
            </gpx>
            """, ct);

        var fakeExif = new FakeExifToolService(
        [
            new MediaMetadataSnapshot
            {
                FilePath = photo,
                MediaKind = MediaKind.Photo,
                DateTaken = new DateTime(2026, 6, 15, 10, 5, 0),
                DateTakenIsUtc = true,
                AllTags = [new ExifTagEntry("EXIF", "Model", "X100V")]
            }
        ]);
        var favStore = new FavoriteGpsStore(Path.Combine(_tempDir, "favs.json"));

        // 1. Inspect missing-gps JSON
        var inspectOut = new StringWriter();
        var cli = new TidyMemoCli(inspectOut, new StringWriter(), exifToolService: fakeExif, favoriteStore: favStore);
        Assert.Equal(0, await cli.RunAsync(["exif", "inspect", photo, "--filter", "missing-gps", "--json"], ct));
        Assert.Contains("X100V", inspectOut.ToString());

        // 2. Set GPS & IPTC location
        var setOut = new StringWriter();
        cli = new TidyMemoCli(setOut, new StringWriter(), exifToolService: fakeExif, favoriteStore: favStore);
        Assert.Equal(0, await cli.RunAsync(
            ["exif", "set-gps", photo, "--coords", "48.85837, 2.29448", "--alt", "35", "--city", "Paris", "--country", "France", "--exiftool", fakeExifTool, "--json"],
            ct));
        Assert.Single(fakeExif.LastWrites);
        Assert.True(fakeExif.LastWrites[0].UpdateGps);
        Assert.Equal("Paris", fakeExif.LastWrites[0].Location?.City);

        // 3. Favorites add -> list -> apply -> export -> delete
        Assert.Equal(0, await cli.RunAsync(
            ["exif", "favorites", "add", "--name", "Eiffel", "--lat", "48.85837", "--lon", "2.29448", "--city", "Paris"],
            ct));
        var favListOut = new StringWriter();
        cli = new TidyMemoCli(favListOut, new StringWriter(), exifToolService: fakeExif, favoriteStore: favStore);
        Assert.Equal(0, await cli.RunAsync(["exif", "favorites", "list", "--json"], ct));
        Assert.Contains("Eiffel", favListOut.ToString());

        Assert.Equal(0, await cli.RunAsync(
            ["exif", "favorites", "apply", photo, "--name", "Eiffel", "--exiftool", fakeExifTool],
            ct));
        Assert.Equal(48.85837, fakeExif.LastWrites[0].Gps!.Latitude, 4);

        var exportedFavs = Path.Combine(_tempDir, "exported-favs.json");
        Assert.Equal(0, await cli.RunAsync(["exif", "favorites", "export", exportedFavs], ct));
        Assert.True(File.Exists(exportedFavs));
        Assert.Equal(0, await cli.RunAsync(["exif", "favorites", "delete", "--name", "Eiffel"], ct));
        Assert.Empty(favStore.Load());

        // 4. Track sync GPX
        var syncOut = new StringWriter();
        cli = new TidyMemoCli(syncOut, new StringWriter(), exifToolService: fakeExif, favoriteStore: favStore);
        Assert.Equal(0, await cli.RunAsync(
            ["exif", "sync-track", photo, "--track", gpxPath, "--exiftool", fakeExifTool, "--json"],
            ct));
        using var syncDoc = JsonDocument.Parse(syncOut.ToString());
        Assert.Equal(1, syncDoc.RootElement.GetProperty("matched").GetInt32());
        Assert.Equal(1, syncDoc.RootElement.GetProperty("written").GetInt32());
        Assert.Equal(48.855, fakeExif.LastWrites[0].Gps!.Latitude, 3);
    }

    [Fact]
    public async Task VideoDryRunAndPresetsReturnStructuredJson()
    {
        var ct = TestContext.Current.CancellationToken;
        var clip = Path.Combine(_tempDir, "clip.mp4");
        await File.WriteAllBytesAsync(clip, [1, 2, 3, 4], ct);

        var presetsOut = new StringWriter();
        var cli = new TidyMemoCli(presetsOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(["video", "presets", "--json"], ct));
        Assert.Contains("balanced", presetsOut.ToString());

        var compressOut = new StringWriter();
        cli = new TidyMemoCli(compressOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(
            ["video", "compress", clip, "--preset", "balanced", "--codec", "h265", "--output-subfolder", "Out", "--dry-run", "--json"],
            ct));
        using var doc = JsonDocument.Parse(compressOut.ToString());
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("totalFiles").GetInt32());
        Assert.Contains("Out", doc.RootElement.GetProperty("results")[0].GetProperty("outputPath").GetString());

        var gifOut = new StringWriter();
        cli = new TidyMemoCli(gifOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(
            ["video", "gif", clip, "--width", "480", "--fps", "15", "--speed", "2", "--dry-run", "--json"],
            ct));
        Assert.Contains("SpeedUpAndExportGif", gifOut.ToString());
    }

    [Fact]
    public async Task SlideshowCatalogsAndCreateSaveProjectWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var img = Path.Combine(_tempDir, "01.jpg");
        await File.WriteAllBytesAsync(img, [0xFF, 0xD8, 0xFF, 0xD9], ct);
        var projectFile = Path.Combine(_tempDir, "trip.slidetune");

        var transOut = new StringWriter();
        var cli = new TidyMemoCli(transOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(["slideshow", "transitions", "--json"], ct));
        Assert.Contains("fade", transOut.ToString());

        var motionOut = new StringWriter();
        cli = new TidyMemoCli(motionOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(["slideshow", "motions", "--json"], ct));
        Assert.Contains("slow-zoom-in", motionOut.ToString());

        // Save project without rendering (no --output needed when --save-project is provided)
        var createOut = new StringWriter();
        cli = new TidyMemoCli(createOut, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(
            [
                "slideshow", "create", img,
                "--save-project", projectFile,
                "--resolution", "4k",
                "--duration", "4.5",
                "--transition-mode", "native", "--transition", "dissolve", "--transition-duration", "1.2",
                "--motion-mode", "preset", "--motion", "slow-zoom-in", "--motion-intensity", "strong",
                "--border", "--border-width", "10", "--shadow",
                "--json"
            ],
            ct));

        Assert.True(File.Exists(projectFile));
        var loaded = await new JsonSlideshowProjectStore().LoadAsync(projectFile, ct);
        Assert.Equal(3840, loaded.Presentation.Width);
        Assert.Equal(2160, loaded.Presentation.Height);
        Assert.Equal(4.5, loaded.Presentation.ImageDuration);
        Assert.Equal(TransitionMode.Native, loaded.Presentation.TransitionMode);
        Assert.Equal("dissolve", loaded.Presentation.TransitionId);
        Assert.Equal(PhotoMotionMode.Preset, loaded.Presentation.MotionMode);
        Assert.Equal("slow-zoom-in", loaded.Presentation.MotionId);
        Assert.Equal(MotionIntensity.Strong, loaded.Presentation.MotionIntensity);
        Assert.True(loaded.Presentation.EnableBorder);
        Assert.Equal(10, loaded.Presentation.BorderWidth);
        Assert.True(loaded.Presentation.EnableShadow);
    }

    [Fact]
    public async Task ConfigShowReturnsValidJson()
    {
        var ct = TestContext.Current.CancellationToken;
        var stdout = new StringWriter();
        var cli = new TidyMemoCli(stdout, new StringWriter());
        Assert.Equal(0, await cli.RunAsync(["config", "show", "--json"], ct));
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.True(doc.RootElement.TryGetProperty("outputSubfolderName", out _));
        Assert.True(doc.RootElement.TryGetProperty("themeVariant", out _));
    }

    private sealed class FakeExifToolService(IReadOnlyList<MediaMetadataSnapshot> snapshots) : IExifToolService
    {
        public IReadOnlyList<MediaMetadataWriteRequest> LastWrites { get; private set; } = Array.Empty<MediaMetadataWriteRequest>();

        public Task<IReadOnlyList<MediaMetadataSnapshot>> ReadMetadataBatchAsync(
            IReadOnlyList<string> filePaths, string? exifToolPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);

        public Task<IReadOnlyList<ExifToolWriteFileResult>> WriteMetadataBatchAsync(
            IReadOnlyList<MediaMetadataWriteRequest> requests, string exifToolPath, ExifToolWriteOptions options,
            IProgress<(int Completed, int Total, string CurrentFile)>? progress = null, CancellationToken cancellationToken = default)
        {
            LastWrites = requests;
            IReadOnlyList<ExifToolWriteFileResult> res = requests
                .Select(r => new ExifToolWriteFileResult(r.FilePath, true, "Updated"))
                .ToList();
            return Task.FromResult(res);
        }
    }
}
