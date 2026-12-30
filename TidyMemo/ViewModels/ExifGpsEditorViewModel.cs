using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TidyMemo.Controls;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.ViewModels;

public partial class ExifGpsEditorViewModel : ViewModelBase
{
    private readonly IExifToolService _exifToolService;
    private readonly IDialogService _dialogService;
    private readonly FavoriteGpsStore _favoriteStore;
    private readonly GpsTrackParser _trackParser;
    private readonly GpsTrackSynchronizer _trackSynchronizer;
    private readonly Action _openSettingsAction;
    private readonly List<MediaMetadataItemViewModel> _allItems = new();
    private GpsCoordinate? _copiedGps;
    private GpsLocationInfo? _copiedLocation;

    public SettingsViewModel Settings { get; }

    public ObservableCollection<MediaMetadataItemViewModel> FilteredItems { get; } = new();
    public ObservableCollection<FavoriteGpsLocation> Favorites { get; } = new();
    public ObservableCollection<FavoriteGpsLocation> FilteredFavorites { get; } = new();
    public ObservableCollection<GpsTrack> LoadedTracks { get; } = new();
    public ObservableCollection<GpsSyncMatchResult> SyncPreviewResults { get; } = new();
    public ObservableCollection<ExifTagEntry> FilteredActiveTags { get; } = new();

    public IReadOnlyList<string> FilterModes { get; } = new[] { "All", "With GPS", "Missing GPS", "Modified" };
    public IReadOnlyList<GpsInterpolationMode> SyncInterpolationModes { get; } =
        new[] { GpsInterpolationMode.Linear, GpsInterpolationMode.Nearest };

