using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.Cli;

public sealed partial class TidyMemoCli
{
    private async Task<int> RunExifCommandAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintExifHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "inspect" => await RunExifInspectAsync(rest, ct),
            "set-gps" => await RunExifSetGpsAsync(rest, ct),
            "copy-gps" => await RunExifCopyGpsAsync(rest, ct),
            "remove-gps" => await RunExifRemoveGpsAsync(rest, ct),
            "set-date" => await RunExifSetDateAsync(rest, ct),
            "shift-date" => await RunExifShiftDateAsync(rest, ct),
            "set-meta" => await RunExifSetMetaAsync(rest, ct),
            "sync-track" => await RunExifSyncTrackAsync(rest, ct),
            "favorites" or "fav" => await RunExifFavoritesAsync(rest, ct),
            _ => FailUsage($"Unknown exif subcommand: {sub}. Use inspect, set-gps, copy-gps, remove-gps, set-date, shift-date, set-meta, sync-track, or favorites.")
        };
    }

    private async Task<int> RunExifInspectAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--recursive", "-r", "--json", "--help", "-h" };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--filter", "--tag-filter", "--exiftool" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one file or folder path is required.");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0)
        {
            _stderr.WriteLine("No supported photo or video files found.");
            return 1;
        }

        var exifToolPath = ResolveOptionalExifToolPath(parsed.GetOption("--exiftool"));
        var snapshots = await _exifToolService.ReadMetadataBatchAsync(files, exifToolPath, ct);

        var filter = (parsed.GetOption("--filter") ?? "all").ToLowerInvariant();
        IEnumerable<MediaMetadataSnapshot> filtered = filter switch
        {
            "all" => snapshots,
            "with-gps" or "gps" => snapshots.Where(s => s.Gps is { IsValid: true }),
            "missing-gps" or "no-gps" => snapshots.Where(s => s.Gps is null || !s.Gps.IsValid),
            _ => Enumerable.Empty<MediaMetadataSnapshot>()
        };
        if (filter is not ("all" or "with-gps" or "gps" or "missing-gps" or "no-gps"))
            return FailUsage($"Invalid --filter '{filter}'. Use: all, with-gps, or missing-gps.");

        var tagFilter = parsed.GetOption("--tag-filter");
        var dtos = filtered.Select(s =>
        {
            var tags = string.IsNullOrWhiteSpace(tagFilter)
                ? s.AllTags
                : s.AllTags.Where(t =>
                    t.Group.Contains(tagFilter, StringComparison.OrdinalIgnoreCase) ||
                    t.Name.Contains(tagFilter, StringComparison.OrdinalIgnoreCase) ||
                    t.Value.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            var cam = string.Join(" ", new[] { s.CameraMake, s.CameraModel }.Where(v => !string.IsNullOrWhiteSpace(v)));
            return new CliExifInspectItemDto(
                s.FilePath,
                s.MediaKind.ToString(),
                s.DateTaken?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                s.Gps?.Latitude,
                s.Gps?.Longitude,
                s.Gps?.Altitude,
                s.Gps?.ImageDirection,
                s.Location.FormatSummary(),
                cam,
                s.LensModel,
                s.ExposureSummary,
                s.Dimensions,
                s.FileSizeBytes,
                s.Title,
                s.Description,
                s.Artist,
                s.Copyright,
                s.Keywords,
                s.Rating,
                tags);
        }).ToList();

        if (parsed.HasFlag("--json"))
        {
            WriteJson(dtos, CliJsonContext.Default.ListCliExifInspectItemDto);
            return 0;
        }

        foreach (var item in dtos)
        {
            var gpsText = item.Latitude.HasValue && item.Longitude.HasValue
                ? $"{item.Latitude.Value:F6}, {item.Longitude.Value:F6}"
                : "(no GPS)";
            _stdout.WriteLine($"{Path.GetFileName(item.FilePath)} [{item.MediaKind}]  Date: {item.DateTaken ?? "-"}  GPS: {gpsText}  Location: {(string.IsNullOrEmpty(item.LocationSummary) ? "-" : item.LocationSummary)}");
            if (!string.IsNullOrWhiteSpace(tagFilter))
            {
                foreach (var t in item.Tags)
                    _stdout.WriteLine($"    [{t.Group}] {t.Name} = {t.Value}");
            }
        }
        return 0;
    }

    private async Task<int> RunExifSetGpsAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--coords", "--lat", "--lon", "--alt", "--direction",
            "--sublocation", "--city", "--state", "--country", "--country-code", "--exiftool"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one file or folder path is required.");

        GpsCoordinate? gps = null;
        if (!TryParseCoordinateOptions(parsed, out var lat, out var lon, out var hasCoords, out var coordErr))
            return FailUsage(coordErr!);

        if (hasCoords)
        {
            double? alt = null;
            double? dir = null;
            if (parsed.GetOption("--alt") is { } altRaw)
            {
                if (!double.TryParse(altRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var a))
                    return FailUsage("Invalid --alt value.");
                alt = a;
            }
            if (parsed.GetOption("--direction") is { } dirRaw)
            {
                if (!double.TryParse(dirRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return FailUsage("Invalid --direction value.");
                dir = d;
            }
            gps = new GpsCoordinate(lat, lon, alt, dir);
        }

        var location = new GpsLocationInfo
        {
            Sublocation = parsed.GetOption("--sublocation") ?? string.Empty,
            City = parsed.GetOption("--city") ?? string.Empty,
            State = parsed.GetOption("--state") ?? string.Empty,
            Country = parsed.GetOption("--country") ?? string.Empty,
            CountryCode = parsed.GetOption("--country-code") ?? string.Empty
        };

        if (gps is null && location.IsEmpty)
            return FailUsage("Provide GPS coordinates (--coords or --lat/--lon) and/or location fields (--city, --country, etc.).");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0)
        {
            _stderr.WriteLine("No supported photo or video files found.");
            return 1;
        }

        var requests = files.Select(f => new MediaMetadataWriteRequest
        {
            FilePath = f,
            MediaKind = ExifToolService.GetMediaKind(f),
            UpdateGps = gps is not null,
            Gps = gps,
            UpdateLocation = !location.IsEmpty,
            Location = location.IsEmpty ? null : location
        }).ToList();

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifCopyGpsAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--include-location", "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--from", "--to", "--exiftool" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }

        var fromPath = parsed.GetOption("--from");
        var targets = parsed.GetOptions("--to").Concat(parsed.Positionals).ToList();
        if (string.IsNullOrWhiteSpace(fromPath) || targets.Count == 0)
            return FailUsage("Usage: TidyMemo exif copy-gps --from <source> --to <targets...> [--include-location]");

        var exifToolPath = ResolveOptionalExifToolPath(parsed.GetOption("--exiftool"));
        var sourceSnapshots = await _exifToolService.ReadMetadataBatchAsync(new[] { Path.GetFullPath(fromPath) }, exifToolPath, ct);
        var source = sourceSnapshots.FirstOrDefault();
        if (source?.Gps is not { IsValid: true })
        {
            _stderr.WriteLine("Source file does not contain valid GPS coordinates.");
            return 1;
        }

        var includeLocation = parsed.HasFlag("--include-location") && !source.Location.IsEmpty;
        var files = DiscoverMediaFiles(targets, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No target media files found."); return 1; }

        var requests = files.Select(f => new MediaMetadataWriteRequest
        {
            FilePath = f,
            MediaKind = ExifToolService.GetMediaKind(f),
            UpdateGps = true,
            Gps = source.Gps,
            UpdateLocation = includeLocation,
            Location = includeLocation ? source.Location : null
        }).ToList();

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifRemoveGpsAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--exiftool" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one file or folder path is required.");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

        var requests = files.Select(f => new MediaMetadataWriteRequest
        {
            FilePath = f,
            MediaKind = ExifToolService.GetMediaKind(f),
            ClearGps = true
        }).ToList();

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifSetDateAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--date", "--exiftool" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }

        var dateRaw = parsed.GetOption("--date");
        if (string.IsNullOrWhiteSpace(dateRaw) || parsed.Positionals.Count == 0)
            return FailUsage("Usage: TidyMemo exif set-date <paths...> --date \"YYYY-MM-DD HH:mm:ss\"");

        if (!DateTime.TryParseExact(dateRaw.Trim(),
                new[] { "yyyy-MM-dd HH:mm:ss", "yyyy:MM:dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return FailUsage("Invalid --date format. Expected: \"YYYY-MM-DD HH:mm:ss\".");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

        var requests = files.Select(f => new MediaMetadataWriteRequest
        {
            FilePath = f,
            MediaKind = ExifToolService.GetMediaKind(f),
            UpdateDateTaken = true,
            DateTaken = dt
        }).ToList();

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifShiftDateAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--hours", "--minutes", "--seconds", "--exiftool" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one file or folder path is required.");

        if (!parsed.TryGetInt("--hours", out var hours, 0) ||
            !parsed.TryGetInt("--minutes", out var minutes, 0) ||
            !parsed.TryGetInt("--seconds", out var seconds, 0))
            return FailUsage("Invalid time shift value.");

        var delta = new TimeSpan(hours, minutes, seconds);
        if (delta == TimeSpan.Zero)
            return FailUsage("Specify a non-zero shift with --hours, --minutes, and/or --seconds.");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

        var exifToolPath = ResolveOptionalExifToolPath(parsed.GetOption("--exiftool"));
        var snapshots = await _exifToolService.ReadMetadataBatchAsync(files, exifToolPath, ct);

        var requests = new List<MediaMetadataWriteRequest>();
        foreach (var snap in snapshots)
        {
            var baseDate = snap.DateTaken ?? File.GetCreationTime(snap.FilePath);
            requests.Add(new MediaMetadataWriteRequest
            {
                FilePath = snap.FilePath,
                MediaKind = snap.MediaKind,
                UpdateDateTaken = true,
                DateTaken = baseDate.Add(delta)
            });
        }

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifSetMetaAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--title", "--description", "--artist", "--copyright", "--keywords", "--rating", "--tag", "--exiftool"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one file or folder path is required.");

        int? rating = null;
        if (parsed.GetOption("--rating") is { } rRaw)
        {
            if (!int.TryParse(rRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) || r < 0 || r > 5)
                return FailUsage("Invalid --rating (must be 0..5).");
            rating = r;
        }

        var customTags = new List<CustomTagEdit>();
        foreach (var rawTag in parsed.GetOptions("--tag"))
        {
            var eq = rawTag.IndexOf('=');
            if (eq <= 0)
                return FailUsage($"Invalid --tag '{rawTag}'. Expected Key=Value (or Key= to clear).");
            customTags.Add(new CustomTagEdit { TagName = rawTag[..eq].Trim(), Value = rawTag[(eq + 1)..] });
        }

        var title = parsed.GetOption("--title");
        var desc = parsed.GetOption("--description");
        var artist = parsed.GetOption("--artist");
        var copyright = parsed.GetOption("--copyright");
        var keywords = parsed.GetOption("--keywords");
        var hasDescriptive = title is not null || desc is not null || artist is not null ||
                             copyright is not null || keywords is not null || rating.HasValue;

        if (!hasDescriptive && customTags.Count == 0)
            return FailUsage("Provide at least one metadata option (--title, --description, --artist, --copyright, --keywords, --rating, or --tag Key=Value).");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

        var requests = files.Select(f => new MediaMetadataWriteRequest
        {
            FilePath = f,
            MediaKind = ExifToolService.GetMediaKind(f),
            UpdateDescriptive = hasDescriptive,
            Title = title,
            Description = desc,
            Artist = artist,
            Copyright = copyright,
            Keywords = keywords,
            Rating = rating,
            CustomTags = customTags
        }).ToList();

        return await ExecuteExifWritesAsync(requests, parsed, ct);
    }

    private async Task<int> RunExifSyncTrackAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--ignore-max-gap", "--use-exif-offset", "--no-exif-offset",
            "--only-missing-gps", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--track", "--tz", "--clock-offset", "--max-gap", "--interpolation", "--exiftool"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintExifHelp(); return 0; }

        var trackFiles = parsed.GetOptions("--track");
        if (trackFiles.Count == 0 || parsed.Positionals.Count == 0)
            return FailUsage("Usage: TidyMemo exif sync-track <paths...> --track <file.gpx|kml|nmea> [options]");

        var tracks = new List<GpsTrack>();
        foreach (var tf in trackFiles)
        {
            var fullTrack = Path.GetFullPath(tf);
            if (!File.Exists(fullTrack))
                return FailUsage($"Track file not found: {tf}");
            tracks.Add(_trackParser.ParseFile(fullTrack));
        }

        if (!parsed.TryGetDouble("--tz", out var tzHours, Math.Round(TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalHours, 2)))
            return FailUsage("Invalid --tz offset hours.");
        if (!parsed.TryGetInt("--clock-offset", out var clockOffsetSec, 0))
            return FailUsage("Invalid --clock-offset seconds.");
        if (!parsed.TryGetInt("--max-gap", out var maxGapMin, 10) || maxGapMin <= 0)
            return FailUsage("Invalid --max-gap minutes.");

        var interpRaw = (parsed.GetOption("--interpolation") ?? "linear").ToLowerInvariant();
        var interp = interpRaw switch
        {
            "linear" => GpsInterpolationMode.Linear,
            "nearest" => GpsInterpolationMode.Nearest,
            _ => (GpsInterpolationMode?)null
        };
        if (interp is null) return FailUsage("Invalid --interpolation. Use: linear or nearest.");

        var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

        var exifToolPath = ResolveOptionalExifToolPath(parsed.GetOption("--exiftool"));
        var snapshots = await _exifToolService.ReadMetadataBatchAsync(files, exifToolPath, ct);

        var syncOptions = new GpsSyncOptions
        {
            TimeZoneOffsetMinutes = (int)Math.Round(tzHours * 60),
            CameraClockOffsetSeconds = clockOffsetSec,
            MaxTimeGapSeconds = maxGapMin * 60,
            IgnoreMaxTimeGap = parsed.HasFlag("--ignore-max-gap"),
            InterpolationMode = interp.Value,
            UsePhotoOffsetWhenAvailable = !parsed.HasFlag("--no-exif-offset"),
            OnlyFilesWithoutGps = parsed.HasFlag("--only-missing-gps")
        };

        var candidates = snapshots.Select(s => new SyncMediaCandidate(
            s.FilePath,
            Path.GetFileName(s.FilePath),
            s.DateTaken,
            s.DateTakenUtcOffset,
            s.DateTakenIsUtc,
            s.Gps is { IsValid: true })).ToList();
        var matches = _trackSynchronizer.Match(candidates, tracks, syncOptions);
        var matchedPairs = matches.Where(m => m.IsMatched && m.Coordinate is not null).ToList();
        var dryRun = parsed.HasFlag("--dry-run");
        var json = parsed.HasFlag("--json");
        var quiet = parsed.HasFlag("--quiet", "-q");

        var written = 0;
        var failed = 0;
        if (!dryRun && matchedPairs.Count > 0)
        {
            var writeExifTool = ResolveRequiredExifToolPath(parsed.GetOption("--exiftool"));
            if (writeExifTool is null)
            {
                _stderr.WriteLine("ExifTool is not configured. Run 'TidyMemo config setup-exiftool' or pass --exiftool <path>.");
                return 2;
            }
            var writeOpts = BuildWriteOptions(parsed);
            var requests = matchedPairs.Select(m => new MediaMetadataWriteRequest
            {
                FilePath = m.FilePath,
                MediaKind = ExifToolService.GetMediaKind(m.FilePath),
                UpdateGps = true,
                Gps = m.Coordinate
            }).ToList();

            var writeResults = await _exifToolService.WriteMetadataBatchAsync(requests, writeExifTool, writeOpts, null, ct);
            written = writeResults.Count(r => r.Success);
            failed = writeResults.Count(r => !r.Success);
        }

        var report = new CliTrackSyncReportDto(
            dryRun,
            matches.Count,
            matchedPairs.Count,
            written,
            failed,
            matches.Select(m => new CliTrackSyncItemDto(
                m.FilePath, m.Status.ToString(), m.Coordinate?.Latitude, m.Coordinate?.Longitude,
                m.Coordinate?.Altitude, m.TimeDeltaSeconds, m.Message)).ToList());

        if (json)
        {
            WriteJson(report, CliJsonContext.Default.CliTrackSyncReportDto);
        }
        else if (!quiet)
        {
            foreach (var m in report.Items)
                _stdout.WriteLine($"{Path.GetFileName(m.FilePath),-30} [{m.Status,-14}] {m.Message}");
            _stdout.WriteLine(dryRun
                ? $"Track sync preview: {report.Matched}/{report.TotalFiles} matched."
                : $"Track sync complete: {report.Written} written, {report.Failed} failed ({report.Matched}/{report.TotalFiles} matched).");
        }

        return failed > 0 ? 1 : 0;
    }

    private async Task<int> RunExifFavoritesAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintExifHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        switch (sub)
        {
            case "list":
            {
                var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
                var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--search" };
                if (!CliParsedArgs.TryParse(rest, flags, opts, out var parsed, out var err)) return FailUsage(err!);
                var favs = _favoriteStore.Load();
                if (parsed.GetOption("--search") is { } q && !string.IsNullOrWhiteSpace(q))
                {
                    favs = favs.Where(f =>
                        f.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.City.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.Country.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                if (parsed.HasFlag("--json"))
                    WriteJson(favs, CliJsonContext.Default.ListFavoriteGpsLocation);
                else
                {
                    foreach (var f in favs)
                        _stdout.WriteLine($"{f.Id[..Math.Min(8, f.Id.Length)]}  {f.Name,-22} {f.CoordinatesDisplay,-28} {f.LocationSummary}");
                }
                return 0;
            }
            case "add":
            {
                var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
                var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "--name", "--coords", "--lat", "--lon", "--alt", "--direction",
                    "--category", "--sublocation", "--city", "--state", "--country", "--country-code", "--notes"
                };
                if (!CliParsedArgs.TryParse(rest, flags, opts, out var parsed, out var err)) return FailUsage(err!);
                var name = parsed.GetOption("--name");
                if (string.IsNullOrWhiteSpace(name))
                    return FailUsage("--name is required.");
                if (!TryParseCoordinateOptions(parsed, out var lat, out var lon, out var hasCoords, out var coordErr) || !hasCoords)
                    return FailUsage(coordErr ?? "Coordinates (--coords or --lat/--lon) are required.");

                double? alt = null;
                if (parsed.GetOption("--alt") is { } aRaw && double.TryParse(aRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)) alt = a;
                double? dir = null;
                if (parsed.GetOption("--direction") is { } dRaw && double.TryParse(dRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) dir = d;

                var fav = new FavoriteGpsLocation
                {
                    Name = name.Trim(),
                    Category = parsed.GetOption("--category") ?? string.Empty,
                    Latitude = lat,
                    Longitude = lon,
                    Altitude = alt,
                    ImageDirection = dir,
                    Sublocation = parsed.GetOption("--sublocation") ?? string.Empty,
                    City = parsed.GetOption("--city") ?? string.Empty,
                    State = parsed.GetOption("--state") ?? string.Empty,
                    Country = parsed.GetOption("--country") ?? string.Empty,
                    CountryCode = parsed.GetOption("--country-code") ?? string.Empty,
                    Notes = parsed.GetOption("--notes") ?? string.Empty
                };
                var favs = _favoriteStore.Load();
                favs.Add(fav);
                _favoriteStore.Save(favs);
                if (parsed.HasFlag("--json")) WriteJson(fav, CliJsonContext.Default.FavoriteGpsLocation);
                else _stdout.WriteLine($"Added favorite '{fav.Name}' ({fav.CoordinatesDisplay}).");
                return 0;
            }
            case "delete" or "remove":
            {
                var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--name", "--id" };
                if (!CliParsedArgs.TryParse(rest, new HashSet<string>(), opts, out var parsed, out var err)) return FailUsage(err!);
                var name = parsed.GetOption("--name");
                var id = parsed.GetOption("--id");
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(id))
                    return FailUsage("Specify --name <name> or --id <id>.");
                var favs = _favoriteStore.Load();
                var removed = favs.RemoveAll(f =>
                    (!string.IsNullOrWhiteSpace(id) && f.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(name) && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                if (removed == 0) { _stderr.WriteLine("Favorite not found."); return 1; }
                _favoriteStore.Save(favs);
                _stdout.WriteLine($"Removed {removed} favorite(s).");
                return 0;
            }
            case "apply":
            {
                var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "--no-location", "--recursive", "-r", "--backups", "--no-preserve-date", "--dry-run", "--json", "--quiet", "-q"
                };
                var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--name", "--id", "--exiftool" };
                if (!CliParsedArgs.TryParse(rest, flags, opts, out var parsed, out var err)) return FailUsage(err!);
                var name = parsed.GetOption("--name");
                var id = parsed.GetOption("--id");
                if ((string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(id)) || parsed.Positionals.Count == 0)
                    return FailUsage("Usage: TidyMemo exif favorites apply <paths...> (--name <n> | --id <id>)");

                var fav = _favoriteStore.Load().FirstOrDefault(f =>
                    (!string.IsNullOrWhiteSpace(id) && f.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(name) && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                if (fav is null) { _stderr.WriteLine("Favorite not found."); return 1; }

                var files = DiscoverMediaFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
                if (files.Length == 0) { _stderr.WriteLine("No supported media files found."); return 1; }

                var loc = new GpsLocationInfo
                {
                    Sublocation = fav.Sublocation, City = fav.City, State = fav.State,
                    Country = fav.Country, CountryCode = fav.CountryCode
                };
                var applyLoc = !parsed.HasFlag("--no-location") && !loc.IsEmpty;
                var coord = new GpsCoordinate(fav.Latitude, fav.Longitude, fav.Altitude, fav.ImageDirection);

                var requests = files.Select(f => new MediaMetadataWriteRequest
                {
                    FilePath = f,
                    MediaKind = ExifToolService.GetMediaKind(f),
                    UpdateGps = true,
                    Gps = coord,
                    UpdateLocation = applyLoc,
                    Location = applyLoc ? loc : null
                }).ToList();

                return await ExecuteExifWritesAsync(requests, parsed, ct);
            }
            case "import":
            {
                if (rest.Length != 1) return FailUsage("Usage: TidyMemo exif favorites import <file.json>");
                var imported = _favoriteStore.ImportFromFile(Path.GetFullPath(rest[0]));
                var existing = _favoriteStore.Load();
                foreach (var fav in imported)
                {
                    if (existing.All(e => !e.Id.Equals(fav.Id, StringComparison.OrdinalIgnoreCase)))
                        existing.Add(fav);
                }
                _favoriteStore.Save(existing);
                _stdout.WriteLine($"Imported {imported.Count} favorite(s).");
                return 0;
            }
            case "export":
            {
                if (rest.Length != 1) return FailUsage("Usage: TidyMemo exif favorites export <file.json>");
                var existing = _favoriteStore.Load();
                var outPath = Path.GetFullPath(rest[0]);
                _favoriteStore.ExportToFile(outPath, existing);
                _stdout.WriteLine($"Exported {existing.Count} favorite(s) to {outPath}.");
                return 0;
            }
            default:
                return FailUsage($"Unknown favorites subcommand: {sub}. Use list, add, delete, apply, import, or export.");
        }
    }

    private async Task<int> ExecuteExifWritesAsync(
        IReadOnlyList<MediaMetadataWriteRequest> requests,
        CliParsedArgs parsed,
        CancellationToken ct)
    {
        var dryRun = parsed.HasFlag("--dry-run");
        var json = parsed.HasFlag("--json");
        var quiet = parsed.HasFlag("--quiet", "-q");

        if (dryRun)
        {
            var dryResults = requests.Select(r => new CliExifWriteItemDto(r.FilePath, true, "dry-run")).ToList();
            var report = new CliExifWriteReportDto(true, requests.Count, requests.Count, 0, dryResults);
            if (json) WriteJson(report, CliJsonContext.Default.CliExifWriteReportDto);
            else if (!quiet)
            {
                foreach (var r in dryResults) _stdout.WriteLine($"[dry-run] Would update: {r.FilePath}");
            }
            return 0;
        }

        var exifToolPath = ResolveRequiredExifToolPath(parsed.GetOption("--exiftool"));
        if (exifToolPath is null)
        {
            _stderr.WriteLine("ExifTool is not configured. Run 'TidyMemo config setup-exiftool' or pass --exiftool <path>.");
            return 2;
        }

        var writeOpts = BuildWriteOptions(parsed);
        var results = await _exifToolService.WriteMetadataBatchAsync(requests, exifToolPath, writeOpts, null, ct);
        var succeeded = results.Count(r => r.Success);
        var failed = results.Count(r => !r.Success);
        var reportDto = new CliExifWriteReportDto(
            false, results.Count, succeeded, failed,
            results.Select(r => new CliExifWriteItemDto(r.FilePath, r.Success, r.Message)).ToList());

        if (json)
        {
            WriteJson(reportDto, CliJsonContext.Default.CliExifWriteReportDto);
        }
        else if (!quiet)
        {
            foreach (var r in results)
                _stdout.WriteLine($"{(r.Success ? "OK" : "FAIL"),-4}  {Path.GetFileName(r.FilePath)}  ({r.Message})");
            _stdout.WriteLine($"Updated {succeeded}/{results.Count} file(s).");
        }

        return failed > 0 ? 1 : 0;
    }

    private ExifToolWriteOptions BuildWriteOptions(CliParsedArgs parsed)
    {
        var settings = _settingsService.Load();
        return new ExifToolWriteOptions
        {
            CreateBackups = parsed.HasFlag("--backups") || settings.ExifToolCreateBackups,
            PreserveFileModifyDate = !parsed.HasFlag("--no-preserve-date") && settings.ExifToolPreserveModifyDate
        };
    }

    private string? ResolveOptionalExifToolPath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return overridePath;
        var configured = _settingsService.Load().ExifToolPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;
        return _exifToolDownloader.TryFindCachedOrSystemExifTool();
    }

    private string? ResolveRequiredExifToolPath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return File.Exists(overridePath) ? overridePath : null;
        return ResolveOptionalExifToolPath(null);
    }

    private static bool TryParseCoordinateOptions(
        CliParsedArgs parsed,
        out double lat,
        out double lon,
        out bool hasCoords,
        out string? error)
    {
        lat = lon = 0;
        hasCoords = false;
        error = null;

        var coordsRaw = parsed.GetOption("--coords");
        var latRaw = parsed.GetOption("--lat");
        var lonRaw = parsed.GetOption("--lon");

        if (!string.IsNullOrWhiteSpace(coordsRaw))
        {
            if (!GpsCoordinate.TryParsePair(coordsRaw, out lat, out lon))
            {
                error = $"Could not parse --coords '{coordsRaw}'. Provide decimal, DMS, or Google Maps URL.";
                return false;
            }
            hasCoords = true;
            return true;
        }

        if (latRaw is not null || lonRaw is not null)
        {
            if (latRaw is null || lonRaw is null)
            {
                error = "Both --lat and --lon must be provided together.";
                return false;
            }
            if (!double.TryParse(latRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                !double.TryParse(lonRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out lon) ||
                !new GpsCoordinate(lat, lon).IsValid)
            {
                error = "Invalid --lat / --lon coordinate range (-90..90, -180..180).";
                return false;
            }
            hasCoords = true;
        }

        return true;
    }

    private static string[] DiscoverMediaFiles(IReadOnlyList<string> paths, bool recursive)
    {
        var list = new List<string>();
        foreach (var raw in paths)
        {
            var full = Path.GetFullPath(raw);
            if (Directory.Exists(full))
                list.AddRange(ExifToolService.DiscoverMediaFiles(full, recursive));
            else if (File.Exists(full) && ExifToolService.IsSupportedMediaFile(full))
                list.Add(full);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void PrintExifHelp()
    {
        _stdout.WriteLine("TidyMemo exif — EXIF, IPTC/XMP, GPS, Favorites & Track Sync");
        _stdout.WriteLine("  TidyMemo exif inspect    <paths...> [--filter all|with-gps|missing-gps] [--tag-filter <q>] [--recursive] [--json]");
        _stdout.WriteLine("  TidyMemo exif set-gps    <paths...> (--coords <str> | --lat <n> --lon <n>) [--alt <m>] [--direction <deg>] [--sublocation/--city/--state/--country/--country-code]");
        _stdout.WriteLine("  TidyMemo exif copy-gps   --from <source> --to <targets...> [--include-location]");
        _stdout.WriteLine("  TidyMemo exif remove-gps <paths...> [--recursive]");
        _stdout.WriteLine("  TidyMemo exif set-date   <paths...> --date \"YYYY-MM-DD HH:mm:ss\"");
        _stdout.WriteLine("  TidyMemo exif shift-date <paths...> [--hours <n>] [--minutes <n>] [--seconds <n>]");
        _stdout.WriteLine("  TidyMemo exif set-meta   <paths...> [--title/--description/--artist/--copyright/--keywords/--rating 0..5] [--tag Key=Value]");
        _stdout.WriteLine("  TidyMemo exif sync-track <paths...> --track <gpx|kml|nmea>... [--tz <h>] [--clock-offset <s>] [--max-gap <min>|--ignore-max-gap] [--interpolation linear|nearest] [--only-missing-gps]");
        _stdout.WriteLine("  TidyMemo exif favorites  list|add|delete|apply|import|export ...");
        _stdout.WriteLine("Common:  --recursive (-r), --exiftool <path>, --backups, --no-preserve-date, --dry-run, --json, --quiet");
    }
}
