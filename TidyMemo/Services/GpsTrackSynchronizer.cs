using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TidyMemo.Models;

namespace TidyMemo.Services;

public sealed record SyncMediaCandidate(
    string FilePath,
    string FileName,
    DateTime? DateTaken,
    TimeSpan? DateTakenUtcOffset,
    bool DateTakenIsUtc,
    bool HasExistingGps);

public sealed class GpsTrackSynchronizer
{
    public IReadOnlyList<GpsSyncMatchResult> Match(
        IEnumerable<SyncMediaCandidate> files,
        IEnumerable<GpsTrack> tracks,
        GpsSyncOptions options)
    {
        var allPoints = tracks
            .SelectMany(t => t.Points)
            .OrderBy(p => p.TimestampUtc)
            .ToList();

        var results = new List<GpsSyncMatchResult>();
        foreach (var file in files)
        {
            results.Add(MatchSingle(file, allPoints, options));
        }

        return results;
    }

    public static DateTime ComputeEffectiveUtcTime(SyncMediaCandidate file, GpsSyncOptions options)
    {
        if (!file.DateTaken.HasValue)
            throw new InvalidOperationException("Candidate has no DateTaken.");

        DateTime baseUtc;
        if (file.DateTakenIsUtc || file.DateTaken.Value.Kind == DateTimeKind.Utc)
        {
            baseUtc = DateTime.SpecifyKind(file.DateTaken.Value, DateTimeKind.Utc);
        }
        else if (options.UsePhotoOffsetWhenAvailable && file.DateTakenUtcOffset.HasValue)
        {
            baseUtc = DateTime.SpecifyKind(file.DateTaken.Value - file.DateTakenUtcOffset.Value, DateTimeKind.Utc);
        }
        else
        {
            baseUtc = DateTime.SpecifyKind(
                file.DateTaken.Value.AddMinutes(-options.TimeZoneOffsetMinutes),
                DateTimeKind.Utc);
        }

        return baseUtc.AddSeconds(options.CameraClockOffsetSeconds);
    }

    private static GpsSyncMatchResult MatchSingle(
        SyncMediaCandidate file,
        List<GpsTrackPoint> sortedPoints,
        GpsSyncOptions options)
    {
        if (options.OnlyFilesWithoutGps && file.HasExistingGps)
        {
            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                Status = GpsSyncMatchStatus.SkippedExistingGps,
                Message = "Skipped (already has GPS)"
            };
        }

