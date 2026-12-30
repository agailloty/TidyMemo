using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TidyMemo.Models;

namespace TidyMemo.ViewModels;

public partial class MediaMetadataItemViewModel : ViewModelBase
{
    private MediaMetadataSnapshot _original;
    private bool _gpsDirty;
    private bool _gpsCleared;
    private bool _locationDirty;
    private bool _dateDirty;
    private bool _descriptiveDirty;
    private bool _thumbnailLoadAttempted;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGps))]
    [NotifyPropertyChangedFor(nameof(CoordinatesDisplay))]
    [NotifyPropertyChangedFor(nameof(CoordinatesOpacity))]
    [NotifyPropertyChangedFor(nameof(AltitudeDisplay))]
    private double? _latitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGps))]
    [NotifyPropertyChangedFor(nameof(CoordinatesDisplay))]
    [NotifyPropertyChangedFor(nameof(CoordinatesOpacity))]
    private double? _longitude;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AltitudeDisplay))]
    private double? _altitude;

    [ObservableProperty]
    private double? _imageDirection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _sublocation = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _city = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _state = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationSummary))]
    private string _country = string.Empty;

    [ObservableProperty]
    private string _countryCode = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DateTakenDisplay))]
    private DateTime? _dateTaken;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _artist = string.Empty;

    [ObservableProperty]
    private string _copyright = string.Empty;

    [ObservableProperty]
    private string _keywords = string.Empty;

    [ObservableProperty]
    private int? _rating;

    [ObservableProperty]
    private bool _hasUnsavedChanges;

    [ObservableProperty]
    private string _lastWriteStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPhotoPlaceholder))]
    private Bitmap? _thumbnail;

    public ObservableCollection<CustomTagEdit> PendingCustomTags { get; } = new();

    public MediaMetadataItemViewModel(MediaMetadataSnapshot snapshot)
    {
        _original = snapshot;
        LoadFromSnapshot(snapshot);
    }

    public MediaMetadataSnapshot Original => _original;
    public string FilePath => _original.FilePath;
    public string FileName => Path.GetFileName(_original.FilePath);
    public string FolderName => Path.GetFileName(Path.GetDirectoryName(_original.FilePath) ?? string.Empty);
    public MediaKind MediaKind => _original.MediaKind;
    public bool IsVideo => MediaKind == MediaKind.Video;
    public bool IsPhoto => MediaKind == MediaKind.Photo;
    public bool ShowPhotoPlaceholder => IsPhoto && Thumbnail == null;
    public double CoordinatesOpacity => HasGps ? 1.0 : 0.45;
    public string MediaBadge => IsVideo ? "VIDEO" : "PHOTO";
    public string CameraSummary => string.Join(" ", new[] { _original.CameraMake, _original.CameraModel }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
    public string LensModel => _original.LensModel;
    public string ExposureSummary => _original.ExposureSummary;
    public string Dimensions => _original.Dimensions;
    public TimeSpan? DateTakenUtcOffset => _original.DateTakenUtcOffset;
    public bool DateTakenIsUtc => _original.DateTakenIsUtc;
    public IReadOnlyList<ExifTagEntry> AllTags => _original.AllTags;

    public bool HasGps => Latitude.HasValue && Longitude.HasValue;

    public string CoordinatesDisplay => HasGps
        ? string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", Latitude!.Value, Longitude!.Value)
        : "No GPS";

    public string AltitudeDisplay => Altitude.HasValue
        ? string.Format(CultureInfo.InvariantCulture, "{0:F0} m", Altitude.Value)
        : "—";

    public string LocationSummary => new GpsLocationInfo
    {
        Sublocation = Sublocation,
        City = City,
        State = State,
        Country = Country,
        CountryCode = CountryCode
    }.FormatSummary();

    public string DateTakenDisplay => DateTaken.HasValue
        ? DateTaken.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : "—";

    public string FileSizeDisplay
    {
        get
        {
            var bytes = _original.FileSizeBytes;
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F2} MB";
        }
    }

    public GpsCoordinate? CurrentGps => HasGps
        ? new GpsCoordinate(Latitude!.Value, Longitude!.Value, Altitude, ImageDirection)
        : null;

    public void StageGps(double latitude, double longitude, double? altitude = null, double? direction = null)
    {
        Latitude = latitude;
        Longitude = longitude;
        if (altitude.HasValue)
            Altitude = altitude;
        if (direction.HasValue)
            ImageDirection = direction;

        _gpsDirty = true;
        _gpsCleared = false;
        RecalculateDirty();
    }

    public void StageGpsExact(GpsCoordinate coordinate)
    {
        Latitude = coordinate.Latitude;
        Longitude = coordinate.Longitude;
        Altitude = coordinate.Altitude;
        ImageDirection = coordinate.ImageDirection;
        _gpsDirty = true;
        _gpsCleared = false;
        RecalculateDirty();
    }

    public void StageClearGps()
    {
        Latitude = null;
        Longitude = null;
        Altitude = null;
        ImageDirection = null;
        _gpsDirty = false;
        _gpsCleared = true;
        RecalculateDirty();
    }

    public void StageLocation(GpsLocationInfo location)
    {
        Sublocation = location.Sublocation;
        City = location.City;
        State = location.State;
        Country = location.Country;
        CountryCode = location.CountryCode;
        _locationDirty = true;
        RecalculateDirty();
    }

    public void StageDateTaken(DateTime dateTaken)
    {
        DateTaken = dateTaken;
        _dateDirty = true;
        RecalculateDirty();
    }

    public void StageShiftDateTaken(TimeSpan delta)
    {
        if (!DateTaken.HasValue) return;
        DateTaken = DateTaken.Value.Add(delta);
        _dateDirty = true;
        RecalculateDirty();
    }

    public void StageDescriptive(string? title, string? description, string? artist, string? copyright, string? keywords, int? rating)
    {
        if (title != null) Title = title;
        if (description != null) Description = description;
        if (artist != null) Artist = artist;
        if (copyright != null) Copyright = copyright;
        if (keywords != null) Keywords = keywords;
        if (rating.HasValue) Rating = rating;
        _descriptiveDirty = true;
        RecalculateDirty();
    }

    public void StageCustomTag(string tagName, string value)
    {
        var existing = PendingCustomTags.FirstOrDefault(t => string.Equals(t.TagName, tagName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            existing.Value = value;
        else
            PendingCustomTags.Add(new CustomTagEdit { TagName = tagName, Value = value });
        RecalculateDirty();
    }

    public void Revert()
    {
        LoadFromSnapshot(_original);
    }

    public void ApplySavedSnapshot(MediaMetadataSnapshot refreshed)
    {
        _original = refreshed;
        LoadFromSnapshot(refreshed);
        OnPropertyChanged(nameof(AllTags));
        OnPropertyChanged(nameof(CameraSummary));
        OnPropertyChanged(nameof(Dimensions));
        OnPropertyChanged(nameof(ExposureSummary));
    }

    public MediaMetadataWriteRequest BuildWriteRequest() => new()
    {
        FilePath = FilePath,
        MediaKind = MediaKind,
        UpdateGps = _gpsDirty && HasGps,
        ClearGps = _gpsCleared,
        Gps = CurrentGps,
        UpdateLocation = _locationDirty,
        Location = new GpsLocationInfo
        {
            Sublocation = Sublocation,
            City = City,
            State = State,
            Country = Country,
            CountryCode = CountryCode
        },
        UpdateDateTaken = _dateDirty && DateTaken.HasValue,
        DateTaken = DateTaken,
        UpdateDescriptive = _descriptiveDirty,
        Title = Title,
        Description = Description,
        Artist = Artist,
        Copyright = Copyright,
        Keywords = Keywords,
        Rating = Rating,
        CustomTags = PendingCustomTags.ToList()
    };

    public async Task EnsureThumbnailLoadedAsync()
    {
        if (_thumbnailLoadAttempted || IsVideo)
            return;
        _thumbnailLoadAttempted = true;

        var ext = Path.GetExtension(FilePath).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif"))
            return;

        try
        {
            var bmp = await Task.Run(() =>
            {
                using var stream = File.OpenRead(FilePath);
                return Bitmap.DecodeToWidth(stream, 96);
            });
            Thumbnail = bmp;
        }
        catch
        {
            // Ignore unsupported/corrupt thumbnail formats
        }
    }

    private void LoadFromSnapshot(MediaMetadataSnapshot snapshot)
    {
        Latitude = snapshot.Gps?.Latitude;
        Longitude = snapshot.Gps?.Longitude;
        Altitude = snapshot.Gps?.Altitude;
        ImageDirection = snapshot.Gps?.ImageDirection;

        Sublocation = snapshot.Location.Sublocation;
        City = snapshot.Location.City;
        State = snapshot.Location.State;
        Country = snapshot.Location.Country;
        CountryCode = snapshot.Location.CountryCode;

        DateTaken = snapshot.DateTaken;
        Title = snapshot.Title;
        Description = snapshot.Description;
        Artist = snapshot.Artist;
        Copyright = snapshot.Copyright;
        Keywords = snapshot.Keywords;
        Rating = snapshot.Rating;

        PendingCustomTags.Clear();
        _gpsDirty = false;
        _gpsCleared = false;
        _locationDirty = false;
        _dateDirty = false;
        _descriptiveDirty = false;
        HasUnsavedChanges = false;
    }

    private void RecalculateDirty()
    {
        HasUnsavedChanges = _gpsDirty || _gpsCleared || _locationDirty || _dateDirty || _descriptiveDirty || PendingCustomTags.Count > 0;
    }
}
