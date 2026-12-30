using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TidyMemo.Models;

public enum MediaKind
{
    Photo,
    Video
}

public enum GpsInterpolationMode
{
    Linear,
    Nearest
}

public enum GpsSyncMatchStatus
{
    Interpolated,
    Nearest,
    OutOfRange,
    NoCaptureDate,
    SkippedExistingGps
}

public sealed record GpsCoordinate(
    double Latitude,
    double Longitude,
    double? Altitude = null,
    double? ImageDirection = null,
    string Datum = "WGS-84")
{
    public bool IsValid =>
        !double.IsNaN(Latitude) && !double.IsInfinity(Latitude) && Latitude >= -90 && Latitude <= 90 &&
        !double.IsNaN(Longitude) && !double.IsInfinity(Longitude) && Longitude >= -180 && Longitude <= 180;

    public string FormatDecimal() =>
        string.Format(CultureInfo.InvariantCulture, "{0:F6}, {1:F6}", Latitude, Longitude);

    public string FormatDms() =>
        $"{FormatDmsSingle(Latitude, 'N', 'S')}, {FormatDmsSingle(Longitude, 'E', 'W')}";

    public static string FormatDmsSingle(double value, char positiveHemisphere, char negativeHemisphere)
    {
        var hemisphere = value >= 0 ? positiveHemisphere : negativeHemisphere;
        var abs = Math.Abs(value);
        var degrees = (int)Math.Floor(abs);
        var minutesFull = (abs - degrees) * 60.0;
        var minutes = (int)Math.Floor(minutesFull);
        var seconds = (minutesFull - minutes) * 60.0;
        if (seconds >= 59.95)
        {
            seconds = 0;
            minutes++;
            if (minutes >= 60)
            {
                minutes = 0;
                degrees++;
            }
        }

        return string.Format(CultureInfo.InvariantCulture, "{0}° {1:00}' {2:00.0}\" {3}", degrees, minutes, seconds, hemisphere);
    }

    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthRadiusMeters = 6371000.0;
        var dLat = DegreesToRadians(lat2 - lat1);
        var dLon = DegreesToRadians(lon2 - lon1);
        var rLat1 = DegreesToRadians(lat1);
        var rLat2 = DegreesToRadians(lat2);

        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(rLat1) * Math.Cos(rLat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0, 1 - a)));
        return EarthRadiusMeters * c;
    }

    private static double DegreesToRadians(double deg) => deg * Math.PI / 180.0;

    private static readonly Regex GoogleMapsAtRegex = new(
        @"@(?<lat>-?\d+(?:\.\d+)?),(?<lon>-?\d+(?:\.\d+)?)",
        RegexOptions.Compiled);

    private static readonly Regex GoogleMapsQueryRegex = new(
        @"[?&](?:q|ll|destination)=(?<lat>-?\d+(?:\.\d+)?),(?<lon>-?\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DmsPairRegex = new(
        @"^\s*(?<h1p>[NSEW])?\s*(?<d1>-?\d+(?:\.\d+)?)\s*[°d\s]\s*(?<m1>\d+(?:\.\d+)?)?\s*(?:['′m\s]\s*(?<s1>\d+(?:\.\d+)?)?\s*(?:[""″s])?)?\s*(?<h1s>[NSEW])?\s*[,;/\s]+\s*(?<h2p>[NSEW])?\s*(?<d2>-?\d+(?:\.\d+)?)\s*[°d\s]\s*(?<m2>\d+(?:\.\d+)?)?\s*(?:['′m\s]\s*(?<s2>\d+(?:\.\d+)?)?\s*(?:[""″s])?)?\s*(?<h2s>[NSEW])?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DecimalPairRegex = new(
        @"^\s*(?<h1p>[NS])?\s*(?<lat>[+-]?\d+(?:[.,]\d+)?)\s*°?\s*(?<h1s>[NS])?\s*[,;\s/]+\s*(?<h2p>[EW])?\s*(?<lon>[+-]?\d+(?:[.,]\d+)?)\s*°?\s*(?<h2s>[EW])?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryParsePair(string? input, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();

        // 1. Google Maps URL (@lat,lon or ?q=lat,lon)
        var gmAt = GoogleMapsAtRegex.Match(trimmed);
        if (gmAt.Success &&
            TryParseDouble(gmAt.Groups["lat"].Value, out latitude) &&
            TryParseDouble(gmAt.Groups["lon"].Value, out longitude) &&
            IsInRange(latitude, longitude))
        {
            return true;
        }

        var gmQ = GoogleMapsQueryRegex.Match(trimmed);
        if (gmQ.Success &&
            TryParseDouble(gmQ.Groups["lat"].Value, out latitude) &&
            TryParseDouble(gmQ.Groups["lon"].Value, out longitude) &&
            IsInRange(latitude, longitude))
        {
            return true;
        }

        // 2. Simple decimal pair (optionally with N/S/E/W)
        var dec = DecimalPairRegex.Match(trimmed);
        if (dec.Success)
        {
            var rawLat = dec.Groups["lat"].Value;
            var rawLon = dec.Groups["lon"].Value;
            // Handle French comma decimal ONLY when separated by semicolon or whitespace (not single comma between lat,lon)
            if (trimmed.Contains(';') || (!rawLat.Contains(',') && !rawLon.Contains(',')))
            {
                rawLat = rawLat.Replace(',', '.');
                rawLon = rawLon.Replace(',', '.');
            }

            if (TryParseDouble(rawLat, out var lat) && TryParseDouble(rawLon, out var lon))
            {
                var h1 = (dec.Groups["h1p"].Value + dec.Groups["h1s"].Value).ToUpperInvariant();
                var h2 = (dec.Groups["h2p"].Value + dec.Groups["h2s"].Value).ToUpperInvariant();
                if (h1 == "S") lat = -Math.Abs(lat);
                if (h1 == "N") lat = Math.Abs(lat);
                if (h2 == "W") lon = -Math.Abs(lon);
                if (h2 == "E") lon = Math.Abs(lon);

                if (IsInRange(lat, lon))
                {
                    latitude = lat;
                    longitude = lon;
                    return true;
                }
            }
        }

        // 3. DMS pair (e.g. 48°51'30.1"N 2°17'40.1"E)
        var dms = DmsPairRegex.Match(trimmed);
        if (dms.Success &&
            TryParseDouble(dms.Groups["d1"].Value, out var d1) &&
            TryParseDouble(dms.Groups["d2"].Value, out var d2))
        {
            TryParseDouble(dms.Groups["m1"].Value, out var m1);
            TryParseDouble(dms.Groups["s1"].Value, out var s1);
            TryParseDouble(dms.Groups["m2"].Value, out var m2);
            TryParseDouble(dms.Groups["s2"].Value, out var s2);

            var v1 = (d1 < 0 ? -1 : 1) * (Math.Abs(d1) + m1 / 60.0 + s1 / 3600.0);
            var v2 = (d2 < 0 ? -1 : 1) * (Math.Abs(d2) + m2 / 60.0 + s2 / 3600.0);

            var h1 = (dms.Groups["h1p"].Value + dms.Groups["h1s"].Value).ToUpperInvariant();
            var h2 = (dms.Groups["h2p"].Value + dms.Groups["h2s"].Value).ToUpperInvariant();

            if (h1 is "S" or "W") v1 = -Math.Abs(v1);
            else if (h1 is "N" or "E") v1 = Math.Abs(v1);

            if (h2 is "S" or "W") v2 = -Math.Abs(v2);
            else if (h2 is "N" or "E") v2 = Math.Abs(v2);

            // Swap if user entered E/W first and N/S second
            if (h1 is "E" or "W" && h2 is "N" or "S")
                (v1, v2) = (v2, v1);

            if (IsInRange(v1, v2))
            {
                latitude = v1;
                longitude = v2;
                return true;
            }
        }

        return false;
    }

    private static bool TryParseDouble(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool IsInRange(double lat, double lon) =>
        lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;
}