        if (!file.DateTaken.HasValue)
        {
            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                Status = GpsSyncMatchStatus.NoCaptureDate,
                Message = "No capture date in metadata"
            };
        }

        var photoUtc = ComputeEffectiveUtcTime(file, options);
        if (sortedPoints.Count == 0)
        {
            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                PhotoTimeUtc = photoUtc,
                Status = GpsSyncMatchStatus.OutOfRange,
                Message = "No track points loaded"
            };
        }

        var idx = FindInsertionIndex(sortedPoints, photoUtc);

        // Exact hit
        if (idx < sortedPoints.Count && sortedPoints[idx].TimestampUtc == photoUtc)
        {
            var pt = sortedPoints[idx];
            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                PhotoTimeUtc = photoUtc,
                Coordinate = new GpsCoordinate(pt.Latitude, pt.Longitude, pt.Altitude),
                TimeDeltaSeconds = 0,
                Status = GpsSyncMatchStatus.Nearest,
                Message = "Exact timestamp match"
            };
        }

        // Before first track point
        if (idx == 0)
        {
            var first = sortedPoints[0];
            var delta = (first.TimestampUtc - photoUtc).TotalSeconds;
            if (!options.IgnoreMaxTimeGap && delta > options.MaxTimeGapSeconds)
            {
                return OutOfRange(file, photoUtc, delta, $"Before track start by {FormatDelta(delta)}");
            }

            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                PhotoTimeUtc = photoUtc,
                Coordinate = new GpsCoordinate(first.Latitude, first.Longitude, first.Altitude),
                TimeDeltaSeconds = delta,
                Status = GpsSyncMatchStatus.Nearest,
                Message = $"Nearest track start ({FormatDelta(delta)})"
            };
        }

        // After last track point
        if (idx >= sortedPoints.Count)
        {
            var last = sortedPoints[^1];
            var delta = (photoUtc - last.TimestampUtc).TotalSeconds;
            if (!options.IgnoreMaxTimeGap && delta > options.MaxTimeGapSeconds)
            {
                return OutOfRange(file, photoUtc, delta, $"After track end by {FormatDelta(delta)}");
            }

            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                PhotoTimeUtc = photoUtc,
                Coordinate = new GpsCoordinate(last.Latitude, last.Longitude, last.Altitude),
                TimeDeltaSeconds = delta,
                Status = GpsSyncMatchStatus.Nearest,
                Message = $"Nearest track end ({FormatDelta(delta)})"
            };
        }

        // Between p1 and p2
        var p1 = sortedPoints[idx - 1];
        var p2 = sortedPoints[idx];
        var d1 = (photoUtc - p1.TimestampUtc).TotalSeconds;
        var d2 = (p2.TimestampUtc - photoUtc).TotalSeconds;
        var nearestDelta = Math.Min(d1, d2);

        if (!options.IgnoreMaxTimeGap && nearestDelta > options.MaxTimeGapSeconds)
        {
            return OutOfRange(file, photoUtc, nearestDelta, $"Gap too large ({FormatDelta(nearestDelta)})");
        }

        if (options.InterpolationMode == GpsInterpolationMode.Nearest)
        {
            var chosen = d1 <= d2 ? p1 : p2;
            return new GpsSyncMatchResult
            {
                FilePath = file.FilePath,
                FileName = file.FileName,
                PhotoTimeUtc = photoUtc,
                Coordinate = new GpsCoordinate(chosen.Latitude, chosen.Longitude, chosen.Altitude),
                TimeDeltaSeconds = nearestDelta,
                Status = GpsSyncMatchStatus.Nearest,
                Message = $"Nearest point ({FormatDelta(nearestDelta)})"
            };
        }

        // Linear interpolation between p1 and p2
        var totalSpan = (p2.TimestampUtc - p1.TimestampUtc).TotalSeconds;
        var ratio = totalSpan > 0 ? d1 / totalSpan : 0;

        var lat = p1.Latitude + (p2.Latitude - p1.Latitude) * ratio;
        var lon = InterpolateLongitude(p1.Longitude, p2.Longitude, ratio);
        double? alt = null;
        if (p1.Altitude.HasValue && p2.Altitude.HasValue)
            alt = p1.Altitude.Value + (p2.Altitude.Value - p1.Altitude.Value) * ratio;
        else
            alt = p1.Altitude ?? p2.Altitude;

        return new GpsSyncMatchResult
        {
            FilePath = file.FilePath,
            FileName = file.FileName,
            PhotoTimeUtc = photoUtc,
            Coordinate = new GpsCoordinate(lat, lon, alt),
            TimeDeltaSeconds = nearestDelta,
            Status = GpsSyncMatchStatus.Interpolated,
            Message = $"Interpolated (±{FormatDelta(nearestDelta)})"
        };
    }

    private static double InterpolateLongitude(double lon1, double lon2, double ratio)
    {
        var diff = lon2 - lon1;
        if (diff > 180) diff -= 360;
        else if (diff < -180) diff += 360;
        var result = lon1 + diff * ratio;
        if (result > 180) result -= 360;
        else if (result < -180) result += 360;
        return result;
    }

    private static int FindInsertionIndex(List<GpsTrackPoint> points, DateTime targetUtc)
    {
        var lo = 0;
        var hi = points.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (points[mid].TimestampUtc < targetUtc)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static GpsSyncMatchResult OutOfRange(SyncMediaCandidate file, DateTime photoUtc, double delta, string message) =>
        new()
        {
            FilePath = file.FilePath,
            FileName = file.FileName,
            PhotoTimeUtc = photoUtc,
            TimeDeltaSeconds = delta,
            Status = GpsSyncMatchStatus.OutOfRange,
            Message = message
        };

    private static string FormatDelta(double seconds)
    {
        if (seconds < 60) return $"{Math.Round(seconds)}s";
        if (seconds < 3600) return $"{Math.Round(seconds / 60.0, 1)}m";
        return $"{Math.Round(seconds / 3600.0, 1)}h";
    }
}
