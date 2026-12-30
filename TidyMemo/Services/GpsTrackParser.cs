using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using TidyMemo.Models;

namespace TidyMemo.Services;

public sealed class GpsTrackParser
{
    public static readonly string[] SupportedPatterns = { "*.gpx", "*.kml", "*.nmea", "*.log", "*.txt" };

    public GpsTrack ParseFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"GPS track file not found: {filePath}", filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var content = File.ReadAllText(filePath);
        return ParseContent(content, filePath, ext);
    }

    public GpsTrack ParseContent(string content, string sourceName, string extension)
    {
        var defaultName = Path.GetFileNameWithoutExtension(sourceName);
        if (string.IsNullOrWhiteSpace(defaultName))
            defaultName = "GPS Track";

        return extension.ToLowerInvariant() switch
        {
            ".gpx" => ParseGpx(content, sourceName, defaultName),
            ".kml" => ParseKml(content, sourceName, defaultName),
            ".nmea" or ".log" or ".txt" => ParseNmea(content, sourceName, defaultName),
            _ => AutoDetectAndParse(content, sourceName, defaultName)
        };
    }

    private GpsTrack AutoDetectAndParse(string content, string sourceName, string defaultName)
    {
        var trimmed = content.TrimStart();
        if (trimmed.StartsWith('<'))
        {
            if (trimmed.Contains("<gpx", StringComparison.OrdinalIgnoreCase))
                return ParseGpx(content, sourceName, defaultName);
            if (trimmed.Contains("<kml", StringComparison.OrdinalIgnoreCase))
                return ParseKml(content, sourceName, defaultName);
        }
        return ParseNmea(content, sourceName, defaultName);
    }

    private static GpsTrack ParseGpx(string xml, string sourcePath, string defaultName)
    {
        var doc = XDocument.Parse(xml);
        var trackName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "trk")?
                            .Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim()
                        ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata")?
                            .Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim()
                        ?? defaultName;

        var points = new List<GpsTrackPoint>();

        // Prefer trkpt, then rtept, then wpt
        var candidateElements = doc.Descendants()
            .Where(e => e.Name.LocalName is "trkpt" or "rtept" or "wpt");

        foreach (var el in candidateElements)
        {
            var latStr = el.Attribute("lat")?.Value;
            var lonStr = el.Attribute("lon")?.Value;
            var timeStr = el.Elements().FirstOrDefault(c => c.Name.LocalName == "time")?.Value;
            if (!TryParseDouble(latStr, out var lat) || !TryParseDouble(lonStr, out var lon))
                continue;
            if (!TryParseUtcTimestamp(timeStr, out var timestampUtc))
                continue;

            double? altitude = null;
            var eleStr = el.Elements().FirstOrDefault(c => c.Name.LocalName == "ele")?.Value;
            if (TryParseDouble(eleStr, out var ele))
                altitude = ele;

            points.Add(new GpsTrackPoint(lat, lon, altitude, timestampUtc));
        }

        return BuildTrack(trackName, sourcePath, points);
    }

    private static GpsTrack ParseKml(string xml, string sourcePath, string defaultName)
    {
        var doc = XDocument.Parse(xml);
        var trackName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Document")?
                            .Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim()
                        ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Placemark")?
                            .Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value?.Trim()
                        ?? defaultName;

        var points = new List<GpsTrackPoint>();

        // 1. gx:Track elements (<when> paired with <gx:coord> lon lat alt)
        foreach (var trackEl in doc.Descendants().Where(e => e.Name.LocalName == "Track"))
        {
            var whens = trackEl.Elements().Where(e => e.Name.LocalName == "when").ToList();
            var coords = trackEl.Elements().Where(e => e.Name.LocalName == "coord").ToList();
            var count = Math.Min(whens.Count, coords.Count);
            for (var i = 0; i < count; i++)
            {
                if (!TryParseUtcTimestamp(whens[i].Value, out var ts))
                    continue;

                var parts = coords[i].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (!TryParseDouble(parts[0], out var lon) || !TryParseDouble(parts[1], out var lat))
                    continue;

                double? alt = null;
                if (parts.Length >= 3 && TryParseDouble(parts[2], out var parsedAlt))
                    alt = parsedAlt;

                points.Add(new GpsTrackPoint(lat, lon, alt, ts));
            }
        }

        // 2. Placemarks with TimeStamp + Point/coordinates (lon,lat[,alt])
        foreach (var placemark in doc.Descendants().Where(e => e.Name.LocalName == "Placemark"))
        {
            var whenStr = placemark.Descendants().FirstOrDefault(e => e.Name.LocalName == "when")?.Value;
            var coordStr = placemark.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Point")?
                .Elements().FirstOrDefault(e => e.Name.LocalName == "coordinates")?.Value;

            if (string.IsNullOrWhiteSpace(whenStr) || string.IsNullOrWhiteSpace(coordStr))
                continue;
            if (!TryParseUtcTimestamp(whenStr, out var ts))
                continue;

            var parts = coordStr.Trim().Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!TryParseDouble(parts[0], out var lon) || !TryParseDouble(parts[1], out var lat))
                continue;

            double? alt = null;
            if (parts.Length >= 3 && TryParseDouble(parts[2], out var parsedAlt))
                alt = parsedAlt;

            points.Add(new GpsTrackPoint(lat, lon, alt, ts));
        }

        return BuildTrack(trackName, sourcePath, points);
    }

    private static GpsTrack ParseNmea(string content, string sourcePath, string defaultName)
    {
        var points = new List<GpsTrackPoint>();
        var altitudeByTimeOfDay = new Dictionary<string, double>(StringComparer.Ordinal);
        DateOnly? currentDate = null;

        // First pass: capture altitude from GGA sentences keyed by hhmmss
        var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = StripChecksum(rawLine.Trim());
            if (!line.StartsWith('$')) continue;
            var fields = line.Split(',');
            if (fields.Length < 10) continue;

            var sentence = fields[0];
            if (sentence.EndsWith("GGA", StringComparison.OrdinalIgnoreCase))
            {
                var timeKey = NormalizeNmeaTimeKey(fields[1]);
                if (!string.IsNullOrEmpty(timeKey) && TryParseDouble(fields[9], out var alt))
                    altitudeByTimeOfDay[timeKey] = alt;
            }
        }

        // Second pass: parse RMC (has date + time + lat + lon) and fallback GGA when date is known
        foreach (var rawLine in lines)
        {
            var line = StripChecksum(rawLine.Trim());
            if (!line.StartsWith('$')) continue;
            var fields = line.Split(',');
            if (fields.Length < 10) continue;

            var sentence = fields[0];
            if (sentence.EndsWith("RMC", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(fields[2], "A", StringComparison.OrdinalIgnoreCase))
                    continue; // Void fix

                if (!TryParseNmeaDate(fields[9], out var date))
                    continue;
                currentDate = date;

                if (!TryParseNmeaTime(fields[1], out var time))
                    continue;

                if (!TryParseNmeaCoordinate(fields[3], fields[4], out var lat) ||
                    !TryParseNmeaCoordinate(fields[5], fields[6], out var lon))
                    continue;

                var timeKey = NormalizeNmeaTimeKey(fields[1]);
                double? alt = altitudeByTimeOfDay.TryGetValue(timeKey, out var ggaAlt) ? ggaAlt : null;
                var ts = new DateTime(date.Year, date.Month, date.Day, time.Hour, time.Minute, time.Second, time.Millisecond, DateTimeKind.Utc);
                points.Add(new GpsTrackPoint(lat, lon, alt, ts));
            }
            else if (sentence.EndsWith("GGA", StringComparison.OrdinalIgnoreCase) && currentDate.HasValue)
            {
                if (fields[6] == "0" || string.IsNullOrWhiteSpace(fields[6]))
                    continue;
                if (!TryParseNmeaTime(fields[1], out var time))
                    continue;
                if (!TryParseNmeaCoordinate(fields[2], fields[3], out var lat) ||
                    !TryParseNmeaCoordinate(fields[4], fields[5], out var lon))
                    continue;

                double? alt = TryParseDouble(fields[9], out var ggaAlt) ? ggaAlt : null;
                var ts = new DateTime(currentDate.Value.Year, currentDate.Value.Month, currentDate.Value.Day,
                    time.Hour, time.Minute, time.Second, time.Millisecond, DateTimeKind.Utc);
                points.Add(new GpsTrackPoint(lat, lon, alt, ts));
            }
        }

        return BuildTrack(defaultName, sourcePath, points);
    }

    private static GpsTrack BuildTrack(string name, string sourcePath, List<GpsTrackPoint> rawPoints)
    {
        var sorted = rawPoints
            .Where(p => p.Latitude >= -90 && p.Latitude <= 90 && p.Longitude >= -180 && p.Longitude <= 180)
            .OrderBy(p => p.TimestampUtc)
            .GroupBy(p => p.TimestampUtc)
            .Select(g => g.FirstOrDefault(p => p.Altitude.HasValue) ?? g.First())
            .ToList();

        return new GpsTrack
        {
            Name = name,
            SourceFilePath = sourcePath,
            Points = sorted
        };
    }

    private static string StripChecksum(string line)
    {
        var star = line.IndexOf('*');
        return star >= 0 ? line[..star] : line;
    }

    private static string NormalizeNmeaTimeKey(string timeField)
    {
        var dot = timeField.IndexOf('.');
        return dot >= 0 ? timeField[..dot] : timeField;
    }

    private static bool TryParseNmeaTime(string field, out TimeOnly time)
    {
        time = default;
        if (field.Length < 6) return false;
        if (!int.TryParse(field[..2], out var hh) ||
            !int.TryParse(field.Substring(2, 2), out var mm) ||
            !int.TryParse(field.Substring(4, 2), out var ss))
            return false;

        var ms = 0;
        var dot = field.IndexOf('.');
        if (dot >= 0 && dot + 1 < field.Length &&
            double.TryParse("0." + field[(dot + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var frac))
        {
            ms = Math.Clamp((int)Math.Round(frac * 1000), 0, 999);
        }

        if (hh is < 0 or > 23 || mm is < 0 or > 59 || ss is < 0 or > 59)
            return false;

        time = new TimeOnly(hh, mm, ss, ms);
        return true;
    }

    private static bool TryParseNmeaDate(string field, out DateOnly date)
    {
        date = default;
        if (field.Length != 6) return false;
        if (!int.TryParse(field[..2], out var dd) ||
            !int.TryParse(field.Substring(2, 2), out var mm) ||
            !int.TryParse(field.Substring(4, 2), out var yy))
            return false;

        var year = yy >= 80 ? 1900 + yy : 2000 + yy;
        try
        {
            date = new DateOnly(year, mm, dd);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseNmeaCoordinate(string value, string hemisphere, out double decimalDegrees)
    {
        decimalDegrees = 0;
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(hemisphere))
            return false;

        var dot = value.IndexOf('.');
        if (dot < 3) return false;

        var degDigits = dot - 2;
        if (!int.TryParse(value[..degDigits], NumberStyles.Integer, CultureInfo.InvariantCulture, out var deg))
            return false;
        if (!double.TryParse(value[degDigits..], NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes))
            return false;

        decimalDegrees = deg + minutes / 60.0;
        if (hemisphere.Equals("S", StringComparison.OrdinalIgnoreCase) ||
            hemisphere.Equals("W", StringComparison.OrdinalIgnoreCase))
        {
            decimalDegrees = -decimalDegrees;
        }

        return true;
    }

    private static bool TryParseUtcTimestamp(string? raw, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            utc = dto.UtcDateTime;
            return true;
        }

        return false;
    }

    private static bool TryParseDouble(string? raw, out double value)
    {
        value = 0;
        return !string.IsNullOrWhiteSpace(raw) &&
               double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
