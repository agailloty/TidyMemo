using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Models;
using TidyMemo.Services;
using TidyMemo.ViewModels;
using Xunit;

namespace TidyMemo.Tests;

public class ExifGpsEditorViewModelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"tidymemo-vm-{Guid.NewGuid():N}");

    public ExifGpsEditorViewModelTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task GeoSetterWorkflow_AssignMarkerFavoriteTrackSyncAndSave()
    {
        var ct = TestContext.Current.CancellationToken;
        var photo1 = Path.Combine(_tempDir, "IMG_001.jpg");
        var video1 = Path.Combine(_tempDir, "VID_001.mp4");
        var fakeExifTool = Path.Combine(_tempDir, "exiftool");
        await File.WriteAllTextAsync(photo1, "fake-jpg", ct);
        await File.WriteAllTextAsync(video1, "fake-mp4", ct);
        await File.WriteAllTextAsync(fakeExifTool, "fake-bin", ct);

        var gpxPath = Path.Combine(_tempDir, "hike.gpx");
        await File.WriteAllTextAsync(gpxPath, """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
              <trk><name>Hike</name><trkseg>
                <trkpt lat="45.0000" lon="6.0000"><ele>1000</ele><time>2026-06-15T10:00:00Z</time></trkpt>
                <trkpt lat="45.1000" lon="6.1000"><ele>1200</ele><time>2026-06-15T10:10:00Z</time></trkpt>
              </trkseg></trk>
            </gpx>
            """, ct);

        var fakeService = new FakeExifToolService(new[]
        {
            new MediaMetadataSnapshot
            {
                FilePath = photo1,
                MediaKind = MediaKind.Photo,
                DateTaken = new DateTime(2026, 6, 15, 10, 5, 0),
                DateTakenIsUtc = true
            },
            new MediaMetadataSnapshot
            {
                FilePath = video1,
                MediaKind = MediaKind.Video,
                DateTaken = new DateTime(2026, 6, 15, 10, 5, 0),
                DateTakenIsUtc = true
            }
        });

        var settings = new SettingsViewModel(new SettingsService(), new StubDialogService(), new FfmpegDownloadService());
        settings.ExifToolPath = fakeExifTool;

        var favStore = new FavoriteGpsStore(Path.Combine(_tempDir, "favorites.json"));
        var vm = new ExifGpsEditorViewModel(
            fakeService,
            new StubDialogService(),
            settings,
            favStore,
            new GpsTrackParser(),
            new GpsTrackSynchronizer(),
            () => { });

        await vm.LoadMediaFilesAsync(new[] { photo1, video1 }, ct);
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(0, vm.GeotaggedCount);

        // 1. Map click + Save Favorite + Apply Favorite to all selected
        vm.HandleMapClicked(48.85837, 2.294481);
        vm.EditCity = "Paris";
        vm.EditCountry = "France";
        vm.NewFavoriteName = "Eiffel Spot";
        vm.SaveCurrentPositionAsFavoriteCommand.Execute(null);
        Assert.Single(vm.Favorites);

        vm.SelectAllCommand.Execute(null);
        vm.ApplyFavoriteToSelectedCommand.Execute(vm.Favorites[0]);
        Assert.Equal(2, vm.ModifiedCount);
        Assert.Equal(2, vm.GeotaggedCount);

        // 2. Revert & instead synchronize via GPX track
        vm.DiscardAllChangesCommand.Execute(null);
        Assert.Equal(0, vm.ModifiedCount);
        Assert.Equal(0, vm.GeotaggedCount);

        vm.LoadTrackFilesFromPaths(new[] { gpxPath });
        Assert.True(vm.HasLoadedTracks);
        vm.ApplyTrackSyncCommand.Execute(null);
        Assert.Equal(2, vm.ModifiedCount);
        Assert.Equal(45.05, vm.FilteredItems[0].Latitude!.Value, 4);
        Assert.Equal(6.05, vm.FilteredItems[1].Longitude!.Value, 4);

        // 3. Save changes via ExifTool
        await vm.SaveChangesCommand.ExecuteAsync(null);
        Assert.Equal(2, fakeService.WrittenRequests.Count);
        Assert.Equal(0, vm.ModifiedCount);
        Assert.Contains(fakeService.WrittenRequests, r => r.MediaKind == MediaKind.Video && r.UpdateGps);
    }

    private sealed class FakeExifToolService : IExifToolService
    {
        private readonly Dictionary<string, MediaMetadataSnapshot> _snapshots;
        public List<MediaMetadataWriteRequest> WrittenRequests { get; } = new();

        public FakeExifToolService(IEnumerable<MediaMetadataSnapshot> initial)
        {
            _snapshots = initial.ToDictionary(s => s.FilePath, s => s, StringComparer.OrdinalIgnoreCase);
        }

        public Task<IReadOnlyList<MediaMetadataSnapshot>> ReadMetadataBatchAsync(
            IReadOnlyList<string> filePaths,
            string? exifToolPath,
            CancellationToken cancellationToken = default)
        {
            var list = filePaths
                .Where(p => _snapshots.ContainsKey(p))
                .Select(p => _snapshots[p])
                .ToList();
            return Task.FromResult<IReadOnlyList<MediaMetadataSnapshot>>(list);
        }

        public Task<IReadOnlyList<ExifToolWriteFileResult>> WriteMetadataBatchAsync(
            IReadOnlyList<MediaMetadataWriteRequest> requests,
            string exifToolPath,
            ExifToolWriteOptions options,
            IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var results = new List<ExifToolWriteFileResult>();
            foreach (var req in requests)
            {
                WrittenRequests.Add(req);
                if (_snapshots.TryGetValue(req.FilePath, out var existing))
                {
                    _snapshots[req.FilePath] = new MediaMetadataSnapshot
                    {
                        FilePath = existing.FilePath,
                        MediaKind = existing.MediaKind,
                        Gps = req.ClearGps ? null : (req.UpdateGps ? req.Gps : existing.Gps),
                        Location = req.UpdateLocation && req.Location != null ? req.Location : existing.Location,
                        DateTaken = req.UpdateDateTaken ? req.DateTaken : existing.DateTaken,
                        DateTakenIsUtc = existing.DateTakenIsUtc
                    };
                }
                results.Add(new ExifToolWriteFileResult(req.FilePath, true, "1 image files updated"));
            }
            return Task.FromResult<IReadOnlyList<ExifToolWriteFileResult>>(results);
        }
    }

    private sealed class StubDialogService : IDialogService
    {
        public Task<string?> ShowFolderBrowserDialogAsync() => Task.FromResult<string?>(null);
        public Task<string?> ShowFilePickerAsync(string title, string[] patterns) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<string>> ShowFilePickerMultipleAsync(string title, string[] patterns) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string?> ShowSaveFilePickerAsync(string title, string suggestedFileName, string extension) =>
            Task.FromResult<string?>(null);
        public Task<ExifMetadataDialogResult> ShowExifMetadataDialogAsync(ExifInput exifInput) =>
            Task.FromResult(new ExifMetadataDialogResult());
    }
}
