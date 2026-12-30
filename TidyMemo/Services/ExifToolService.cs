using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using TidyMemo.Models;

namespace TidyMemo.Services;

public sealed class ExifToolWriteOptions
{
    public bool CreateBackups { get; init; }
    public bool PreserveFileModifyDate { get; init; } = true;
}

public sealed record ExifToolWriteFileResult(string FilePath, bool Success, string Message);

public interface IExifToolService
{
    Task<IReadOnlyList<MediaMetadataSnapshot>> ReadMetadataBatchAsync(
        IReadOnlyList<string> filePaths,
        string? exifToolPath,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExifToolWriteFileResult>> WriteMetadataBatchAsync(
        IReadOnlyList<MediaMetadataWriteRequest> requests,
        string exifToolPath,
        ExifToolWriteOptions options,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed class ExifToolService : IExifToolService
{
    private static readonly Regex SafeTagNameRegex = new(@"^[A-Za-z0-9:_-]+$", RegexOptions.Compiled);

    public static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".heic", ".heif", ".webp",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw", ".gif"
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".3gp", ".3g2", ".avi", ".mkv", ".webm", ".mts", ".m2ts"
    };

    public static readonly string[] AllSupportedFilePatterns = PhotoExtensions
        .Concat(VideoExtensions)
        .Select(ext => "*" + ext)
        .ToArray();

    public static bool IsSupportedMediaFile(string path)
    {
        var ext = Path.GetExtension(path);
        return PhotoExtensions.Contains(ext) || VideoExtensions.Contains(ext);
    }

    public static MediaKind GetMediaKind(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path)) ? MediaKind.Video : MediaKind.Photo;

    public static string[] DiscoverMediaFiles(string folderPath, bool includeSubfolders)
    {
        if (!System.IO.Directory.Exists(folderPath))
            return Array.Empty<string>();

        var option = includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return System.IO.Directory.EnumerateFiles(folderPath, "*", option)
            .Where(IsSupportedMediaFile)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyList<MediaMetadataSnapshot>> ReadMetadataBatchAsync(
        IReadOnlyList<string> filePaths,
        string? exifToolPath,
        CancellationToken cancellationToken = default)
    {
        var existingPaths = filePaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existingPaths.Count == 0)
            return Array.Empty<MediaMetadataSnapshot>();

        if (!string.IsNullOrWhiteSpace(exifToolPath) && File.Exists(exifToolPath))
        {
            try
            {
                return await ReadWithExifToolAsync(existingPaths, exifToolPath, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall back to MetadataExtractor if ExifTool execution fails.
            }
        }

        return await Task.Run(
            () => existingPaths.Select(ReadWithMetadataExtractorFallback).ToList(),
            cancellationToken);
    }

    public async Task<IReadOnlyList<ExifToolWriteFileResult>> WriteMetadataBatchAsync(
        IReadOnlyList<MediaMetadataWriteRequest> requests,
        string exifToolPath,
        ExifToolWriteOptions options,
        IProgress<(int Completed, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(exifToolPath) || !File.Exists(exifToolPath))
            throw new FileNotFoundException("ExifTool executable is not configured or not found.", exifToolPath);

        var results = new List<ExifToolWriteFileResult>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = requests[i];
            progress?.Report((i, requests.Count, Path.GetFileName(request.FilePath)));

            var argLines = BuildWriteArgLines(request, options);
            var (exitCode, stdout, stderr) = await RunExifToolWithArgFileAsync(exifToolPath, argLines, cancellationToken);

            var success = exitCode == 0;
            var message = success
                ? (string.IsNullOrWhiteSpace(stdout) ? "Updated" : stdout.Trim())
                : (string.IsNullOrWhiteSpace(stderr) ? $"ExifTool exited with code {exitCode}" : stderr.Trim());

            results.Add(new ExifToolWriteFileResult(request.FilePath, success, message));
            progress?.Report((i + 1, requests.Count, Path.GetFileName(request.FilePath)));
        }

        return results;
    }

    public static IReadOnlyList<string> BuildWriteArgLines(
        MediaMetadataWriteRequest request,
        ExifToolWriteOptions options)
    {
        var args = new List<string>
        {
            "-charset",
            "filename=utf8",
            "-charset",
            "exif=utf8",
            "-charset",
            "iptc=utf8",
            "-api",
            "LargeFileSupport=1"
        };

        if (!options.CreateBackups)
            args.Add("-overwrite_original");

        if (options.PreserveFileModifyDate)
            args.Add("-P");

        var isVideo = request.MediaKind == MediaKind.Video;

        if (request.ClearGps)
        {
            if (isVideo)
            {
                args.Add("-Keys:GPSCoordinates=");
                args.Add("-UserData:GPSCoordinates=");
                args.Add("-XMP:GPSLatitude=");
                args.Add("-XMP:GPSLongitude=");
                args.Add("-XMP:GPSAltitude=");
            }
            else
            {
                args.Add("-gps:all=");
                args.Add("-XMP:GPSLatitude=");
                args.Add("-XMP:GPSLongitude=");
                args.Add("-XMP:GPSAltitude=");
            }
        }
        else if (request.UpdateGps && request.Gps is { IsValid: true } gps)
        {
            var latStr = gps.Latitude.ToString("F8", CultureInfo.InvariantCulture);
            var lonStr = gps.Longitude.ToString("F8", CultureInfo.InvariantCulture);
            var absLat = Math.Abs(gps.Latitude).ToString("F8", CultureInfo.InvariantCulture);
            var absLon = Math.Abs(gps.Longitude).ToString("F8", CultureInfo.InvariantCulture);
            var latRef = gps.Latitude >= 0 ? "N" : "S";
            var lonRef = gps.Longitude >= 0 ? "E" : "W";

            if (isVideo)
            {
                var coordValue = gps.Altitude.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "{0:F6}, {1:F6}, {2:F2}", gps.Latitude, gps.Longitude, gps.Altitude.Value)
                    : string.Format(CultureInfo.InvariantCulture, "{0:F6}, {1:F6}", gps.Latitude, gps.Longitude);

                args.Add($"-Keys:GPSCoordinates={coordValue}");
                args.Add($"-UserData:GPSCoordinates={coordValue}");
                args.Add($"-XMP:GPSLatitude={latStr}");
                args.Add($"-XMP:GPSLongitude={lonStr}");
                if (gps.Altitude.HasValue)
                    args.Add($"-XMP:GPSAltitude={gps.Altitude.Value.ToString("F2", CultureInfo.InvariantCulture)}");
            }
            else
            {
                args.Add($"-GPSLatitude={absLat}");
                args.Add($"-GPSLatitudeRef={latRef}");
                args.Add($"-GPSLongitude={absLon}");
                args.Add($"-GPSLongitudeRef={lonRef}");
                args.Add($"-GPSMapDatum={(string.IsNullOrWhiteSpace(gps.Datum) ? "WGS-84" : gps.Datum)}");
                args.Add($"-XMP:GPSLatitude={latStr}");
                args.Add($"-XMP:GPSLongitude={lonStr}");

                if (gps.Altitude.HasValue)
                {
                    var absAlt = Math.Abs(gps.Altitude.Value).ToString("F2", CultureInfo.InvariantCulture);
                    var altRef = gps.Altitude.Value >= 0 ? "0" : "1";
                    args.Add($"-GPSAltitude={absAlt}");
                    args.Add($"-GPSAltitudeRef={altRef}");
                    args.Add($"-XMP:GPSAltitude={gps.Altitude.Value.ToString("F2", CultureInfo.InvariantCulture)}");
                }
                else
                {
                    args.Add("-GPSAltitude=");
                    args.Add("-GPSAltitudeRef=");
                    args.Add("-XMP:GPSAltitude=");
                }

                if (gps.ImageDirection.HasValue)
                {
                    var normalizedDir = ((gps.ImageDirection.Value % 360) + 360) % 360;
                    args.Add($"-GPSImgDirection={normalizedDir.ToString("F2", CultureInfo.InvariantCulture)}");
                    args.Add("-GPSImgDirectionRef=T");
                }
            }
        }

        if (request.UpdateLocation && request.Location != null)
        {
            var loc = request.Location;
            if (isVideo)
            {
                args.Add($"-XMP-iptcCore:Location={loc.Sublocation}");
                args.Add($"-XMP-photoshop:City={loc.City}");
                args.Add($"-XMP-photoshop:State={loc.State}");
                args.Add($"-XMP-photoshop:Country={loc.Country}");
                args.Add($"-XMP-iptcCore:CountryCode={loc.CountryCode}");
            }
            else
            {
                args.Add($"-IPTC:Sub-location={loc.Sublocation}");
                args.Add($"-XMP-iptcCore:Location={loc.Sublocation}");
                args.Add($"-IPTC:City={loc.City}");
                args.Add($"-XMP-photoshop:City={loc.City}");
                args.Add($"-IPTC:Province-State={loc.State}");
                args.Add($"-XMP-photoshop:State={loc.State}");
                args.Add($"-IPTC:Country-PrimaryLocationName={loc.Country}");
                args.Add($"-XMP-photoshop:Country={loc.Country}");
                args.Add($"-IPTC:Country-PrimaryLocationCode={loc.CountryCode}");
                args.Add($"-XMP-iptcCore:CountryCode={loc.CountryCode}");
            }
        }

        if (request.UpdateDateTaken && request.DateTaken.HasValue)
        {
            var formatted = request.DateTaken.Value.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (isVideo)
            {
                args.Add($"-QuickTime:CreateDate={formatted}");
                args.Add($"-QuickTime:ModifyDate={formatted}");
                args.Add($"-QuickTime:MediaCreateDate={formatted}");
                args.Add($"-XMP:DateTimeOriginal={formatted}");
            }
            else
            {
                args.Add($"-DateTimeOriginal={formatted}");
                args.Add($"-CreateDate={formatted}");
            }
        }

        if (request.UpdateDescriptive)
        {
            var title = request.Title ?? string.Empty;
            var desc = request.Description ?? string.Empty;
            var artist = request.Artist ?? string.Empty;
            var copyright = request.Copyright ?? string.Empty;

            if (isVideo)
            {
                args.Add($"-Keys:Title={title}");
                args.Add($"-XMP:Title={title}");
                args.Add($"-Keys:Description={desc}");
                args.Add($"-XMP:Description={desc}");
                args.Add($"-Keys:Author={artist}");
                args.Add($"-XMP:Creator={artist}");
                args.Add($"-Keys:Copyright={copyright}");
                args.Add($"-XMP:Rights={copyright}");
            }
            else
            {
                args.Add($"-XMP:Title={title}");
                args.Add($"-IPTC:ObjectName={title}");
                args.Add($"-XMP:Description={desc}");
                args.Add($"-IPTC:Caption-Abstract={desc}");
                args.Add($"-EXIF:ImageDescription={desc}");
                args.Add($"-EXIF:Artist={artist}");
                args.Add($"-XMP:Creator={artist}");
                args.Add($"-IPTC:By-line={artist}");
                args.Add($"-EXIF:Copyright={copyright}");
                args.Add($"-XMP:Rights={copyright}");
                args.Add($"-IPTC:CopyrightNotice={copyright}");
            }

            args.Add("-XMP:Subject=");
            if (!isVideo)
                args.Add("-IPTC:Keywords=");

            if (!string.IsNullOrWhiteSpace(request.Keywords))
            {
                var keywords = request.Keywords
                    .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(k => k.Trim())
                    .Where(k => k.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var kw in keywords)
                {
                    args.Add($"-XMP:Subject+={kw}");
                    if (!isVideo)
                        args.Add($"-IPTC:Keywords+={kw}");
                }
            }

            if (request.Rating.HasValue)
            {
                var clamped = Math.Clamp(request.Rating.Value, 0, 5);
                args.Add($"-XMP:Rating={clamped}");
            }
        }

        foreach (var custom in request.CustomTags)
        {
            var tagName = custom.TagName.Trim();
            if (string.IsNullOrWhiteSpace(tagName) || !SafeTagNameRegex.IsMatch(tagName))
                continue;
            args.Add($"-{tagName}={custom.Value ?? string.Empty}");
        }

        args.Add(request.FilePath);
        return args;
    }