public sealed class GpsLocationInfo
{
    public string Sublocation { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Sublocation) &&
        string.IsNullOrWhiteSpace(City) &&
        string.IsNullOrWhiteSpace(State) &&
        string.IsNullOrWhiteSpace(Country) &&
        string.IsNullOrWhiteSpace(CountryCode);

    public string FormatSummary()
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(Sublocation)) parts.Add(Sublocation.Trim());
        if (!string.IsNullOrWhiteSpace(City)) parts.Add(City.Trim());
        if (!string.IsNullOrWhiteSpace(Country)) parts.Add(Country.Trim());
        else if (!string.IsNullOrWhiteSpace(State)) parts.Add(State.Trim());
        return string.Join(", ", parts);
    }

    public GpsLocationInfo Clone() => new()
    {
        Sublocation = Sublocation,
        City = City,
        State = State,
        Country = Country,
        CountryCode = CountryCode
    };
}

public sealed class FavoriteGpsLocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Altitude { get; set; }
    public double? ImageDirection { get; set; }
    public string Sublocation { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string CoordinatesDisplay =>
        new GpsCoordinate(Latitude, Longitude, Altitude).FormatDecimal() +
        (Altitude.HasValue ? string.Format(CultureInfo.InvariantCulture, " ({0:F0} m)", Altitude.Value) : string.Empty);

    [JsonIgnore]
    public string LocationSummary => new GpsLocationInfo
    {
        Sublocation = Sublocation,
        City = City,
        State = State,
        Country = Country,
        CountryCode = CountryCode
    }.FormatSummary();
}