    // ── Filtering & Selection ────────────────────────────────────────────
    [ObservableProperty] private string _selectedFilterMode = "All";
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _includeSubfolders;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveItem))]
    [NotifyCanExecuteChangedFor(nameof(CopyGpsCommand))]
    private MediaMetadataItemViewModel? _activeItem;

    [ObservableProperty] private Bitmap? _activePreviewBitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    private int _totalCount;

    [ObservableProperty] private int _geotaggedCount;
    [ObservableProperty] private int _missingGpsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModifiedItems))]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    [NotifyCanExecuteChangedFor(nameof(SaveChangesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardAllChangesCommand))]
    private int _modifiedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(TargetCountText))]
    private int _selectedCount;

    // ── Map State ────────────────────────────────────────────────────────
    [ObservableProperty] private double _mapCenterLatitude = 46.603354;
    [ObservableProperty] private double _mapCenterLongitude = 1.888334;
    [ObservableProperty] private double _mapZoom = 5.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTargetMarker))]
    [NotifyPropertyChangedFor(nameof(TargetMarkerDisplay))]
    [NotifyCanExecuteChangedFor(nameof(AssignMapPositionToSelectedCommand))]
    private double? _targetLatitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTargetMarker))]
    [NotifyPropertyChangedFor(nameof(TargetMarkerDisplay))]
    [NotifyCanExecuteChangedFor(nameof(AssignMapPositionToSelectedCommand))]
    private double? _targetLongitude;

    [ObservableProperty] private IReadOnlyList<MapPhotoMarker> _photoMarkers = Array.Empty<MapPhotoMarker>();
    [ObservableProperty] private IReadOnlyList<MapFavoriteMarker> _favoriteMarkers = Array.Empty<MapFavoriteMarker>();
    [ObservableProperty] private IReadOnlyList<GpsTrackPoint> _trackPoints = Array.Empty<GpsTrackPoint>();
    [ObservableProperty] private bool _showFavoritesOnMap = true;
    [ObservableProperty] private bool _showTrackOnMap = true;

    // ── GPS & Location Inspector Fields ──────────────────────────────────
    [ObservableProperty] private string _quickCoordinateInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditDmsPreview))]
    private string _editLatitudeText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditDmsPreview))]
    private string _editLongitudeText = string.Empty;

    [ObservableProperty] private string _editAltitudeText = string.Empty;
    [ObservableProperty] private string _editDirectionText = string.Empty;
    [ObservableProperty] private string _editSublocation = string.Empty;
    [ObservableProperty] private string _editCity = string.Empty;
    [ObservableProperty] private string _editState = string.Empty;
    [ObservableProperty] private string _editCountry = string.Empty;
    [ObservableProperty] private string _editCountryCode = string.Empty;

    // ── Favorites Inspector Fields ───────────────────────────────────────
    [ObservableProperty] private string _favoriteSearchQuery = string.Empty;
    [ObservableProperty] private string _newFavoriteName = string.Empty;
    [ObservableProperty] private string _newFavoriteCategory = string.Empty;
    [ObservableProperty] private string _newFavoriteNotes = string.Empty;
    [ObservableProperty] private bool _applyFavoriteLocationMetadata = true;
    [ObservableProperty] private FavoriteGpsLocation? _selectedFavorite;

    // ── Track Sync Inspector Fields ──────────────────────────────────────
    [ObservableProperty] private double _syncTimeZoneOffsetHours = Math.Round(TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalHours, 2);
    [ObservableProperty] private bool _syncUsePhotoOffsetWhenAvailable = true;
    [ObservableProperty] private int _syncCameraClockOffsetSeconds;
    [ObservableProperty] private GpsInterpolationMode _selectedSyncInterpolationMode = GpsInterpolationMode.Linear;
    [ObservableProperty] private int _syncMaxTimeGapMinutes = 10;
    [ObservableProperty] private bool _syncIgnoreMaxTimeGap;
    [ObservableProperty] private bool _syncOnlyFilesWithoutGps;
    [ObservableProperty] private bool _syncSelectedFilesOnly;
    [ObservableProperty] private string _trackSummaryText = LocalizationService.Instance.Get("Exif.TrackInitial");
    [ObservableProperty] private string _syncPreviewSummary = string.Empty;

    // ── EXIF & Tags Inspector Fields ─────────────────────────────────────
    [ObservableProperty] private string _editDateTakenText = string.Empty;
    [ObservableProperty] private int _timeShiftHours;
    [ObservableProperty] private int _timeShiftMinutes;
    [ObservableProperty] private int _timeShiftSeconds;
    [ObservableProperty] private string _editTitle = string.Empty;
    [ObservableProperty] private string _editDescription = string.Empty;
    [ObservableProperty] private string _editArtist = string.Empty;
    [ObservableProperty] private string _editCopyright = string.Empty;
    [ObservableProperty] private string _editKeywords = string.Empty;
    [ObservableProperty] private int _editRating;
    [ObservableProperty] private string _customTagName = string.Empty;
    [ObservableProperty] private string _customTagValue = string.Empty;
    [ObservableProperty] private string _tagSearchQuery = string.Empty;

    // ── Studio Panel Visibility & Inspector Tabs ─────────────────────────
    [ObservableProperty] private bool _showMediaPool = true;
    [ObservableProperty] private bool _showMapPanel = true;
    [ObservableProperty] private bool _showInspectorPanel = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGpsTab))]
    [NotifyPropertyChangedFor(nameof(IsFavoritesTab))]
    [NotifyPropertyChangedFor(nameof(IsTrackTab))]
    [NotifyPropertyChangedFor(nameof(IsTagsTab))]
    [NotifyPropertyChangedFor(nameof(IsPreviewTab))]
    private int _inspectorTabIndex;

    public bool IsGpsTab => InspectorTabIndex == 0;
    public bool IsFavoritesTab => InspectorTabIndex == 1;
    public bool IsTrackTab => InspectorTabIndex == 2;
    public bool IsTagsTab => InspectorTabIndex == 3;
    public bool IsPreviewTab => InspectorTabIndex == 4;

    public bool IsFilterAll => SelectedFilterMode == "All";
    public bool IsFilterWithGps => SelectedFilterMode == "With GPS";
    public bool IsFilterMissingGps => SelectedFilterMode == "Missing GPS";
    public bool IsFilterModified => SelectedFilterMode == "Modified";

    // ── Status & Execution State ─────────────────────────────────────────
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveChangesCommand))]
    private bool _isSaving;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private double _saveProgress;
    [ObservableProperty] private string _statusMessage = LocalizationService.Instance.Get("Exif.StatusInitial");

    public event EventHandler<IReadOnlyList<(double Latitude, double Longitude)>>? FitBoundsRequested;

    public ExifGpsEditorViewModel(
        IExifToolService exifToolService,
        IDialogService dialogService,
        SettingsViewModel settings,
        FavoriteGpsStore favoriteStore,
        GpsTrackParser trackParser,
        GpsTrackSynchronizer trackSynchronizer,
        Action openSettingsAction)
    {
        _exifToolService = exifToolService;
        _dialogService = dialogService;
        Settings = settings;
        _favoriteStore = favoriteStore;
        _trackParser = trackParser;
        _trackSynchronizer = trackSynchronizer;
        _openSettingsAction = openSettingsAction;

        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SettingsViewModel.IsExifToolConfigured) or nameof(SettingsViewModel.ExifToolPath))
            {
                OnPropertyChanged(nameof(IsExifToolConfigured));
                SaveChangesCommand.NotifyCanExecuteChanged();
            }
        };

        LoadFavoritesFromStore();
        LocalizationService.Instance.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(TargetCountText));
            OnPropertyChanged(nameof(TargetMarkerDisplay));
            if (LoadedTracks.Count == 0) TrackSummaryText = LocalizationService.Instance.Get("Exif.TrackInitial");
            if (TotalCount == 0) StatusMessage = LocalizationService.Instance.Get("Exif.StatusInitial");
        };
    }

    public bool IsExifToolConfigured => Settings.IsExifToolConfigured;
    public bool HasItems => TotalCount > 0;
    public bool HasActiveItem => ActiveItem != null;
    public bool HasSelection => SelectedCount > 0;
    public bool HasModifiedItems => ModifiedCount > 0;
    public bool HasTargetMarker => TargetLatitude.HasValue && TargetLongitude.HasValue;
    public bool HasLoadedTracks => LoadedTracks.Count > 0;
    public bool CanPasteGps => _copiedGps != null;

    public string SaveButtonText => ModifiedCount > 0
        ? LocalizationService.Instance.Format("Exif.SaveBtnCount", ModifiedCount)
        : LocalizationService.Instance.Get("Exif.SaveBtn");

    [RelayCommand]
    private void SelectInspectorTab(string? tab)
    {
        if (int.TryParse(tab, out var idx)) InspectorTabIndex = idx;
    }

    [RelayCommand]
    private void SetFilterMode(string? mode)
    {
        if (!string.IsNullOrWhiteSpace(mode)) SelectedFilterMode = mode;
    }

    public string BuildEquivalentCliCommand()
    {
        var targets = GetTargetItems();
        var filesArg = targets.Count > 0
            ? string.Join(" ", targets.Take(3).Select(i => $"\"{i.FilePath}\""))
            : "\"./photos\"";

        if (LoadedTracks.Count > 0)
        {
            var trackArg = string.Join(" ", LoadedTracks.Select(t => $"--track \"{t.SourceFilePath}\""));
            return $"TidyMemo exif sync-track {filesArg} {trackArg} --tz {SyncTimeZoneOffsetHours.ToString(CultureInfo.InvariantCulture)} --clock-offset {SyncCameraClockOffsetSeconds} --interpolation {SelectedSyncInterpolationMode.ToString().ToLowerInvariant()}";
        }
        if (TryParseEditCoordinates(out var lat, out var lon, out var alt, out var dir))
        {
            var altOpt = alt.HasValue ? $" --alt {alt.Value.ToString("0.##", CultureInfo.InvariantCulture)}" : "";
            var dirOpt = dir.HasValue ? $" --direction {dir.Value.ToString("0.##", CultureInfo.InvariantCulture)}" : "";
            var cityOpt = !string.IsNullOrWhiteSpace(EditCity) ? $" --city \"{EditCity}\"" : "";
            var countryOpt = !string.IsNullOrWhiteSpace(EditCountry) ? $" --country \"{EditCountry}\"" : "";
            return $"TidyMemo exif set-gps {filesArg} --lat {lat.ToString("F6", CultureInfo.InvariantCulture)} --lon {lon.ToString("F6", CultureInfo.InvariantCulture)}{altOpt}{dirOpt}{cityOpt}{countryOpt}";
        }
        return $"TidyMemo exif inspect {filesArg}{(IncludeSubfolders ? " --recursive" : "")}";
    }

    public string TargetCountText
    {
        get
        {
            var targets = GetTargetItems();
            return targets.Count == 0
                ? LocalizationService.Instance.Get("Exif.TargetNone")
                : targets.Count == 1
                    ? LocalizationService.Instance.Format("Exif.TargetSingle", targets[0].FileName)
                    : LocalizationService.Instance.Format("Exif.TargetMulti", targets.Count);
        }
    }

    public string TargetMarkerDisplay => HasTargetMarker
        ? new GpsCoordinate(TargetLatitude!.Value, TargetLongitude!.Value).FormatDecimal()
        : LocalizationService.Instance.Get("Exif.ClickMap");

    public string EditDmsPreview
    {
        get
        {
            if (TryParseEditCoordinates(out var lat, out var lon, out _, out _))
                return new GpsCoordinate(lat, lon).FormatDms();
            return string.Empty;
        }
    }

    // ── Partial Property Handlers ────────────────────────────────────────
    partial void OnSelectedFilterModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterWithGps));
        OnPropertyChanged(nameof(IsFilterMissingGps));
        OnPropertyChanged(nameof(IsFilterModified));
        RebuildFilteredItems();
    }
    partial void OnSearchQueryChanged(string value) => RebuildFilteredItems();
    partial void OnFavoriteSearchQueryChanged(string value) => RebuildFilteredFavorites();
    partial void OnTagSearchQueryChanged(string value) => RebuildFilteredActiveTags();

    partial void OnActiveItemChanged(MediaMetadataItemViewModel? value)
    {
        PopulateInspectorFromItem(value);
        RebuildFilteredActiveTags();
        RefreshMapMarkers();
        OnPropertyChanged(nameof(TargetCountText));

        if (value?.HasGps == true)
        {
            MapCenterLatitude = value.Latitude!.Value;
            MapCenterLongitude = value.Longitude!.Value;
            if (MapZoom < 12) MapZoom = 13;
        }

        _ = LoadActivePreviewBitmapAsync(value);
    }

    // ── File & Folder Loading ────────────────────────────────────────────
    [RelayCommand]
    private async Task AddFolderAsync()
    {
        var folder = await _dialogService.ShowFolderBrowserDialogAsync();
        if (string.IsNullOrWhiteSpace(folder)) return;

        var files = ExifToolService.DiscoverMediaFiles(folder, IncludeSubfolders);
        if (files.Length == 0)
        {
            StatusMessage = "No supported photo or video files were found in the selected folder.";
            return;
        }

        await LoadMediaFilesAsync(files);
    }

    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var files = await _dialogService.ShowFilePickerMultipleAsync(
            "Select photos or videos",
            ExifToolService.AllSupportedFilePatterns);

        if (files.Count == 0) return;
        await LoadMediaFilesAsync(files);
    }

    public async Task LoadMediaFilesAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default)
    {
        var existingPaths = new HashSet<string>(_allItems.Select(i => Path.GetFullPath(i.FilePath)), StringComparer.OrdinalIgnoreCase);
        var newPaths = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p) && ExifToolService.IsSupportedMediaFile(p))
            .Where(p => !existingPaths.Contains(Path.GetFullPath(p)))
            .ToList();

        if (newPaths.Count == 0)
        {
            StatusMessage = "All selected files are already loaded.";
            return;
        }

        IsLoading = true;
        StatusMessage = $"Reading metadata for {newPaths.Count} file(s)...";
        try
        {
            var snapshots = await _exifToolService.ReadMetadataBatchAsync(
                newPaths,
                IsExifToolConfigured ? Settings.ExifToolPath : null,
                cancellationToken);

            foreach (var snapshot in snapshots)
            {
                var item = new MediaMetadataItemViewModel(snapshot);
                item.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MediaMetadataItemViewModel.IsSelected))
                    {
                        UpdateCounts();
                        RefreshMapMarkers();
                    }
                    else if (args.PropertyName == nameof(MediaMetadataItemViewModel.HasUnsavedChanges))
                    {
                        UpdateCounts();
                    }
                };
                _allItems.Add(item);
                _ = item.EnsureThumbnailLoadedAsync();
            }

            RebuildFilteredItems();
            UpdateCounts();
            RefreshMapMarkers();

            if (ActiveItem == null && FilteredItems.Count > 0)
                ActiveItem = FilteredItems[0];

            var geoPoints = _allItems
                .Where(i => i.HasGps)
                .Select(i => (i.Latitude!.Value, i.Longitude!.Value))
                .ToList();
            if (geoPoints.Count > 0)
                FitBoundsRequested?.Invoke(this, geoPoints);

            StatusMessage = $"Loaded {snapshots.Count} file(s). Total: {_allItems.Count} ({GeotaggedCount} with GPS).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error reading metadata: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_allItems.Count == 0) return;
        var paths = _allItems.Select(i => i.FilePath).ToList();
        IsLoading = true;
        StatusMessage = $"Reloading metadata for {paths.Count} file(s)...";
        try
        {
            var snapshots = await _exifToolService.ReadMetadataBatchAsync(
                paths,
                IsExifToolConfigured ? Settings.ExifToolPath : null);
            var byPath = snapshots.ToDictionary(s => Path.GetFullPath(s.FilePath), s => s, StringComparer.OrdinalIgnoreCase);

            foreach (var item in _allItems)
            {
                if (byPath.TryGetValue(Path.GetFullPath(item.FilePath), out var refreshed))
                    item.ApplySavedSnapshot(refreshed);
            }

            PopulateInspectorFromItem(ActiveItem);
            RebuildFilteredItems();
            RebuildFilteredActiveTags();
            UpdateCounts();
            RefreshMapMarkers();
            StatusMessage = $"Reloaded {paths.Count} file(s) from disk.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ClearAll()
    {
        _allItems.Clear();
        FilteredItems.Clear();
        ActiveItem = null;
        ActivePreviewBitmap = null;
        SyncPreviewResults.Clear();
        UpdateCounts();
        RefreshMapMarkers();
        StatusMessage = "Cleared all loaded files.";
    }

    // ── Selection Helpers ────────────────────────────────────────────────
    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in FilteredItems) item.IsSelected = true;
        UpdateCounts();
        RefreshMapMarkers();
    }

    [RelayCommand]
    private void SelectMissingGps()
    {
        foreach (var item in _allItems) item.IsSelected = !item.HasGps;
        UpdateCounts();
        RefreshMapMarkers();
    }

    [RelayCommand]
    private void SelectModified()
    {
        foreach (var item in _allItems) item.IsSelected = item.HasUnsavedChanges;
        UpdateCounts();
        RefreshMapMarkers();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in _allItems) item.IsSelected = false;
        UpdateCounts();
        RefreshMapMarkers();
    }

    // ── Map Interactions (GeoSetter Workflow) ────────────────────────────
    public void HandleMapClicked(double latitude, double longitude)
    {
        TargetLatitude = latitude;
        TargetLongitude = longitude;
        EditLatitudeText = latitude.ToString("F6", CultureInfo.InvariantCulture);
        EditLongitudeText = longitude.ToString("F6", CultureInfo.InvariantCulture);
        StatusMessage = $"Marker set at {new GpsCoordinate(latitude, longitude).FormatDecimal()}. Click 'Assign Marker' to apply.";
    }

    public void HandlePhotoMarkerClicked(string filePath)
    {
        var item = _allItems.FirstOrDefault(i => string.Equals(i.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (item != null)
            ActiveItem = item;
    }

    public void HandleFavoriteMarkerClicked(string favoriteId)
    {
        var fav = Favorites.FirstOrDefault(f => f.Id == favoriteId);
        if (fav == null) return;

        SelectedFavorite = fav;
        TargetLatitude = fav.Latitude;
        TargetLongitude = fav.Longitude;
        EditLatitudeText = fav.Latitude.ToString("F6", CultureInfo.InvariantCulture);
        EditLongitudeText = fav.Longitude.ToString("F6", CultureInfo.InvariantCulture);
        EditAltitudeText = fav.Altitude?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty;
        StatusMessage = $"Selected favorite '{fav.Name}' ({fav.CoordinatesDisplay}).";
    }

    private bool CanAssignMapPosition() => HasTargetMarker;

    [RelayCommand(CanExecute = nameof(CanAssignMapPosition))]
    private void AssignMapPositionToSelected()
    {
        if (!TargetLatitude.HasValue || !TargetLongitude.HasValue) return;
        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one photo or video first.";
            return;
        }

        double? alt = double.TryParse(EditAltitudeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAlt)
            ? parsedAlt : null;

        foreach (var item in targets)
            item.StageGps(TargetLatitude.Value, TargetLongitude.Value, alt);

        AfterStageMutation($"Assigned marker position ({TargetMarkerDisplay}) to {targets.Count} file(s).");
    }

    [RelayCommand]
    private void FitMapToAll()
    {
        var points = new List<(double, double)>();
        points.AddRange(_allItems.Where(i => i.HasGps).Select(i => (i.Latitude!.Value, i.Longitude!.Value)));
        if (ShowTrackOnMap && TrackPoints.Count > 0)
            points.AddRange(TrackPoints.Select(p => (p.Latitude, p.Longitude)));
        if (points.Count == 0 && ShowFavoritesOnMap)
            points.AddRange(Favorites.Select(f => (f.Latitude, f.Longitude)));

        if (points.Count > 0)
            FitBoundsRequested?.Invoke(this, points);
    }

    [RelayCommand]
    private void CenterOnActive()
    {
        if (ActiveItem?.HasGps == true)
        {
            MapCenterLatitude = ActiveItem.Latitude!.Value;
            MapCenterLongitude = ActiveItem.Longitude!.Value;
            MapZoom = Math.Max(MapZoom, 14);
        }
    }

    // ── Manual GPS & Location Commands ───────────────────────────────────
    [RelayCommand]
    private void ParseQuickCoordinates()
    {
        if (!GpsCoordinate.TryParsePair(QuickCoordinateInput, out var lat, out var lon))
        {
            StatusMessage = "Could not parse coordinates. Try '48.8584, 2.2945', DMS, or a Google Maps URL.";
            return;
        }

        EditLatitudeText = lat.ToString("F6", CultureInfo.InvariantCulture);
        EditLongitudeText = lon.ToString("F6", CultureInfo.InvariantCulture);
        TargetLatitude = lat;
        TargetLongitude = lon;
        MapCenterLatitude = lat;
        MapCenterLongitude = lon;
        MapZoom = Math.Max(MapZoom, 13);
        StatusMessage = $"Parsed coordinates: {new GpsCoordinate(lat, lon).FormatDecimal()}";
    }

    [RelayCommand]
    private void ApplyGpsToSelected()
    {
        if (!TryParseEditCoordinates(out var lat, out var lon, out var alt, out var dir))
        {
            StatusMessage = "Enter valid Latitude (-90..90) and Longitude (-180..180) first.";
            return;
        }

        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one photo or video first.";
            return;
        }

        var coord = new GpsCoordinate(lat, lon, alt, dir);
        foreach (var item in targets)
            item.StageGpsExact(coord);

        TargetLatitude = lat;
        TargetLongitude = lon;
        MapCenterLatitude = lat;
        MapCenterLongitude = lon;
        AfterStageMutation($"Staged GPS ({coord.FormatDecimal()}) on {targets.Count} file(s).");
    }

    [RelayCommand]
    private void ApplyLocationToSelected()
    {
        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one photo or video first.";
            return;
        }

        var location = BuildEditLocation();
        foreach (var item in targets)
            item.StageLocation(location);

        AfterStageMutation($"Staged location info on {targets.Count} file(s).");
    }

    [RelayCommand]
    private void ApplyGpsAndLocationToSelected()
    {
        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one photo or video first.";
            return;
        }

        var hasGps = TryParseEditCoordinates(out var lat, out var lon, out var alt, out var dir);
        var location = BuildEditLocation();

        if (!hasGps && location.IsEmpty)
        {
            StatusMessage = "Enter GPS coordinates and/or location fields first.";
            return;
        }

        foreach (var item in targets)
        {
            if (hasGps)
                item.StageGpsExact(new GpsCoordinate(lat, lon, alt, dir));
            if (!location.IsEmpty)
                item.StageLocation(location);
        }

        if (hasGps)
        {
            TargetLatitude = lat;
            TargetLongitude = lon;
        }

        AfterStageMutation($"Staged GPS & location changes on {targets.Count} file(s).");
    }

    private bool CanCopyGps() => ActiveItem?.HasGps == true;

    [RelayCommand(CanExecute = nameof(CanCopyGps))]
    private void CopyGps()
    {
        if (ActiveItem?.CurrentGps is not { } coord) return;
        _copiedGps = coord;
        _copiedLocation = new GpsLocationInfo
        {
            Sublocation = ActiveItem.Sublocation,
            City = ActiveItem.City,
            State = ActiveItem.State,
            Country = ActiveItem.Country,
            CountryCode = ActiveItem.CountryCode
        };
        OnPropertyChanged(nameof(CanPasteGps));
        PasteGpsToSelectedCommand.NotifyCanExecuteChanged();
        StatusMessage = $"Copied GPS ({coord.FormatDecimal()}) from {ActiveItem.FileName}.";
    }

    private bool CanPasteGpsExecute() => _copiedGps != null;

    [RelayCommand(CanExecute = nameof(CanPasteGpsExecute))]
    private void PasteGpsToSelected()
    {
        if (_copiedGps == null) return;
        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one target file.";
            return;
        }

        foreach (var item in targets)
        {
            item.StageGpsExact(_copiedGps);
            if (_copiedLocation != null && !_copiedLocation.IsEmpty)
                item.StageLocation(_copiedLocation);
        }

        AfterStageMutation($"Pasted GPS ({_copiedGps.FormatDecimal()}) to {targets.Count} file(s).");
    }

    [RelayCommand]
    private void RemoveGpsFromSelected()
    {
        var targets = GetTargetItems();
        if (targets.Count == 0) return;

        foreach (var item in targets)
            item.StageClearGps();

        AfterStageMutation($"Staged GPS removal on {targets.Count} file(s).");
    }

    // ── Favorite Locations Commands ──────────────────────────────────────
    [RelayCommand]
    private void SaveCurrentPositionAsFavorite()
    {
        double lat, lon;
        double? alt = null;
        double? dir = null;

        if (TryParseEditCoordinates(out lat, out lon, out alt, out dir))
        {
            // ok
        }
        else if (TargetLatitude.HasValue && TargetLongitude.HasValue)
        {
            lat = TargetLatitude.Value;
            lon = TargetLongitude.Value;
        }
        else if (ActiveItem?.HasGps == true)
        {
            lat = ActiveItem.Latitude!.Value;
            lon = ActiveItem.Longitude!.Value;
            alt = ActiveItem.Altitude;
            dir = ActiveItem.ImageDirection;
        }
        else
        {
            StatusMessage = "Pick a position on the map, enter coordinates, or select a geo-tagged photo first.";
            return;
        }

        var name = string.IsNullOrWhiteSpace(NewFavoriteName)
            ? (!string.IsNullOrWhiteSpace(EditCity) ? EditCity.Trim() : $"Spot {lat:F3}, {lon:F3}")
            : NewFavoriteName.Trim();

        var existing = Favorites.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Category = NewFavoriteCategory.Trim();
            existing.Latitude = lat;
            existing.Longitude = lon;
            existing.Altitude = alt;
            existing.ImageDirection = dir;
            existing.Sublocation = EditSublocation.Trim();
            existing.City = EditCity.Trim();
            existing.State = EditState.Trim();
            existing.Country = EditCountry.Trim();
            existing.CountryCode = EditCountryCode.Trim();
            existing.Notes = NewFavoriteNotes.Trim();
        }
        else
        {
            Favorites.Add(new FavoriteGpsLocation
            {
                Name = name,
                Category = NewFavoriteCategory.Trim(),
                Latitude = lat,
                Longitude = lon,
                Altitude = alt,
                ImageDirection = dir,
                Sublocation = EditSublocation.Trim(),
                City = EditCity.Trim(),
                State = EditState.Trim(),
                Country = EditCountry.Trim(),
                CountryCode = EditCountryCode.Trim(),
                Notes = NewFavoriteNotes.Trim()
            });
        }

        _favoriteStore.Save(Favorites);
        NewFavoriteName = string.Empty;
        NewFavoriteNotes = string.Empty;
        RebuildFilteredFavorites();
        RefreshMapMarkers();
        StatusMessage = $"Saved favorite location '{name}' ({lat:F5}, {lon:F5}).";
    }

    [RelayCommand]
    private void ApplyFavoriteToSelected(FavoriteGpsLocation? favorite)
    {
        var fav = favorite ?? SelectedFavorite;
        if (fav == null) return;

        var targets = GetTargetItems();
        if (targets.Count == 0)
        {
            StatusMessage = "Select at least one photo or video to apply this favorite.";
            return;
        }

        var coord = new GpsCoordinate(fav.Latitude, fav.Longitude, fav.Altitude, fav.ImageDirection);
        var loc = new GpsLocationInfo
        {
            Sublocation = fav.Sublocation,
            City = fav.City,
            State = fav.State,
            Country = fav.Country,
            CountryCode = fav.CountryCode
        };

        foreach (var item in targets)
        {
            item.StageGpsExact(coord);
            if (ApplyFavoriteLocationMetadata && !loc.IsEmpty)
                item.StageLocation(loc);
        }

        TargetLatitude = fav.Latitude;
        TargetLongitude = fav.Longitude;
        MapCenterLatitude = fav.Latitude;
        MapCenterLongitude = fav.Longitude;
        if (MapZoom < 12) MapZoom = 13;

        AfterStageMutation($"Applied favorite '{fav.Name}' to {targets.Count} file(s).");
    }

    [RelayCommand]
    private void ShowFavoriteOnMap(FavoriteGpsLocation? favorite)
    {
        var fav = favorite ?? SelectedFavorite;
        if (fav == null) return;

        SelectedFavorite = fav;
        TargetLatitude = fav.Latitude;
        TargetLongitude = fav.Longitude;
        MapCenterLatitude = fav.Latitude;
        MapCenterLongitude = fav.Longitude;
        MapZoom = Math.Max(MapZoom, 14);
        EditLatitudeText = fav.Latitude.ToString("F6", CultureInfo.InvariantCulture);
        EditLongitudeText = fav.Longitude.ToString("F6", CultureInfo.InvariantCulture);
        EditAltitudeText = fav.Altitude?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty;
        EditSublocation = fav.Sublocation;
        EditCity = fav.City;
        EditState = fav.State;
        EditCountry = fav.Country;
        EditCountryCode = fav.CountryCode;
        StatusMessage = $"Centered map on favorite '{fav.Name}'.";
    }

    [RelayCommand]
    private void DeleteFavorite(FavoriteGpsLocation? favorite)
    {
        var fav = favorite ?? SelectedFavorite;
        if (fav == null) return;

        Favorites.Remove(fav);
        if (SelectedFavorite == fav) SelectedFavorite = null;
        _favoriteStore.Save(Favorites);
        RebuildFilteredFavorites();
        RefreshMapMarkers();
        StatusMessage = $"Deleted favorite '{fav.Name}'.";
    }

    [RelayCommand]
    private async Task ExportFavoritesAsync()
    {
        var path = await _dialogService.ShowSaveFilePickerAsync("Export GPS Favorites", "tidymemo-gps-favorites.json", "json");
        if (string.IsNullOrWhiteSpace(path)) return;

        _favoriteStore.ExportToFile(path, Favorites);
        StatusMessage = $"Exported {Favorites.Count} favorite(s) to {Path.GetFileName(path)}.";
    }

    [RelayCommand]
    private async Task ImportFavoritesAsync()
    {
        var path = await _dialogService.ShowFilePickerAsync("Import GPS Favorites", new[] { "*.json" });
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var imported = _favoriteStore.ImportFromFile(path);
            var added = 0;
            foreach (var fav in imported)
            {
                if (Favorites.All(existing => !string.Equals(existing.Name, fav.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Favorites.Add(fav);
                    added++;
                }
            }

            _favoriteStore.Save(Favorites);
            RebuildFilteredFavorites();
            RefreshMapMarkers();
            StatusMessage = $"Imported {added} new favorite location(s).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Import failed: {ex.Message}";
        }
    }

    // ── GPS Track Synchronization Commands ───────────────────────────────
    [RelayCommand]
    private async Task LoadTrackFilesAsync()
    {
        var files = await _dialogService.ShowFilePickerMultipleAsync(
            "Select GPS track files (GPX, KML, NMEA)",
            GpsTrackParser.SupportedPatterns);

        if (files.Count == 0) return;
        LoadTrackFilesFromPaths(files);
    }

    public void LoadTrackFilesFromPaths(IEnumerable<string> filePaths)
    {
        var addedPoints = 0;
        var loadedCount = 0;
        foreach (var path in filePaths)
        {
            try
            {
                var track = _trackParser.ParseFile(path);
                if (track.Points.Count == 0) continue;
                LoadedTracks.Add(track);
                addedPoints += track.Points.Count;
                loadedCount++;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Failed to parse '{Path.GetFileName(path)}': {ex.Message}";
            }
        }

        RefreshTrackState();
        if (loadedCount > 0)
        {
            StatusMessage = $"Loaded {loadedCount} GPS track(s) ({addedPoints} trackpoints).";
            PreviewTrackSync();
            if (TrackPoints.Count > 0)
                FitBoundsRequested?.Invoke(this, TrackPoints.Select(p => (p.Latitude, p.Longitude)).ToList());
        }
    }

    [RelayCommand]
    private void ClearTracks()
    {
        LoadedTracks.Clear();
        SyncPreviewResults.Clear();
        SyncPreviewSummary = string.Empty;
        RefreshTrackState();
        StatusMessage = "Cleared loaded GPS tracks.";
    }

    [RelayCommand]
    public void PreviewTrackSync()
    {
        SyncPreviewResults.Clear();
        if (LoadedTracks.Count == 0)
        {
            SyncPreviewSummary = "Load at least one GPS track file (.gpx, .kml, .nmea) first.";
            return;
        }

        var scopeItems = SyncSelectedFilesOnly ? GetTargetItems() : _allItems;
        if (scopeItems.Count == 0)
        {
            SyncPreviewSummary = "No files in sync scope.";
            return;
        }

        var candidates = scopeItems.Select(i => new SyncMediaCandidate(
            i.FilePath,
            i.FileName,
            i.DateTaken,
            i.DateTakenUtcOffset,
            i.DateTakenIsUtc,
            i.HasGps)).ToList();

        var options = BuildSyncOptions();
        var results = _trackSynchronizer.Match(candidates, LoadedTracks, options);
        foreach (var r in results)
            SyncPreviewResults.Add(r);

        var matched = results.Count(r => r.IsMatched);
        var outOfRange = results.Count(r => r.Status == GpsSyncMatchStatus.OutOfRange);
        var noDate = results.Count(r => r.Status == GpsSyncMatchStatus.NoCaptureDate);
        var skipped = results.Count(r => r.Status == GpsSyncMatchStatus.SkippedExistingGps);

        SyncPreviewSummary = $"Preview: {matched}/{results.Count} matched ({outOfRange} out of range, {noDate} no date, {skipped} skipped).";
    }

    [RelayCommand]
    private void ApplyTrackSync()
    {
        if (SyncPreviewResults.Count == 0)
            PreviewTrackSync();

        var byPath = _allItems.ToDictionary(i => i.FilePath, i => i, StringComparer.OrdinalIgnoreCase);
        var applied = 0;

        foreach (var match in SyncPreviewResults.Where(r => r.IsMatched && r.Coordinate != null))
        {
            if (byPath.TryGetValue(match.FilePath, out var item))
            {
                item.StageGpsExact(match.Coordinate!);
                applied++;
            }
        }

        if (applied > 0)
            AfterStageMutation($"Synchronized GPS from track(s) onto {applied} file(s). Review on map and click Save Changes.");
        else
            StatusMessage = "No files matched the loaded GPS track(s). Check camera time zone or max time gap.";
    }

    // ── EXIF / Date / Descriptive / Custom Tags Commands ─────────────────
    [RelayCommand]
    private void ApplyDateTakenToSelected()
    {
        if (!DateTime.TryParseExact(EditDateTakenText.Trim(),
                new[] { "yyyy-MM-dd HH:mm:ss", "yyyy:MM:dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss" },
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var dt))
        {
            StatusMessage = "Enter date as YYYY-MM-DD HH:mm:ss.";
            return;
        }

        var targets = GetTargetItems();
        if (targets.Count == 0) return;

        foreach (var item in targets)
            item.StageDateTaken(dt);

        AfterStageMutation($"Staged capture date ({dt:yyyy-MM-dd HH:mm:ss}) on {targets.Count} file(s).");
    }

    [RelayCommand]
    private void ApplyTimeShiftToSelected()
    {
        var delta = new TimeSpan(TimeShiftHours, TimeShiftMinutes, TimeShiftSeconds);
        if (delta == TimeSpan.Zero)
        {
            StatusMessage = "Set a non-zero hours/minutes/seconds shift first.";
            return;
        }

        var targets = GetTargetItems();
        var updated = 0;
        foreach (var item in targets)
        {
            if (item.DateTaken.HasValue)
            {
                item.StageShiftDateTaken(delta);
                updated++;
            }
        }

        AfterStageMutation($"Shifted capture date by {delta} on {updated} file(s).");
    }

    [RelayCommand]
    private void ApplyDescriptiveToSelected()
    {
        var targets = GetTargetItems();
        if (targets.Count == 0) return;

        foreach (var item in targets)
        {
            item.StageDescriptive(EditTitle, EditDescription, EditArtist, EditCopyright, EditKeywords, EditRating);
        }

        AfterStageMutation($"Staged EXIF/XMP descriptive metadata on {targets.Count} file(s).");
    }

    [RelayCommand]
    private void AddCustomTagToSelected()
    {
        if (string.IsNullOrWhiteSpace(CustomTagName))
        {
            StatusMessage = "Enter an ExifTool tag name (e.g. XMP:CreatorTool or EXIF:UserComment).";
            return;
        }

        var targets = GetTargetItems();
        if (targets.Count == 0) return;

        foreach (var item in targets)
            item.StageCustomTag(CustomTagName.Trim(), CustomTagValue);

        AfterStageMutation($"Staged custom tag '{CustomTagName.Trim()}={CustomTagValue}' on {targets.Count} file(s).");
    }

    // ── Save / Revert Commands ───────────────────────────────────────────
    private bool CanSaveChanges() => !IsSaving && ModifiedCount > 0 && IsExifToolConfigured;

    [RelayCommand(CanExecute = nameof(CanSaveChanges))]
    private async Task SaveChangesAsync()
    {
        var dirtyItems = _allItems.Where(i => i.HasUnsavedChanges).ToList();
        if (dirtyItems.Count == 0) return;

        IsSaving = true;
        SaveProgress = 0;
        StatusMessage = $"Writing metadata to {dirtyItems.Count} file(s) via ExifTool...";

        try
        {
            var requests = dirtyItems.Select(i => i.BuildWriteRequest()).ToList();
            var options = new ExifToolWriteOptions
            {
                CreateBackups = Settings.ExifToolCreateBackups,
                PreserveFileModifyDate = Settings.ExifToolPreserveModifyDate
            };

            var progress = new Progress<(int Completed, int Total, string CurrentFile)>(p =>
            {
                SaveProgress = p.Total > 0 ? (double)p.Completed / p.Total * 100.0 : 0;
                StatusMessage = $"Saving {p.Completed}/{p.Total}: {p.CurrentFile}";
            });

            var results = await _exifToolService.WriteMetadataBatchAsync(
                requests,
                Settings.ExifToolPath,
                options,
                progress);

            var succeededPaths = new List<string>();
            var failedMessages = new List<string>();
            var byPath = dirtyItems.ToDictionary(i => i.FilePath, i => i, StringComparer.OrdinalIgnoreCase);

            foreach (var res in results)
            {
                if (byPath.TryGetValue(res.FilePath, out var item))
                    item.LastWriteStatus = res.Message;

                if (res.Success)
                    succeededPaths.Add(res.FilePath);
                else
                    failedMessages.Add($"{Path.GetFileName(res.FilePath)}: {res.Message}");
            }

            if (succeededPaths.Count > 0)
            {
                var refreshed = await _exifToolService.ReadMetadataBatchAsync(succeededPaths, Settings.ExifToolPath);
                var refreshedMap = refreshed.ToDictionary(s => Path.GetFullPath(s.FilePath), s => s, StringComparer.OrdinalIgnoreCase);

                foreach (var path in succeededPaths)
                {
                    if (byPath.TryGetValue(path, out var item) &&
                        refreshedMap.TryGetValue(Path.GetFullPath(path), out var snap))
                    {
                        item.ApplySavedSnapshot(snap);
                    }
                }
            }

            PopulateInspectorFromItem(ActiveItem);
            RebuildFilteredItems();
            RebuildFilteredActiveTags();
            UpdateCounts();
            RefreshMapMarkers();

            StatusMessage = failedMessages.Count == 0
                ? $"Saved metadata to {succeededPaths.Count} file(s) successfully."
                : $"Saved {succeededPaths.Count} file(s), {failedMessages.Count} failed: {failedMessages[0]}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void RevertSelected()
    {
        var targets = GetTargetItems().Where(i => i.HasUnsavedChanges).ToList();
        if (targets.Count == 0) return;

        foreach (var item in targets)
            item.Revert();

        PopulateInspectorFromItem(ActiveItem);
        AfterStageMutation($"Reverted unsaved changes on {targets.Count} file(s).");
    }

    private bool CanDiscardAll() => ModifiedCount > 0;

    [RelayCommand(CanExecute = nameof(CanDiscardAll))]
    private void DiscardAllChanges()
    {
        foreach (var item in _allItems.Where(i => i.HasUnsavedChanges))
            item.Revert();

        PopulateInspectorFromItem(ActiveItem);
        AfterStageMutation("Discarded all unsaved metadata changes.");
    }

    [RelayCommand]
    private void OpenExifToolSettings() => _openSettingsAction();

    // ── Internal Helpers ─────────────────────────────────────────────────
    private List<MediaMetadataItemViewModel> GetTargetItems()
    {
        var checkedItems = _allItems.Where(i => i.IsSelected).ToList();
        if (checkedItems.Count > 0)
            return checkedItems;
        return ActiveItem != null ? new List<MediaMetadataItemViewModel> { ActiveItem } : new List<MediaMetadataItemViewModel>();
    }

    private void AfterStageMutation(string message)
    {
        PopulateInspectorFromItem(ActiveItem);
        RebuildFilteredItems();
        UpdateCounts();
        RefreshMapMarkers();
        StatusMessage = message;
    }

    private void PopulateInspectorFromItem(MediaMetadataItemViewModel? item)
    {
        if (item == null) return;

        EditLatitudeText = item.Latitude?.ToString("F6", CultureInfo.InvariantCulture) ?? string.Empty;
        EditLongitudeText = item.Longitude?.ToString("F6", CultureInfo.InvariantCulture) ?? string.Empty;
        EditAltitudeText = item.Altitude?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty;
        EditDirectionText = item.ImageDirection?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty;
        EditSublocation = item.Sublocation;
        EditCity = item.City;
        EditState = item.State;
        EditCountry = item.Country;
        EditCountryCode = item.CountryCode;
        EditDateTakenText = item.DateTaken?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;
        EditTitle = item.Title;
        EditDescription = item.Description;
        EditArtist = item.Artist;
        EditCopyright = item.Copyright;
        EditKeywords = item.Keywords;
        EditRating = item.Rating ?? 0;
        CopyGpsCommand.NotifyCanExecuteChanged();
    }

    private bool TryParseEditCoordinates(out double lat, out double lon, out double? alt, out double? dir)
    {
        lat = 0;
        lon = 0;
        alt = null;
        dir = null;

        if (!double.TryParse(EditLatitudeText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
            !double.TryParse(EditLongitudeText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
        {
            return false;
        }

        if (lat < -90 || lat > 90 || lon < -180 || lon > 180)
            return false;

        if (double.TryParse(EditAltitudeText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAlt))
            alt = parsedAlt;

        if (double.TryParse(EditDirectionText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDir))
            dir = parsedDir;

        return true;
    }

    private GpsLocationInfo BuildEditLocation() => new()
    {
        Sublocation = EditSublocation.Trim(),
        City = EditCity.Trim(),
        State = EditState.Trim(),
        Country = EditCountry.Trim(),
        CountryCode = EditCountryCode.Trim()
    };

    private GpsSyncOptions BuildSyncOptions() => new()
    {
        TimeZoneOffsetMinutes = (int)Math.Round(SyncTimeZoneOffsetHours * 60),
        UsePhotoOffsetWhenAvailable = SyncUsePhotoOffsetWhenAvailable,
        CameraClockOffsetSeconds = SyncCameraClockOffsetSeconds,
        InterpolationMode = SelectedSyncInterpolationMode,
        MaxTimeGapSeconds = Math.Max(1, SyncMaxTimeGapMinutes) * 60,
        IgnoreMaxTimeGap = SyncIgnoreMaxTimeGap,
        OnlyFilesWithoutGps = SyncOnlyFilesWithoutGps,
        ApplyToSelectedOnly = SyncSelectedFilesOnly
    };

    private void RebuildFilteredItems()
    {
        var query = SearchQuery.Trim();
        var filtered = _allItems.Where(item =>
        {
            var modeOk = SelectedFilterMode switch
            {
                "With GPS" => item.HasGps,
                "Missing GPS" => !item.HasGps,
                "Modified" => item.HasUnsavedChanges,
                _ => true
            };
            if (!modeOk) return false;
            if (string.IsNullOrEmpty(query)) return true;

            return item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   item.City.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   item.Country.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   item.CameraSummary.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        FilteredItems.Clear();
        foreach (var item in filtered)
            FilteredItems.Add(item);
    }

    private void RebuildFilteredFavorites()
    {
        var query = FavoriteSearchQuery.Trim();
        var matches = Favorites
            .Where(f => string.IsNullOrEmpty(query) ||
                        f.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        f.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        f.City.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        f.Country.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        FilteredFavorites.Clear();
        foreach (var fav in matches)
            FilteredFavorites.Add(fav);
    }

    private void RebuildFilteredActiveTags()
    {
        FilteredActiveTags.Clear();
        if (ActiveItem == null) return;

        var query = TagSearchQuery.Trim();
        foreach (var tag in ActiveItem.AllTags)
        {
            if (string.IsNullOrEmpty(query) ||
                tag.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                tag.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                tag.Value.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredActiveTags.Add(tag);
            }
        }
    }

    private void UpdateCounts()
    {
        TotalCount = _allItems.Count;
        GeotaggedCount = _allItems.Count(i => i.HasGps);
        MissingGpsCount = _allItems.Count(i => !i.HasGps);
        ModifiedCount = _allItems.Count(i => i.HasUnsavedChanges);
        SelectedCount = _allItems.Count(i => i.IsSelected);
        OnPropertyChanged(nameof(TargetCountText));
    }

    private void RefreshMapMarkers()
    {
        PhotoMarkers = _allItems
            .Where(i => i.HasGps)
            .Select(i => new MapPhotoMarker(
                i.FilePath,
                i.FileName,
                i.Latitude!.Value,
                i.Longitude!.Value,
                i == ActiveItem || i.IsSelected,
                i.HasUnsavedChanges,
                i.IsVideo))
            .ToList();

        FavoriteMarkers = Favorites
            .Select(f => new MapFavoriteMarker(f.Id, f.Name, f.Latitude, f.Longitude))
            .ToList();
    }

    private void RefreshTrackState()
    {
        var points = LoadedTracks
            .SelectMany(t => t.Points)
            .OrderBy(p => p.TimestampUtc)
            .ToList();

        TrackPoints = points;
        OnPropertyChanged(nameof(HasLoadedTracks));

        if (LoadedTracks.Count == 0)
        {
            TrackSummaryText = "No GPS track loaded. Load a .gpx, .kml or .nmea file to synchronize.";
            return;
        }

        var totalKm = LoadedTracks.Sum(t => t.TotalDistanceKm);
        var start = points.FirstOrDefault()?.TimestampUtc;
        var end = points.LastOrDefault()?.TimestampUtc;
        TrackSummaryText = $"{LoadedTracks.Count} track(s) · {points.Count} pts · {totalKm:F1} km · UTC {start:yyyy-MM-dd HH:mm} → {end:HH:mm}";
    }

    private void LoadFavoritesFromStore()
    {
        Favorites.Clear();
        foreach (var fav in _favoriteStore.Load())
            Favorites.Add(fav);
        RebuildFilteredFavorites();
        RefreshMapMarkers();
    }

    private async Task LoadActivePreviewBitmapAsync(MediaMetadataItemViewModel? item)
    {
        if (item == null || item.IsVideo)
        {
            ActivePreviewBitmap = null;
            return;
        }

        var ext = Path.GetExtension(item.FilePath).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif"))
        {
            ActivePreviewBitmap = null;
            return;
        }

        try
        {
            var path = item.FilePath;
            var bmp = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, 640);
            });
            if (ActiveItem == item)
                ActivePreviewBitmap = bmp;
        }
        catch
        {
            if (ActiveItem == item)
                ActivePreviewBitmap = null;
        }
    }
}