    private async Task<IReadOnlyList<MediaMetadataSnapshot>> ReadWithExifToolAsync(
        IReadOnlyList<string> filePaths,
        string exifToolPath,
        CancellationToken cancellationToken)
    {
        var results = new List<MediaMetadataSnapshot>(filePaths.Count);
        const int BatchSize = 100;

        for (var offset = 0; offset < filePaths.Count; offset += BatchSize)
        {
            var batch = filePaths.Skip(offset).Take(BatchSize).ToList();
            var args = new List<string>
            {
                "-charset",
                "filename=utf8",
                "-j",
                "-n",
                "-G1",
                "-a",
                "-s",
                "-api",
                "LargeFileSupport=1"
            };
            args.AddRange(batch);

            var (exitCode, stdout, _) = await RunExifToolWithArgFileAsync(exifToolPath, args, cancellationToken);
            if (string.IsNullOrWhiteSpace(stdout))
            {
                results.AddRange(batch.Select(ReadWithMetadataExtractorFallback));
                continue;
            }

            var parsed = ParseExifToolJson(stdout);
            var byPath = parsed.ToDictionary(
                s => Path.GetFullPath(s.FilePath),
                s => s,
                StringComparer.OrdinalIgnoreCase);

            foreach (var file in batch)
            {
                var full = Path.GetFullPath(file);
                if (byPath.TryGetValue(full, out var snapshot))
                    results.Add(snapshot);
                else if (exitCode != 0)
                    results.Add(ReadWithMetadataExtractorFallback(file));
                else
                    results.Add(CreateMinimalSnapshot(file));
            }
        }

        return results;
    }