[JsonSerializable(typeof(List<FavoriteGpsLocation>))]
internal partial class FavoriteGpsJsonContext : JsonSerializerContext
{
}

public sealed record GpsTrackPoint(
    double Latitude,
    double Longitude,
    double? Altitude,
    DateTime TimestampUtc);

public sealed class GpsTrack
{
    public string Name { get; init; } = string.Empty;
    public string SourceFilePath { get; init; } = string.Empty;
    public IReadOnlyList<GpsTrackPoint> Points { get; init; } = Array.Empty<GpsTrackPoint>();

    public DateTime? StartUtc => Points.Count > 0 ? Points[0].TimestampUtc : null;
    public DateTime? EndUtc => Points.Count > 0 ? Points[^1].TimestampUtc : null;

    public double TotalDistanceKm
    {
        get
        {
            double meters = 0;
            for (var i = 1; i < Points.Count; i++)
            {
                meters += GpsCoordinate.DistanceMeters(
                    Points[i - 1].Latitude, Points[i - 1].Longitude,
                    Points[i].Latitude, Points[i].Longitude);
            }
            return meters / 1000.0;
        }
    }
}

public sealed class GpsSyncOptions
{
    public int TimeZoneOffsetMinutes { get; set; } = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes;
    public bool UsePhotoOffsetWhenAvailable { get; set; } = true;
    public int CameraClockOffsetSeconds { get; set; }
    public GpsInterpolationMode InterpolationMode { get; set; } = GpsInterpolationMode.Linear;
    public int MaxTimeGapSeconds { get; set; } = 600;
    public bool IgnoreMaxTimeGap { get; set; }
    public bool OnlyFilesWithoutGps { get; set; }
    public bool ApplyToSelectedOnly { get; set; }
}

public sealed class GpsSyncMatchResult
{
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public DateTime? PhotoTimeUtc { get; init; }
    public GpsCoordinate? Coordinate { get; init; }
    public double? TimeDeltaSeconds { get; init; }
    public GpsSyncMatchStatus Status { get; init; }
    public string Message { get; init; } = string.Empty;

    public bool IsMatched => Status is GpsSyncMatchStatus.Interpolated or GpsSyncMatchStatus.Nearest;
}

public sealed record ExifTagEntry(string Group, string Name, string Value);

public sealed class CustomTagEdit
{
    public string TagName { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class MediaMetadataSnapshot
{
    public string FilePath { get; init; } = string.Empty;
    public MediaKind MediaKind { get; init; }
    public GpsCoordinate? Gps { get; init; }
    public GpsLocationInfo Location { get; init; } = new();
    public DateTime? DateTaken { get; init; }
    public TimeSpan? DateTakenUtcOffset { get; init; }
    public bool DateTakenIsUtc { get; init; }
    public string CameraMake { get; init; } = string.Empty;
    public string CameraModel { get; init; } = string.Empty;
    public string LensModel { get; init; } = string.Empty;
    public string ExposureSummary { get; init; } = string.Empty;
    public string Dimensions { get; init; } = string.Empty;
    public long FileSizeBytes { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Copyright { get; init; } = string.Empty;
    public string Keywords { get; init; } = string.Empty;
    public int? Rating { get; init; }
    public IReadOnlyList<ExifTagEntry> AllTags { get; init; } = Array.Empty<ExifTagEntry>();
}

public sealed class MediaMetadataWriteRequest
{
    public string FilePath { get; init; } = string.Empty;
    public MediaKind MediaKind { get; init; }
    public bool UpdateGps { get; init; }
    public bool ClearGps { get; init; }
    public GpsCoordinate? Gps { get; init; }
    public bool UpdateLocation { get; init; }
    public GpsLocationInfo? Location { get; init; }
    public bool UpdateDateTaken { get; init; }
    public DateTime? DateTaken { get; init; }
    public bool UpdateDescriptive { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Artist { get; init; }
    public string? Copyright { get; init; }
    public string? Keywords { get; init; }
    public int? Rating { get; init; }
    public IReadOnlyList<CustomTagEdit> CustomTags { get; init; } = Array.Empty<CustomTagEdit>();
}