    public static IReadOnlyList<MediaMetadataSnapshot> ParseExifToolJson(string json)
    {
        var snapshots = new List<MediaMetadataSnapshot>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return snapshots;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                continue;

            var tagMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tagEntries = new List<ExifTagEntry>();
            string sourceFile = string.Empty;

            foreach (var prop in element.EnumerateObject())
            {
                var valStr = FormatJsonValue(prop.Value);
                if (string.Equals(prop.Name, "SourceFile", StringComparison.OrdinalIgnoreCase))
                {
                    sourceFile = valStr;
                    continue;
                }

                tagMap[prop.Name] = valStr;

                var colon = prop.Name.IndexOf(':');
                var group = colon > 0 ? prop.Name[..colon] : "General";
                var name = colon > 0 ? prop.Name[(colon + 1)..] : prop.Name;
                tagEntries.Add(new ExifTagEntry(group, name, valStr));
            }

            if (string.IsNullOrWhiteSpace(sourceFile))
                continue;

            var mediaKind = GetMediaKind(sourceFile);
            var gps = ExtractGpsFromTags(tagMap);
            var (dateTaken, dateOffset, isUtc) = ExtractDateFromTags(tagMap, mediaKind);

            var location = new GpsLocationInfo
            {
                Sublocation = FirstNonEmpty(tagMap, "XMP-iptcCore:Location", "IPTC:Sub-location", "XMP:Location"),
                City = FirstNonEmpty(tagMap, "XMP-photoshop:City", "IPTC:City", "XMP:City"),
                State = FirstNonEmpty(tagMap, "XMP-photoshop:State", "IPTC:Province-State", "XMP:State"),
                Country = FirstNonEmpty(tagMap, "XMP-photoshop:Country", "IPTC:Country-PrimaryLocationName", "XMP:Country"),
                CountryCode = FirstNonEmpty(tagMap, "XMP-iptcCore:CountryCode", "IPTC:Country-PrimaryLocationCode", "XMP:CountryCode")
            };

            var width = FirstNonEmpty(tagMap, "File:ImageWidth", "QuickTime:ImageWidth", "Composite:ImageWidth", "EXIF:ImageWidth");
            var height = FirstNonEmpty(tagMap, "File:ImageHeight", "QuickTime:ImageHeight", "Composite:ImageHeight", "EXIF:ImageHeight");
            var dimensions = !string.IsNullOrEmpty(width) && !string.IsNullOrEmpty(height)
                ? $"{width} × {height}"
                : FirstNonEmpty(tagMap, "Composite:ImageSize");

            long fileSize = 0;
            if (File.Exists(sourceFile))
                fileSize = new FileInfo(sourceFile).Length;
            else if (long.TryParse(FirstNonEmpty(tagMap, "System:FileSize"), out var parsedSize))
                fileSize = parsedSize;

            int? rating = null;
            if (int.TryParse(FirstNonEmpty(tagMap, "XMP-xmp:Rating", "XMP:Rating"), out var parsedRating))
                rating = parsedRating;

            var exposureParts = new List<string>();
            var focal = FirstNonEmpty(tagMap, "ExifIFD:FocalLength", "Composite:FocalLength");
            if (double.TryParse(focal, NumberStyles.Float, CultureInfo.InvariantCulture, out var fVal))
                exposureParts.Add($"{fVal:0.#} mm");
            var aperture = FirstNonEmpty(tagMap, "ExifIFD:FNumber", "Composite:Aperture");
            if (double.TryParse(aperture, NumberStyles.Float, CultureInfo.InvariantCulture, out var apVal))
                exposureParts.Add($"f/{apVal:0.#}");
            var shutter = FirstNonEmpty(tagMap, "ExifIFD:ExposureTime", "Composite:ShutterSpeed");
            if (double.TryParse(shutter, NumberStyles.Float, CultureInfo.InvariantCulture, out var shVal) && shVal > 0)
                exposureParts.Add(shVal < 1 ? $"1/{Math.Round(1.0 / shVal)}s" : $"{shVal:0.##}s");
            var iso = FirstNonEmpty(tagMap, "ExifIFD:ISO");
            if (!string.IsNullOrEmpty(iso))
                exposureParts.Add($"ISO {iso}");

            snapshots.Add(new MediaMetadataSnapshot
            {
                FilePath = sourceFile,
                MediaKind = mediaKind,
                Gps = gps,
                Location = location,
                DateTaken = dateTaken,
                DateTakenUtcOffset = dateOffset,
                DateTakenIsUtc = isUtc,
                CameraMake = FirstNonEmpty(tagMap, "IFD0:Make", "QuickTime:Make", "Keys:Make"),
                CameraModel = FirstNonEmpty(tagMap, "IFD0:Model", "QuickTime:Model", "Keys:Model"),
                LensModel = FirstNonEmpty(tagMap, "ExifIFD:LensModel", "Composite:LensID"),
                ExposureSummary = string.Join(" · ", exposureParts),
                Dimensions = dimensions,
                FileSizeBytes = fileSize,
                Title = FirstNonEmpty(tagMap, "XMP-dc:Title", "XMP:Title", "IPTC:ObjectName", "Keys:Title", "QuickTime:Title"),
                Description = FirstNonEmpty(tagMap, "XMP-dc:Description", "XMP:Description", "IPTC:Caption-Abstract", "IFD0:ImageDescription", "Keys:Description"),
                Artist = FirstNonEmpty(tagMap, "IFD0:Artist", "XMP-dc:Creator", "XMP:Creator", "IPTC:By-line", "Keys:Author"),
                Copyright = FirstNonEmpty(tagMap, "IFD0:Copyright", "XMP-dc:Rights", "XMP:Rights", "IPTC:CopyrightNotice", "Keys:Copyright"),
                Keywords = FirstNonEmpty(tagMap, "XMP-dc:Subject", "XMP:Subject", "IPTC:Keywords"),
                Rating = rating,
                AllTags = tagEntries
            });
        }

        return snapshots;
    }

    private static GpsCoordinate? ExtractGpsFromTags(Dictionary<string, string> tags)
    {
        double? lat = TryGetDouble(tags, "Composite:GPSLatitude", "GPS:GPSLatitude", "EXIF:GPSLatitude", "XMP-exif:GPSLatitude", "XMP:GPSLatitude");
        double? lon = TryGetDouble(tags, "Composite:GPSLongitude", "GPS:GPSLongitude", "EXIF:GPSLongitude", "XMP-exif:GPSLongitude", "XMP:GPSLongitude");
        double? alt = TryGetDouble(tags, "Composite:GPSAltitude", "GPS:GPSAltitude", "EXIF:GPSAltitude", "XMP-exif:GPSAltitude", "XMP:GPSAltitude");
        double? dir = TryGetDouble(tags, "GPS:GPSImgDirection", "EXIF:GPSImgDirection", "XMP-exif:GPSImgDirection");

        // Handle signed refs if raw EXIF latitude/longitude wasn't signed by Composite
        if (lat.HasValue && !tags.ContainsKey("Composite:GPSLatitude"))
        {
            var latRef = FirstNonEmpty(tags, "GPS:GPSLatitudeRef", "EXIF:GPSLatitudeRef");
            if (latRef.StartsWith("S", StringComparison.OrdinalIgnoreCase))
                lat = -Math.Abs(lat.Value);
        }

        if (lon.HasValue && !tags.ContainsKey("Composite:GPSLongitude"))
        {
            var lonRef = FirstNonEmpty(tags, "GPS:GPSLongitudeRef", "EXIF:GPSLongitudeRef");
            if (lonRef.StartsWith("W", StringComparison.OrdinalIgnoreCase))
                lon = -Math.Abs(lon.Value);
        }

        if (alt.HasValue && !tags.ContainsKey("Composite:GPSAltitude"))
        {
            var altRef = FirstNonEmpty(tags, "GPS:GPSAltitudeRef", "EXIF:GPSAltitudeRef");
            if (altRef == "1" || altRef.Contains("Below", StringComparison.OrdinalIgnoreCase))
                alt = -Math.Abs(alt.Value);
        }

        // Video QuickTime GPSCoordinates fallback ("48.8584 2.2945 35" or "48.8584, 2.2945")
        if (!lat.HasValue || !lon.HasValue)
        {
            var rawCoord = FirstNonEmpty(tags, "Composite:GPSPosition", "Keys:GPSCoordinates", "UserData:GPSCoordinates", "QuickTime:GPSCoordinates");
            if (!string.IsNullOrWhiteSpace(rawCoord))
            {
                var parts = rawCoord.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLat) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLon))
                {
                    lat = parsedLat;
                    lon = parsedLon;
                    if (!alt.HasValue && parts.Length >= 3 &&
                        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedAlt))
                    {
                        alt = parsedAlt;
                    }
                }
            }
        }

        if (lat.HasValue && lon.HasValue)
        {
            var coord = new GpsCoordinate(lat.Value, lon.Value, alt, dir);
            if (coord.IsValid)
                return coord;
        }

        return null;
    }

    private static (DateTime? DateTaken, TimeSpan? Offset, bool IsUtc) ExtractDateFromTags(
        Dictionary<string, string> tags,
        MediaKind mediaKind)
    {
        if (mediaKind == MediaKind.Video)
        {
            var creationWithTz = FirstNonEmpty(tags, "Keys:CreationDate", "QuickTime:CreationDate");
            if (TryParseExifDateWithOptionalOffset(creationWithTz, out var dtTz, out var tzOffset, out var tzIsUtc))
                return (dtTz, tzOffset, tzIsUtc);

            // QuickTime CreateDate is UTC per ISO/IEC 14496-12 specification
            var qtCreate = FirstNonEmpty(tags, "QuickTime:CreateDate", "QuickTime:MediaCreateDate", "Track1:MediaCreateDate");
            if (TryParseExifDateWithOptionalOffset(qtCreate, out var dtQt, out var qtOffset, out _))
            {
                if (dtQt.Year > 1970)
                    return (dtQt, qtOffset, !qtOffset.HasValue);
            }
        }

        var rawDate = FirstNonEmpty(
            tags,
            "ExifIFD:DateTimeOriginal",
            "EXIF:DateTimeOriginal",
            "XMP-exif:DateTimeOriginal",
            "ExifIFD:CreateDate",
            "EXIF:CreateDate",
            "IFD0:ModifyDate");

        var offsetStr = FirstNonEmpty(tags, "ExifIFD:OffsetTimeOriginal", "EXIF:OffsetTimeOriginal", "ExifIFD:OffsetTime");
        TimeSpan? explicitOffset = TryParseOffset(offsetStr, out var parsedOff) ? parsedOff : null;

        if (TryParseExifDateWithOptionalOffset(rawDate, out var dt, out var embeddedOffset, out var isUtc))
            return (dt, embeddedOffset ?? explicitOffset, isUtc);

        return (null, null, false);
    }

    private static bool TryParseExifDateWithOptionalOffset(
        string raw,
        out DateTime dateTime,
        out TimeSpan? offset,
        out bool isUtc)
    {
        dateTime = default;
        offset = null;
        isUtc = false;
        if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("0000:00:00", StringComparison.Ordinal))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.EndsWith('Z') || trimmed.EndsWith('z'))
        {
            isUtc = true;
            trimmed = trimmed[..^1];
        }
        else if (trimmed.Length >= 25)
        {
            var tail = trimmed[^6..];
            if ((tail[0] is '+' or '-') && TryParseOffset(tail, out var tailOffset))
            {
                offset = tailOffset;
                trimmed = trimmed[..^6];
            }
        }

        // Strip fractional seconds if present
        var dotIdx = trimmed.IndexOf('.');
        if (dotIdx > 0)
            trimmed = trimmed[..dotIdx];

        var formats = new[] { "yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss" };
        if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dateTime))
            return true;

        return false;
    }

    private static bool TryParseOffset(string? raw, out TimeSpan offset)
    {
        offset = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (s.Equals("Z", StringComparison.OrdinalIgnoreCase))
        {
            offset = TimeSpan.Zero;
            return true;
        }

        var sign = 1;
        if (s[0] == '+') s = s[1..];
        else if (s[0] == '-') { sign = -1; s = s[1..]; }

        if (TimeSpan.TryParseExact(s, new[] { @"hh\:mm", "hhmm" }, CultureInfo.InvariantCulture, out var parsed))
        {
            offset = sign < 0 ? -parsed : parsed;
            return true;
        }

        return false;
    }

    private static MediaMetadataSnapshot ReadWithMetadataExtractorFallback(string filePath)
    {
        var mediaKind = GetMediaKind(filePath);
        long fileSize = File.Exists(filePath) ? new FileInfo(filePath).Length : 0;

        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);
            GpsCoordinate? gps = null;
            var gpsDir = directories.OfType<GpsDirectory>().FirstOrDefault();
            if (gpsDir != null && gpsDir.TryGetGeoLocation(out var geo) && !geo.IsZero)
            {
                double? alt = null;
                if (gpsDir.TryGetDouble(GpsDirectory.TagAltitude, out var rawAlt))
                {
                    var isBelow = gpsDir.TryGetInt32(GpsDirectory.TagAltitudeRef, out var altRef) && altRef == 1;
                    alt = isBelow ? -Math.Abs(rawAlt) : rawAlt;
                }
                double? dir = gpsDir.TryGetDouble(GpsDirectory.TagImgDirection, out var rawDir) ? rawDir : null;
                gps = new GpsCoordinate(geo.Latitude, geo.Longitude, alt, dir);
            }

            var exifSub = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();

            DateTime? dateTaken = null;
            if (exifSub != null && exifSub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dto))
                dateTaken = dto;
            else if (exifSub != null && exifSub.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out var dtd))
                dateTaken = dtd;
            else if (ifd0 != null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt0))
                dateTaken = dt0;

            var allTags = new List<ExifTagEntry>();
            foreach (var directory in directories)
            {
                foreach (var tag in directory.Tags)
                {
                    allTags.Add(new ExifTagEntry(directory.Name, tag.Name, tag.Description ?? string.Empty));
                }
            }

            return new MediaMetadataSnapshot
            {
                FilePath = filePath,
                MediaKind = mediaKind,
                Gps = gps,
                DateTaken = dateTaken,
                CameraMake = ifd0?.GetDescription(ExifDirectoryBase.TagMake) ?? string.Empty,
                CameraModel = ifd0?.GetDescription(ExifDirectoryBase.TagModel) ?? string.Empty,
                LensModel = exifSub?.GetDescription(ExifDirectoryBase.TagLensModel) ?? string.Empty,
                Description = ifd0?.GetDescription(ExifDirectoryBase.TagImageDescription) ?? string.Empty,
                Artist = ifd0?.GetDescription(ExifDirectoryBase.TagArtist) ?? string.Empty,
                Copyright = ifd0?.GetDescription(ExifDirectoryBase.TagCopyright) ?? string.Empty,
                FileSizeBytes = fileSize,
                AllTags = allTags
            };
        }
        catch
        {
            return CreateMinimalSnapshot(filePath);
        }
    }

    private static MediaMetadataSnapshot CreateMinimalSnapshot(string filePath)
    {
        var fi = File.Exists(filePath) ? new FileInfo(filePath) : null;
        return new MediaMetadataSnapshot
        {
            FilePath = filePath,
            MediaKind = GetMediaKind(filePath),
            DateTaken = fi?.CreationTime,
            FileSizeBytes = fi?.Length ?? 0
        };
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunExifToolWithArgFileAsync(
        string exifToolPath,
        IReadOnlyList<string> argLines,
        CancellationToken cancellationToken)
    {
        var argFile = Path.Combine(Path.GetTempPath(), $"tidymemo-exiftool-{Guid.NewGuid():N}.args");
        try
        {
            await File.WriteAllLinesAsync(argFile, argLines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

            var psi = new ProcessStartInfo
            {
                FileName = exifToolPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-@");
            psi.ArgumentList.Add(argFile);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start ExifTool at '{exifToolPath}'.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        finally
        {
            if (File.Exists(argFile))
            {
                try { File.Delete(argFile); } catch { /* ignore */ }
            }
        }
    }

    private static string FirstNonEmpty(Dictionary<string, string> tags, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (tags.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return string.Empty;
    }

    private static double? TryGetDouble(Dictionary<string, string> tags, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (tags.TryGetValue(key, out var val) &&
                double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static string FormatJsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(FormatJsonValue)),
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };
}
