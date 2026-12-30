using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.Cli;

public sealed partial class TidyMemoCli
{
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly SettingsService _settingsService;
    private readonly IExifToolService _exifToolService;
    private readonly FavoriteGpsStore _favoriteStore;
    private readonly GpsTrackParser _trackParser;
    private readonly GpsTrackSynchronizer _trackSynchronizer;
    private readonly RenamerService _renamerService;
    private readonly FolderService _folderService;
    private readonly ExifService _exifService;
    private readonly VideoCompressorService _videoService;
    private readonly SlideshowService _slideshowService;
    private readonly ISlideshowProjectStore _projectStore;
    private readonly FfmpegDownloadService _ffmpegDownloader;
    private readonly ExifToolDownloadService _exifToolDownloader;

    public TidyMemoCli(
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        SettingsService? settingsService = null,
        IExifToolService? exifToolService = null,
        FavoriteGpsStore? favoriteStore = null,
        ISlideshowProjectStore? projectStore = null)
    {
        _stdout = stdout ?? Console.Out;
        _stderr = stderr ?? Console.Error;
        _settingsService = settingsService ?? new SettingsService();
        _exifToolService = exifToolService ?? new ExifToolService();
        _favoriteStore = favoriteStore ?? new FavoriteGpsStore();
        _trackParser = new GpsTrackParser();
        _trackSynchronizer = new GpsTrackSynchronizer();
        _renamerService = new RenamerService();
        _folderService = new FolderService();
        _exifService = new ExifService();
        _videoService = new VideoCompressorService();
        _slideshowService = new SlideshowService();
        _projectStore = projectStore ?? new JsonSlideshowProjectStore();
        _ffmpegDownloader = new FfmpegDownloadService();
        _exifToolDownloader = new ExifToolDownloadService();
    }

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0)
            return 0;

        var first = args[0];
        if (first is "--help" or "-h" or "help")
        {
            if (args.Length >= 2)
                PrintCommandHelp(args[1]);
            else
                PrintRootHelp();
            return 0;
        }

        if (first is "--version" or "-V" or "version")
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
            _stdout.WriteLine($"TidyMemo {version}");
            return 0;
        }

        // Backward-compatible legacy invocations:
        //   TidyMemo --render <project.slidetune> [--output ...] [--ffmpeg ...]
        //   TidyMemo <project.slidetune> [--output ...] [--ffmpeg ...]
        if (first.Equals("--render", StringComparison.OrdinalIgnoreCase))
            return await RunSlideshowRenderAsync(args[1..], cancellationToken);

        if (first.EndsWith(".slidetune", StringComparison.OrdinalIgnoreCase) && !first.StartsWith('-'))
            return await RunSlideshowRenderAsync(args, cancellationToken);

        return first.ToLowerInvariant() switch
        {
            "images" or "rename" => await RunImagesCommandAsync(args[1..], cancellationToken),
            "exif" or "gps" => await RunExifCommandAsync(args[1..], cancellationToken),
            "video" or "videos" => await RunVideoCommandAsync(args[1..], cancellationToken),
            "slideshow" or "slidetune" => await RunSlideshowCommandAsync(args[1..], cancellationToken),
            "config" or "settings" => await RunConfigCommandAsync(args[1..], cancellationToken),
            _ => FailUsage($"Unknown command: {first}. Run 'TidyMemo --help' for available commands.")
        };
    }

    // ══════════════════════════════════════════════════════════════════════
    // 1. IMAGES (Photo Renaming & Organization + EXIF Explorer)
    // ══════════════════════════════════════════════════════════════════════

    private async Task<int> RunImagesCommandAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintImagesHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "patterns" => RunImagesPatterns(rest),
            "exif-tokens" or "tokens" => RunImagesExifTokens(rest),
            "preview" => await RunImagesRenameOrPreviewAsync(rest, forceDryRun: true, ct),
            "rename" => await RunImagesRenameOrPreviewAsync(rest, forceDryRun: false, ct),
            _ => FailUsage($"Unknown images subcommand: {sub}. Use preview, rename, exif-tokens, or patterns.")
        };
    }

    private int RunImagesPatterns(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintImagesHelp(); return 0; }

        var patterns = _renamerService.GetBuiltInRenamerPatterns()
            .Where(p => p.Name != "Choose pattern")
            .Select(p => new CliPatternDto(p.Name, p.Description, p.IsCustomDateFormat))
            .ToList();

        if (parsed.HasFlag("--json"))
        {
            WriteJson(patterns, CliJsonContext.Default.ListCliPatternDto);
            return 0;
        }

        _stdout.WriteLine("Built-in renaming patterns:");
        foreach (var p in patterns)
            _stdout.WriteLine($"  {p.Name,-28} {p.Description}");
        _stdout.WriteLine();
        _stdout.WriteLine("Built-in custom tokens: %datetaken%, %datetaken,YYYY-MM-DD_HHMMSS%, %datecreated%, %datemodified%, %year%, %month%, %monthname%");
        return 0;
    }

    private int RunImagesExifTokens(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--recursive", "-r", "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintImagesHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one image file or folder path is required.");

        var files = DiscoverImageFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0)
        {
            _stderr.WriteLine("No supported image files found.");
            return 1;
        }

        var tags = _exifService.RetrieveExifTags(files);
        var items = tags.Select(t => new CliExifTokenDto(t, _exifService.TokenizeExifName(t))).ToList();

        if (parsed.HasFlag("--json"))
        {
            WriteJson(items, CliJsonContext.Default.ListCliExifTokenDto);
            return 0;
        }

        _stdout.WriteLine($"Available EXIF tokens across {files.Length} image(s):");
        foreach (var item in items)
            _stdout.WriteLine($"  {item.Token,-38} ({item.TagName})");
        return 0;
    }

    private async Task<int> RunImagesRenameOrPreviewAsync(string[] args, bool forceDryRun, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--organize", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--date-source", "--pattern", "--custom-date-format", "--folder-pattern"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintImagesHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one folder or image path is required.");

        var recursive = parsed.HasFlag("--recursive", "-r");
        var organize = parsed.HasFlag("--organize");
        var dryRun = forceDryRun || parsed.HasFlag("--dry-run");
        var quiet = parsed.HasFlag("--quiet", "-q");
        var json = parsed.HasFlag("--json");

        var dateSourceRaw = (parsed.GetOption("--date-source") ?? "taken").ToLowerInvariant();
        var dateType = dateSourceRaw switch
        {
            "taken" or "exif" or "photo-taken" => DateType.PhotoTaken,
            "created" or "creation" => DateType.Creation,
            "modified" or "modification" => DateType.Modification,
            _ => (DateType?)null
        };
        if (dateType is null)
            return FailUsage($"Invalid --date-source '{dateSourceRaw}'. Use: taken, created, or modified.");

        var customDateFmt = parsed.GetOption("--custom-date-format");
        var patternArg = parsed.GetOption("--pattern");
        var folderPattern = parsed.GetOption("--folder-pattern") ?? "%year%/%month%";

        var builtIns = _renamerService.GetBuiltInRenamerPatterns();
        RenamerPatternModel patternModel;
        bool isCustomMode = false;

        if (!string.IsNullOrWhiteSpace(customDateFmt))
        {
            patternModel = new RenamerPatternModel
            {
                Name = customDateFmt,
                Description = "Custom date format",
                IsCustomDateFormat = true
            };
        }
        else if (!string.IsNullOrWhiteSpace(patternArg))
        {
            var matchedBuiltIn = builtIns.FirstOrDefault(p =>
                p.Name.Equals(patternArg, StringComparison.OrdinalIgnoreCase) &&
                p.Name is not ("Choose pattern" or "Custom" or "Custom Date Time"));
            if (matchedBuiltIn is not null)
            {
                patternModel = matchedBuiltIn;
            }
            else if (patternArg.Contains('%'))
            {
                isCustomMode = true;
                patternModel = new RenamerPatternModel { Name = patternArg, Description = "Custom EXIF/token format" };
            }
            else
            {
                patternModel = new RenamerPatternModel { Name = patternArg, Description = "Custom date format", IsCustomDateFormat = true };
            }
        }
        else
        {
            patternModel = builtIns.First(p => p.Name == "YYYY-MM-DD_HHMMSS");
        }

        var allPreviews = new List<PreviewModel>();
        foreach (var input in parsed.Positionals)
        {
            var full = Path.GetFullPath(input);
            string[] files;
            string rootFolder;
            if (Directory.Exists(full))
            {
                files = _folderService.GetImageFiles(full, recursive);
                rootFolder = full;
            }
            else if (File.Exists(full))
            {
                files = new[] { full };
                rootFolder = Path.GetDirectoryName(full) ?? string.Empty;
            }
            else
            {
                _stderr.WriteLine($"Path not found: {input}");
                return 2;
            }

            if (files.Length == 0) continue;
            var org = new PhotoOrganizationOptions
            {
                Enabled = organize,
                RootFolder = rootFolder,
                FolderPattern = folderPattern
            };
            var previews = await _renamerService.GetRenamePreviews(files, patternModel, dateType.Value, isCustomMode, org);
            allPreviews.AddRange(previews);
        }

        ct.ThrowIfCancellationRequested();

        var reportItems = new List<CliRenameItemDto>(allPreviews.Count);
        var renamed = 0;
        var skipped = 0;

        foreach (var preview in allPreviews)
        {
            ct.ThrowIfCancellationRequested();
            var oldPath = preview.SourcePath;
            var destDir = preview.DestinationFolderPath ?? preview.FolderPath ?? string.Empty;
            var newPath = Path.Combine(destDir, preview.NewNameWithExtension);
            var unchanged = string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase);

            var applied = false;
            if (unchanged)
            {
                skipped++;
            }
            else if (!dryRun)
            {
                Directory.CreateDirectory(destDir);
                File.Move(oldPath, newPath, overwrite: false);
                renamed++;
                applied = true;
            }

            reportItems.Add(new CliRenameItemDto(
                oldPath,
                newPath,
                preview.OldFilename ?? string.Empty,
                preview.NewNameWithExtension,
                preview.IsDisambiguated,
                applied));
        }

        var report = new CliRenameReportDto(
            dryRun,
            allPreviews.Count,
            dryRun ? 0 : renamed,
            skipped,
            allPreviews.Count(p => p.IsDisambiguated),
            reportItems);

        if (json)
        {
            WriteJson(report, CliJsonContext.Default.CliRenameReportDto);
            return 0;
        }

        if (!quiet)
        {
            foreach (var item in reportItems)
            {
                var tag = item.IsDisambiguated ? " [disambiguated]" : string.Empty;
                _stdout.WriteLine($"{item.OldFilename} -> {item.NewFilename}  ({Path.GetDirectoryName(item.DestinationPath)}){tag}");
            }
            _stdout.WriteLine(dryRun
                ? $"Preview complete: {report.TotalFiles} image(s), {report.DisambiguatedFiles} disambiguated. Use 'images rename' without --dry-run to apply."
                : $"Renamed {report.RenamedFiles} image(s) ({report.SkippedUnchanged} unchanged, {report.DisambiguatedFiles} disambiguated).");
        }

        return 0;
    }

    // ══════════════════════════════════════════════════════════════════════
    // 3. VIDEO (Compress, Speed, Convert, GIF, Presets)
    // ══════════════════════════════════════════════════════════════════════

    private static readonly (string Slug, VideoCompressionPreset Preset)[] VideoPresetCatalog =
    {
        ("auto", new VideoCompressionPreset { Name = "Auto (default)", Description = "FFmpeg defaults (keeps source format, resolution, audio and metadata)", Crf = 0, FfmpegPreset = "medium", UseEncoderDefaults = true }),
        ("compact", new VideoCompressionPreset { Name = "Compact", Description = "CRF 30 · medium (efficient compression and reduced size)", Crf = 30, FfmpegPreset = "medium" }),
        ("very-high", new VideoCompressionPreset { Name = "Very high quality", Description = "CRF 18 · slow (near-original quality, large files)", Crf = 18, FfmpegPreset = "slow" }),
        ("high", new VideoCompressionPreset { Name = "High quality", Description = "CRF 22 · medium (excellent quality, good compression)", Crf = 22, FfmpegPreset = "medium" }),
        ("balanced", new VideoCompressionPreset { Name = "Balanced", Description = "CRF 27 · veryfast (good quality/size trade-off, recommended)", Crf = 27, FfmpegPreset = "veryfast" }),
        ("reduced", new VideoCompressionPreset { Name = "Reduced size", Description = "CRF 30 · veryfast (lighter files, slight quality loss)", Crf = 30, FfmpegPreset = "veryfast" }),
        ("minimum", new VideoCompressionPreset { Name = "Minimum size", Description = "CRF 36 · ultrafast (maximum compression, reduced quality)", Crf = 36, FfmpegPreset = "ultrafast" }),
        ("1080p", new VideoCompressionPreset { Name = "Full HD (1080p)", Description = "CRF 23 · veryfast (scales to 1920px when source >= 1080p)", Crf = 23, FfmpegPreset = "veryfast", ScaleFilter = "1920:-2" }),
        ("720p", new VideoCompressionPreset { Name = "HD (720p)", Description = "CRF 23 · veryfast (scales to 1280px when source >= 720p)", Crf = 23, FfmpegPreset = "veryfast", ScaleFilter = "1280:-2" }),
        ("social", new VideoCompressionPreset { Name = "Social media", Description = "CRF 28 · veryfast (720p optimized for online sharing)", Crf = 28, FfmpegPreset = "veryfast", ScaleFilter = "1280:-2" })
    };

    private async Task<int> RunVideoCommandAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintVideoHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "presets" => RunVideoPresets(rest),
            "compress" => await RunVideoBatchAsync(rest, VideoProcessingOperation.Compress, ct),
            "speed" or "speedup" => await RunVideoBatchAsync(rest, VideoProcessingOperation.SpeedUp, ct),
            "convert" => await RunVideoBatchAsync(rest, VideoProcessingOperation.Convert, ct),
            "gif" => await RunVideoBatchAsync(rest, VideoProcessingOperation.ExportGif, ct),
            _ => FailUsage($"Unknown video subcommand: {sub}. Use compress, speed, convert, gif, or presets.")
        };
    }

    private int RunVideoPresets(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintVideoHelp(); return 0; }

        var report = new CliVideoPresetsReportDto(
            VideoPresetCatalog.Select(p => new CliVideoPresetDto(p.Slug, p.Preset.Name, p.Preset.Description, p.Preset.Crf, p.Preset.FfmpegPreset, p.Preset.UseEncoderDefaults, p.Preset.ScaleFilter)).ToList(),
            new[] { "default", "h264", "h265" },
            new[] { "mp4", "mkv", "mov", "webm", "avi" },
            new[] { 320, 480, 640, 800 },
            new[] { 8, 10, 12, 15, 20 });

        if (parsed.HasFlag("--json"))
        {
            WriteJson(report, CliJsonContext.Default.CliVideoPresetsReportDto);
            return 0;
        }

        _stdout.WriteLine("Compression presets (--preset <slug>):");
        foreach (var p in report.Presets)
            _stdout.WriteLine($"  {p.Slug,-12} {p.Name,-20} {p.Description}");
        _stdout.WriteLine($"Codecs:  {string.Join(", ", report.Codecs)}");
        _stdout.WriteLine($"Formats: {string.Join(", ", report.OutputFormats)}");
        return 0;
    }

    private async Task<int> RunVideoBatchAsync(string[] args, VideoProcessingOperation operation, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--no-suffix", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--preset", "--codec", "--crf", "--encoder-preset", "--factor", "--speed",
            "--format", "--width", "--fps", "--output-subfolder", "--suffix", "--ffmpeg"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintVideoHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one video file or folder path is required.");

        var settings = _settingsService.Load();
        var ffmpegPath = parsed.GetOption("--ffmpeg") ?? settings.FfmpegPath;
        var dryRun = parsed.HasFlag("--dry-run");
        var quiet = parsed.HasFlag("--quiet", "-q");
        var json = parsed.HasFlag("--json");

        if (!dryRun && (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)))
        {
            _stderr.WriteLine("FFmpeg is not configured. Configure it via 'TidyMemo config setup-ffmpeg' or pass --ffmpeg <path>.");
            return 2;
        }

        var files = DiscoverVideoFiles(parsed.Positionals, parsed.HasFlag("--recursive", "-r"));
        if (files.Length == 0)
        {
            _stderr.WriteLine("No supported video files found.");
            return 1;
        }

        var speedArg = parsed.GetOption("--factor", "--speed");
        var speedFactor = 2.0;
        if (speedArg is not null)
        {
            if (!double.TryParse(speedArg, NumberStyles.Float, CultureInfo.InvariantCulture, out speedFactor) || speedFactor < 1 || speedFactor > 100)
                return FailUsage("Speed factor must be a number between 1 and 100.");
            if (operation == VideoProcessingOperation.ExportGif)
                operation = VideoProcessingOperation.SpeedUpAndExportGif;
        }

        var outputFormat = (parsed.GetOption("--format") ?? "mp4").ToLowerInvariant();
        if (operation == VideoProcessingOperation.Convert && outputFormat is not ("mp4" or "mkv" or "mov" or "webm" or "avi"))
            return FailUsage($"Unsupported format '{outputFormat}'. Use: mp4, mkv, mov, webm, or avi.");

        if (!parsed.TryGetInt("--width", out var gifWidth, 640) || gifWidth <= 0)
            return FailUsage("Invalid --width value.");
        if (!parsed.TryGetInt("--fps", out var gifFps, 12) || gifFps <= 0)
            return FailUsage("Invalid --fps value.");

        var codecOpt = (parsed.GetOption("--codec") ?? "default").ToLowerInvariant();
        string? encoder = codecOpt switch
        {
            "default" or "preset" => null,
            "h264" or "avc" or "libx264" => "libx264",
            "h265" or "hevc" or "libx265" => "libx265",
            _ => "INVALID"
        };
        if (encoder == "INVALID")
            return FailUsage($"Invalid --codec '{codecOpt}'. Use: default, h264, or h265.");

        VideoCompressionPreset? preset = null;
        if (operation == VideoProcessingOperation.Compress)
        {
            var crfRaw = parsed.GetOption("--crf");
            if (crfRaw is not null)
            {
                if (!int.TryParse(crfRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var crf) || crf < 0 || crf > 51)
                    return FailUsage("Invalid --crf value (must be 0..51).");
                var encPreset = parsed.GetOption("--encoder-preset") ?? "medium";
                preset = new VideoCompressionPreset
                {
                    Name = "Custom",
                    Description = $"CRF {crf} · {encPreset}",
                    Crf = crf,
                    FfmpegPreset = encPreset,
                    VideoEncoder = encoder
                };
            }
            else
            {
                var presetQuery = parsed.GetOption("--preset") ?? "balanced";
                var found = VideoPresetCatalog.FirstOrDefault(p =>
                    p.Slug.Equals(presetQuery, StringComparison.OrdinalIgnoreCase) ||
                    p.Preset.Name.Equals(presetQuery, StringComparison.OrdinalIgnoreCase));
                if (found.Preset is null)
                    return FailUsage($"Unknown preset '{presetQuery}'. Run 'TidyMemo video presets' to list valid presets.");
                preset = new VideoCompressionPreset
                {
                    Name = found.Preset.Name,
                    Description = found.Preset.Description,
                    Crf = found.Preset.Crf,
                    FfmpegPreset = parsed.GetOption("--encoder-preset") ?? found.Preset.FfmpegPreset,
                    UseEncoderDefaults = found.Preset.UseEncoderDefaults,
                    ScaleFilter = found.Preset.ScaleFilter,
                    VideoEncoder = encoder
                };
            }
        }

        var subfolder = parsed.GetOption("--output-subfolder")
                        ?? (string.IsNullOrWhiteSpace(settings.OutputSubfolderName) ? "Final" : settings.OutputSubfolderName);
        var defaultSuffix = operation switch
        {
            VideoProcessingOperation.Compress => "V",
            VideoProcessingOperation.SpeedUp => $"_x{speedFactor.ToString("0.##", CultureInfo.InvariantCulture)}",
            VideoProcessingOperation.Convert => "_converted",
            VideoProcessingOperation.ExportGif => "_gif",
            VideoProcessingOperation.SpeedUpAndExportGif => $"_x{speedFactor.ToString("0.##", CultureInfo.InvariantCulture)}_gif",
            _ => "_output"
        };
        var suffix = parsed.HasFlag("--no-suffix") ? string.Empty : (parsed.GetOption("--suffix") ?? defaultSuffix);

        var results = new List<CliVideoJobResultDto>(files.Length);
        var succeeded = 0;
        var failed = 0;

        foreach (var inputPath in files)
        {
            ct.ThrowIfCancellationRequested();
            var baseName = Path.GetFileNameWithoutExtension(inputPath);
            var ext = operation switch
            {
                VideoProcessingOperation.ExportGif or VideoProcessingOperation.SpeedUpAndExportGif => ".gif",
                VideoProcessingOperation.SpeedUp => ".mp4",
                VideoProcessingOperation.Convert => $".{outputFormat}",
                _ => Path.GetExtension(inputPath)
            };
            var outName = $"{baseName}{suffix}{ext}";
            if (outName.Equals(Path.GetFileName(inputPath), StringComparison.OrdinalIgnoreCase))
                outName = $"{baseName}_output{ext}";
            var outDir = Path.Combine(Path.GetDirectoryName(inputPath) ?? string.Empty, subfolder);
            var outPath = Path.Combine(outDir, outName);

            if (dryRun)
            {
                var inputLen = new FileInfo(inputPath).Length;
                results.Add(new CliVideoJobResultDto(inputPath, outPath, true, inputLen, 0, null));
                succeeded++;
                if (!json && !quiet) _stdout.WriteLine($"[dry-run] {inputPath} -> {outPath}");
                continue;
            }

            Directory.CreateDirectory(outDir);
            if (!json && !quiet) _stdout.WriteLine($"Processing {Path.GetFileName(inputPath)} -> {outPath}");

            var res = await _videoService.ProcessAsync(
                inputPath,
                outPath,
                new VideoProcessingOptions
                {
                    Operation = operation,
                    CompressionPreset = preset,
                    SpeedMultiplier = speedFactor,
                    OutputFormat = outputFormat,
                    GifWidth = gifWidth,
                    GifFps = gifFps
                },
                ffmpegPath,
                null,
                ct);

            if (res.Success) succeeded++; else failed++;
            results.Add(new CliVideoJobResultDto(inputPath, outPath, res.Success, res.InputSize, res.OutputSize, res.ErrorMessage));
            if (!json && !quiet)
            {
                if (res.Success)
                {
                    var pct = res.InputSize > 0 ? (1.0 - (double)res.OutputSize / res.InputSize) * 100 : 0;
                    _stdout.WriteLine($"  OK ({res.InputSize / 1_000_000.0:F1} MB -> {res.OutputSize / 1_000_000.0:F1} MB, {pct:F1}% saved)");
                }
                else
                {
                    _stderr.WriteLine($"  FAILED: {res.ErrorMessage}");
                }
            }
        }

        var report = new CliVideoBatchReportDto(dryRun, operation.ToString(), files.Length, succeeded, failed, results);
        if (json) WriteJson(report, CliJsonContext.Default.CliVideoBatchReportDto);
        return failed > 0 ? 1 : 0;
    }

    // ══════════════════════════════════════════════════════════════════════
    // 4. SLIDESHOW (SlideTune render, create, transitions, motions)
    // ══════════════════════════════════════════════════════════════════════

    private async Task<int> RunSlideshowCommandAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintSlideshowHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "render" => await RunSlideshowRenderAsync(rest, ct),
            "create" => await RunSlideshowCreateAsync(rest, ct),
            "transitions" => RunSlideshowTransitions(rest),
            "motions" => RunSlideshowMotions(rest),
            _ => FailUsage($"Unknown slideshow subcommand: {sub}. Use render, create, transitions, or motions.")
        };
    }

    private int RunSlideshowTransitions(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintSlideshowHelp(); return 0; }

        var list = TransitionCatalog.All
            .Select(t => new CliTransitionDto(t.Id, t.DisplayName, t.Category, t.Description))
            .ToList();
        if (parsed.HasFlag("--json"))
        {
            WriteJson(list, CliJsonContext.Default.ListCliTransitionDto);
            return 0;
        }

        foreach (var t in list)
            _stdout.WriteLine($"  {t.Id,-16} [{t.Category,-10}] {t.DisplayName}: {t.Description}");
        return 0;
    }

    private int RunSlideshowMotions(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintSlideshowHelp(); return 0; }

        var list = PhotoMotionCatalog.All
            .Select(m => new CliMotionDto(m.Id, m.DisplayName, m.Category, m.Description))
            .ToList();
        if (parsed.HasFlag("--json"))
        {
            WriteJson(list, CliJsonContext.Default.ListCliMotionDto);
            return 0;
        }

        foreach (var m in list)
            _stdout.WriteLine($"  {m.Id,-18} [{m.Category,-10}] {m.DisplayName}: {m.Description}");
        return 0;
    }

    private async Task<int> RunSlideshowRenderAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--quiet", "-q", "--help", "-h" };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--output", "-o", "--ffmpeg" };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintSlideshowHelp(); return 0; }
        if (parsed.Positionals.Count != 1)
            return FailUsage("A single .slidetune project path is required.");

        var settings = _settingsService.Load();
        var ffmpegPath = parsed.GetOption("--ffmpeg") ?? settings.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            _stderr.WriteLine("FFmpeg is not configured. Configure it in TidyMemo or use --ffmpeg <path>.");
            return 2;
        }

        var projectPath = parsed.Positionals[0];
        var outputOverride = parsed.GetOption("--output", "-o");
        var json = parsed.HasFlag("--json");
        var quiet = parsed.HasFlag("--quiet", "-q");

        var started = DateTimeOffset.UtcNow;
        IProgress<SlideshowProgress>? progress = (json || quiet)
            ? null
            : new Progress<SlideshowProgress>(v => _stdout.WriteLine($"[{v.Percentage,6:0.0}%] {v.Message}"));

        var runner = new SlideshowProjectRunner(_projectStore, _slideshowService);
        var result = await runner.RunAsync(projectPath, ffmpegPath, outputOverride, progress, ct);
        var elapsed = DateTimeOffset.UtcNow - started;

        if (json)
        {
            WriteJson(new CliSlideshowResultDto(false, result.Success, result.OutputFile, Path.GetFullPath(projectPath), 0, result.ErrorMessage),
                CliJsonContext.Default.CliSlideshowResultDto);
            return result.Success ? 0 : (ct.IsCancellationRequested ? 130 : 1);
        }

        if (!result.Success)
        {
            _stderr.WriteLine($"Export failed after {elapsed}: {result.ErrorMessage}");
            return ct.IsCancellationRequested ? 130 : 1;
        }

        if (!quiet)
        {
            _stdout.WriteLine($"Created: {result.OutputFile}");
            _stdout.WriteLine($"Elapsed: {elapsed}");
        }
        return 0;
    }

    private async Task<int> RunSlideshowCreateAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--recursive", "-r", "--enhanced-bg", "--no-enhanced-bg", "--prefer-imagemagick",
            "--border", "--shadow", "--dry-run", "--json", "--quiet", "-q", "--help", "-h"
        };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--output", "-o", "--save-project", "--ffmpeg", "--sort", "--resolution",
            "--duration", "--fps", "--quality", "--encoder-preset",
            "--mode", "--bg-type", "--bg-color", "--bg-end-color", "--bg-gradient-dir", "--bg-image",
            "--scale", "--imagemagick", "--border-width", "--border-color",
            "--shadow-x", "--shadow-y", "--shadow-blur", "--shadow-opacity",
            "--transition-mode", "--transition", "--transition-duration",
            "--motion-mode", "--motion", "--motion-intensity", "--motion-easing", "--motion-seed",
            "--audio", "--volume"
        };

        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintSlideshowHelp(); return 0; }
        if (parsed.Positionals.Count == 0)
            return FailUsage("At least one image file or folder path is required.");

        var outputFile = parsed.GetOption("--output", "-o");
        var saveProject = parsed.GetOption("--save-project");
        var dryRun = parsed.HasFlag("--dry-run");
        var json = parsed.HasFlag("--json");
        var quiet = parsed.HasFlag("--quiet", "-q");

        if (string.IsNullOrWhiteSpace(outputFile) && string.IsNullOrWhiteSpace(saveProject))
            return FailUsage("Specify --output <video.mp4> (and/or --save-project <file.slidetune>).");

        var recursive = parsed.HasFlag("--recursive", "-r");
        var imageList = new List<string>();
        var sources = new List<SlideshowSource>();
        foreach (var raw in parsed.Positionals)
        {
            var full = Path.GetFullPath(raw);
            if (Directory.Exists(full))
            {
                sources.Add(new SlideshowSource { Path = full, IncludeSubfolders = recursive });
                imageList.AddRange(_slideshowService.GetImages(full, recursive));
            }
            else if (File.Exists(full) && _slideshowService.IsSupportedImage(full))
            {
                imageList.Add(full);
            }
            else
            {
                _stderr.WriteLine($"Image or folder not found: {raw}");
                return 2;
            }
        }

        imageList = imageList.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (imageList.Count == 0)
        {
            _stderr.WriteLine("No supported slideshow images found.");
            return 1;
        }

        var sortMode = (parsed.GetOption("--sort") ?? "natural").ToLowerInvariant() switch
        {
            "natural" => SlideshowSortMode.NaturalFileName,
            "filename" or "name" => SlideshowSortMode.FileName,
            "exif-date" or "exif" => SlideshowSortMode.ExifDate,
            "file-date" or "date" => SlideshowSortMode.FileDate,
            _ => (SlideshowSortMode?)null
        };
        if (sortMode is null)
            return FailUsage("Invalid --sort mode. Use: natural, filename, exif-date, or file-date.");

        imageList = SortSlideshowImages(imageList, sortMode.Value);

        if (!TryParseResolution(parsed.GetOption("--resolution") ?? "1080p", out var width, out var height))
            return FailUsage("Invalid --resolution. Use: 1080p, 720p, portrait, square, 4k, or WxH (e.g. 1920x1080).");

        if (!parsed.TryGetDouble("--duration", out var duration, 3.0) || duration < 0.1)
            return FailUsage("Invalid --duration (seconds >= 0.1).");
        if (!parsed.TryGetInt("--fps", out var fps, 30) || fps < 1 || fps > 120)
            return FailUsage("Invalid --fps (1..120).");
        if (!parsed.TryGetInt("--quality", out var quality, 18) || quality < 0 || quality > 51)
            return FailUsage("Invalid --quality (CRF 0..51).");
        var encoderPreset = parsed.GetOption("--encoder-preset") ?? "medium";

        var mode = (parsed.GetOption("--mode") ?? "basic").ToLowerInvariant() switch
        {
            "basic" => SlideshowType.Basic,
            "background" or "bg" => SlideshowType.Background,
            _ => (SlideshowType?)null
        };
        if (mode is null) return FailUsage("Invalid --mode. Use: basic or background.");

        var bgType = (parsed.GetOption("--bg-type") ?? "solid").ToLowerInvariant() switch
        {
            "solid" or "color" or "solidcolor" => SlideshowBackgroundType.SolidColor,
            "gradient" => SlideshowBackgroundType.Gradient,
            "image" => SlideshowBackgroundType.Image,
            _ => (SlideshowBackgroundType?)null
        };
        if (bgType is null) return FailUsage("Invalid --bg-type. Use: solid, gradient, or image.");

        var gradDir = (parsed.GetOption("--bg-gradient-dir") ?? "top-to-bottom").ToLowerInvariant() switch
        {
            "top-to-bottom" or "vertical" => SlideshowGradientDirection.TopToBottom,
            "left-to-right" or "horizontal" => SlideshowGradientDirection.LeftToRight,
            "diagonal" => SlideshowGradientDirection.Diagonal,
            "radial" => SlideshowGradientDirection.Radial,
            _ => (SlideshowGradientDirection?)null
        };
        if (gradDir is null) return FailUsage("Invalid --bg-gradient-dir. Use: top-to-bottom, left-to-right, diagonal, or radial.");

        if (!parsed.TryGetDouble("--scale", out var scale, 0.8) || scale < 0.1 || scale > 1.0)
            return FailUsage("Invalid --scale (0.1..1.0).");
        if (!parsed.TryGetInt("--border-width", out var borderWidth, 6))
            return FailUsage("Invalid --border-width.");
        if (!parsed.TryGetInt("--shadow-x", out var shadowX, 12) ||
            !parsed.TryGetInt("--shadow-y", out var shadowY, 12) ||
            !parsed.TryGetInt("--shadow-blur", out var shadowBlur, 18) ||
            !parsed.TryGetDouble("--shadow-opacity", out var shadowOpacity, 0.45))
            return FailUsage("Invalid shadow numeric option.");

        var transitionId = parsed.GetOption("--transition") ?? "fade";
        var transitionModeRaw = parsed.GetOption("--transition-mode")
            ?? (parsed.GetOption("--transition") is not null ? "native" : "none");
        var transitionMode = transitionModeRaw.ToLowerInvariant() switch
        {
            "none" => TransitionMode.None,
            "native" or "single" or "fixed" => TransitionMode.Native,
            "random" => TransitionMode.Random,
            _ => (TransitionMode?)null
        };
        if (transitionMode is null) return FailUsage("Invalid --transition-mode. Use: none, native, or random.");
        if (transitionMode == TransitionMode.Native && TransitionCatalog.Find(transitionId) is null)
            return FailUsage($"Unknown transition '{transitionId}'. Run 'TidyMemo slideshow transitions' to list options.");
        if (!parsed.TryGetDouble("--transition-duration", out var transitionDuration, 0.8))
            return FailUsage("Invalid --transition-duration.");

        var motionId = parsed.GetOption("--motion") ?? "none";
        var motionModeRaw = parsed.GetOption("--motion-mode")
            ?? (parsed.GetOption("--motion") is not null
                ? (motionId.Equals("random", StringComparison.OrdinalIgnoreCase) ? "random" : "preset")
                : "none");
        var motionMode = motionModeRaw.ToLowerInvariant() switch
        {
            "none" => PhotoMotionMode.None,
            "preset" or "fixed" => PhotoMotionMode.Preset,
            "random" => PhotoMotionMode.Random,
            "random-soft" or "soft" => PhotoMotionMode.RandomSoft,
            "random-kenburns" or "kenburns" => PhotoMotionMode.RandomKenBurns,
            _ => (PhotoMotionMode?)null
        };
        if (motionMode is null) return FailUsage("Invalid --motion-mode. Use: none, preset, random, random-soft, or random-kenburns.");
        if (motionMode == PhotoMotionMode.Preset && PhotoMotionCatalog.Find(motionId) is null)
            return FailUsage($"Unknown motion '{motionId}'. Run 'TidyMemo slideshow motions' to list options.");

        var motionIntensity = (parsed.GetOption("--motion-intensity") ?? "normal").ToLowerInvariant() switch
        {
            "subtle" => MotionIntensity.Subtle,
            "normal" => MotionIntensity.Normal,
            "strong" => MotionIntensity.Strong,
            _ => (MotionIntensity?)null
        };
        if (motionIntensity is null) return FailUsage("Invalid --motion-intensity. Use: subtle, normal, or strong.");

        var motionEasing = (parsed.GetOption("--motion-easing") ?? "ease-in-out").ToLowerInvariant() switch
        {
            "linear" => MotionEasing.Linear,
            "ease-in" or "easein" => MotionEasing.EaseIn,
            "ease-out" or "easeout" => MotionEasing.EaseOut,
            "ease-in-out" or "easeinout" => MotionEasing.EaseInOut,
            _ => (MotionEasing?)null
        };
        if (motionEasing is null) return FailUsage("Invalid --motion-easing. Use: linear, ease-in, ease-out, or ease-in-out.");
        if (!parsed.TryGetInt("--motion-seed", out var motionSeed, 1))
            return FailUsage("Invalid --motion-seed.");

        var audioFile = parsed.GetOption("--audio");
        if (!parsed.TryGetDouble("--volume", out var volume, 0.6) || volume < 0 || volume > 1)
            return FailUsage("Invalid --volume (0.0..1.0).");

        var enhancedBg = !parsed.HasFlag("--no-enhanced-bg");
        var preferImageMagick = parsed.HasFlag("--prefer-imagemagick");
        var imageMagickPath = parsed.GetOption("--imagemagick") ?? "magick";
        var bgColor = parsed.GetOption("--bg-color") ?? "#000000";
        var bgEndColor = parsed.GetOption("--bg-end-color") ?? "#303060";
        var bgImage = parsed.GetOption("--bg-image");
        var borderColor = parsed.GetOption("--border-color") ?? "#FFFFFF";
        var enableBorder = parsed.HasFlag("--border") || parsed.GetOption("--border-width") is not null;
        var enableShadow = parsed.HasFlag("--shadow");

        if (!string.IsNullOrWhiteSpace(saveProject) && !dryRun)
        {
            var fullProjectPath = Path.GetFullPath(saveProject);
            var project = new SlideshowProject
            {
                Name = Path.GetFileNameWithoutExtension(fullProjectPath),
                Sources = sources.Select(s => new SlideshowSource
                {
                    Path = SlideshowProjectPaths.ToStoredPath(s.Path, fullProjectPath) ?? s.Path,
                    IncludeSubfolders = s.IncludeSubfolders
                }).ToList(),
                Slides = imageList.Select(p => new SlideshowSlide
                {
                    Path = SlideshowProjectPaths.ToStoredPath(p, fullProjectPath) ?? p
                }).ToList(),
                Presentation = new SlideshowPresentationSettings
                {
                    Width = width, Height = height, ImageDuration = duration, SortMode = sortMode.Value,
                    IncludeSubfolders = recursive, Type = mode.Value, BackgroundType = bgType.Value,
                    BackgroundColor = bgColor, GradientEndColor = bgEndColor, GradientDirection = gradDir.Value,
                    BackgroundImage = SlideshowProjectPaths.ToStoredPath(bgImage, fullProjectPath),
                    ImageScaling = scale, EnableBorder = enableBorder, BorderWidth = borderWidth,
                    BorderColor = borderColor, EnableShadow = enableShadow, ShadowOffsetX = shadowX,
                    ShadowOffsetY = shadowY, ShadowBlur = shadowBlur, ShadowOpacity = shadowOpacity,
                    UseEnhancedBackgroundProcessing = enhancedBg, PreferImageMagick = preferImageMagick,
                    ImageMagickPath = imageMagickPath, TransitionMode = transitionMode.Value,
                    TransitionId = transitionId, TransitionDuration = transitionDuration,
                    MotionMode = motionMode.Value, MotionId = motionId, MotionIntensity = motionIntensity.Value,
                    MotionEasing = motionEasing.Value, RandomSeed = motionSeed
                },
                Audio = new SlideshowAudioSettings
                {
                    Path = SlideshowProjectPaths.ToStoredPath(audioFile, fullProjectPath),
                    Volume = volume
                },
                Export = new SlideshowExportSettings
                {
                    OutputFile = SlideshowProjectPaths.ToStoredPath(outputFile, fullProjectPath),
                    FrameRate = fps, Quality = quality, EncoderPreset = encoderPreset
                }
            };
            await _projectStore.SaveAsync(fullProjectPath, project, ct);
            if (!json && !quiet) _stdout.WriteLine($"Saved project: {fullProjectPath}");
        }

        if (dryRun || string.IsNullOrWhiteSpace(outputFile))
        {
            var dryDto = new CliSlideshowResultDto(dryRun, true, outputFile, saveProject, imageList.Count, null);
            if (json) WriteJson(dryDto, CliJsonContext.Default.CliSlideshowResultDto);
            else if (!quiet) _stdout.WriteLine($"Slideshow ready ({imageList.Count} image(s), {width}x{height} @ {fps}fps).");
            return 0;
        }

        var settings = _settingsService.Load();
        var ffmpegPath = parsed.GetOption("--ffmpeg") ?? settings.FfmpegPath;
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            _stderr.WriteLine("FFmpeg is not configured. Run 'TidyMemo config setup-ffmpeg' or pass --ffmpeg <path>.");
            return 2;
        }

        IProgress<SlideshowProgress>? progress = (json || quiet)
            ? null
            : new Progress<SlideshowProgress>(v => _stdout.WriteLine($"[{v.Percentage,6:0.0}%] {v.Message}"));

        var result = await _slideshowService.CreateAsync(new SlideshowOptions
        {
            Images = imageList, OutputFile = Path.GetFullPath(outputFile), FfmpegPath = ffmpegPath,
            AudioFile = audioFile, ImageDuration = duration, FrameRate = fps,
            Width = width, Height = height, Quality = quality, EncoderPreset = encoderPreset,
            Volume = volume, Type = mode.Value, BackgroundType = bgType.Value,
            BackgroundColor = bgColor, GradientEndColor = bgEndColor, GradientDirection = gradDir.Value,
            BackgroundImage = bgImage, ImageScaling = scale, UseEnhancedBackgroundProcessing = enhancedBg,
            EnableBorder = enableBorder, BorderWidth = borderWidth, BorderColor = borderColor,
            EnableShadow = enableShadow, ShadowOffsetX = shadowX, ShadowOffsetY = shadowY,
            ShadowBlur = shadowBlur, ShadowOpacity = shadowOpacity,
            PreferImageMagick = preferImageMagick, ImageMagickPath = imageMagickPath,
            TransitionMode = transitionMode.Value, TransitionId = transitionId, TransitionDuration = transitionDuration,
            MotionMode = motionMode.Value, MotionId = motionId, MotionIntensity = motionIntensity.Value,
            MotionEasing = motionEasing.Value, RandomSeed = motionSeed
        }, progress, ct);

        if (json)
        {
            WriteJson(new CliSlideshowResultDto(false, result.Success, result.OutputFile, saveProject, imageList.Count, result.ErrorMessage),
                CliJsonContext.Default.CliSlideshowResultDto);
        }
        else if (!result.Success)
        {
            _stderr.WriteLine($"Export failed: {result.ErrorMessage}");
        }
        else if (!quiet)
        {
            _stdout.WriteLine($"Created: {result.OutputFile}");
        }

        return result.Success ? 0 : (ct.IsCancellationRequested ? 130 : 1);
    }

    // ══════════════════════════════════════════════════════════════════════
    // 5. CONFIG (Settings, FFmpeg & ExifTool setup)
    // ══════════════════════════════════════════════════════════════════════

    private async Task<int> RunConfigCommandAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h")
        {
            PrintConfigHelp();
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        return sub switch
        {
            "show" => RunConfigShow(rest),
            "set" => RunConfigSet(rest),
            "setup-ffmpeg" or "download-ffmpeg" => await RunConfigSetupFfmpegAsync(rest, ct),
            "setup-exiftool" or "download-exiftool" => await RunConfigSetupExifToolAsync(rest, ct),
            _ => FailUsage($"Unknown config subcommand: {sub}. Use show, set, setup-ffmpeg, or setup-exiftool.")
        };
    }

    private int RunConfigShow(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintConfigHelp(); return 0; }

        var dto = BuildConfigDto(_settingsService.Load());
        if (parsed.HasFlag("--json"))
        {
            WriteJson(dto, CliJsonContext.Default.CliConfigDto);
            return 0;
        }

        _stdout.WriteLine($"Language:               {dto.Language}");
        _stdout.WriteLine($"Theme:                  {dto.ThemeVariant}");
        _stdout.WriteLine($"FFmpeg:                 {(string.IsNullOrEmpty(dto.FfmpegPath) ? "(not set)" : dto.FfmpegPath)} [{(dto.IsFfmpegConfigured ? "OK" : "missing")}]");
        _stdout.WriteLine($"ExifTool:               {(string.IsNullOrEmpty(dto.ExifToolPath) ? "(not set)" : dto.ExifToolPath)} [{(dto.IsExifToolConfigured ? "OK" : "missing")}]");
        _stdout.WriteLine($"ExifTool cache:         {dto.ExifToolCacheDirectory}");
        _stdout.WriteLine($"ExifTool backups:       {dto.ExifToolCreateBackups}");
        _stdout.WriteLine($"ExifTool preserve -P:   {dto.ExifToolPreserveModifyDate}");
        _stdout.WriteLine($"Video output subfolder: {dto.OutputSubfolderName}");
        _stdout.WriteLine($"Video toolkit enabled:  {dto.IsVideoCompressionEnabled}");
        return 0;
    }

    private int RunConfigSet(string[] args)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        var opts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--ffmpeg", "--exiftool", "--output-subfolder", "--theme", "--language",
            "--exiftool-backups", "--exiftool-preserve-date", "--video-enabled"
        };
        if (!CliParsedArgs.TryParse(args, flags, opts, out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintConfigHelp(); return 0; }

        var settings = _settingsService.Load();
        if (parsed.GetOption("--ffmpeg") is { } ff) settings.FfmpegPath = ff;
        if (parsed.GetOption("--exiftool") is { } et) settings.ExifToolPath = et;
        if (parsed.GetOption("--output-subfolder") is { } sub) settings.OutputSubfolderName = sub;
        if (parsed.GetOption("--language") is { } lang)
        {
            var normalizedLang = lang.Trim().ToLowerInvariant();
            if (normalizedLang is not ("auto" or "fr" or "en"))
                return FailUsage("Invalid --language. Use: auto, fr, or en.");
            settings.Language = normalizedLang;
        }
        if (parsed.GetOption("--theme") is { } theme)
        {
            if (!theme.Equals("dark", StringComparison.OrdinalIgnoreCase) && !theme.Equals("light", StringComparison.OrdinalIgnoreCase))
                return FailUsage("Invalid --theme. Use: dark or light.");
            settings.ThemeVariant = char.ToUpperInvariant(theme[0]) + theme[1..].ToLowerInvariant();
        }
        if (!parsed.TryGetBoolOption("--exiftool-backups", out var backups)) return FailUsage("Invalid --exiftool-backups (true|false).");
        if (backups.HasValue) settings.ExifToolCreateBackups = backups.Value;
        if (!parsed.TryGetBoolOption("--exiftool-preserve-date", out var preserve)) return FailUsage("Invalid --exiftool-preserve-date (true|false).");
        if (preserve.HasValue) settings.ExifToolPreserveModifyDate = preserve.Value;
        if (!parsed.TryGetBoolOption("--video-enabled", out var videoEnabled)) return FailUsage("Invalid --video-enabled (true|false).");
        if (videoEnabled.HasValue) settings.IsVideoCompressionEnabled = videoEnabled.Value;

        _settingsService.Save(settings);
        var dto = BuildConfigDto(settings);
        if (parsed.HasFlag("--json")) WriteJson(dto, CliJsonContext.Default.CliConfigDto);
        else _stdout.WriteLine("Configuration updated.");
        return 0;
    }

    private async Task<int> RunConfigSetupFfmpegAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintConfigHelp(); return 0; }

        var json = parsed.HasFlag("--json");
        if (!json) _stdout.WriteLine($"Downloading FFmpeg for {_ffmpegDownloader.PlatformDescription}...");
        var path = await _ffmpegDownloader.DownloadAsync(null, ct);
        var settings = _settingsService.Load();
        settings.FfmpegPath = path;
        settings.IsVideoCompressionEnabled = true;
        _settingsService.Save(settings);

        if (json) WriteJson(BuildConfigDto(settings), CliJsonContext.Default.CliConfigDto);
        else _stdout.WriteLine($"FFmpeg installed at: {path}");
        return 0;
    }

    private async Task<int> RunConfigSetupExifToolAsync(string[] args, CancellationToken ct)
    {
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--detect", "--json", "--help", "-h" };
        if (!CliParsedArgs.TryParse(args, flags, new HashSet<string>(), out var parsed, out var err))
            return FailUsage(err!);
        if (parsed.HasFlag("--help", "-h")) { PrintConfigHelp(); return 0; }

        var json = parsed.HasFlag("--json");
        string? path;
        if (parsed.HasFlag("--detect"))
        {
            path = _exifToolDownloader.TryFindCachedOrSystemExifTool();
            if (string.IsNullOrWhiteSpace(path))
            {
                _stderr.WriteLine("No cached or system ExifTool installation found. Run without --detect to download from manifest.");
                return 1;
            }
        }
        else
        {
            if (!json) _stdout.WriteLine($"Downloading verified ExifTool {_exifToolDownloader.ManifestVersion}...");
            path = await _exifToolDownloader.EnsureDownloadedAsync(null, ct);
        }

        var settings = _settingsService.Load();
        settings.ExifToolPath = path;
        _settingsService.Save(settings);

        if (json) WriteJson(BuildConfigDto(settings), CliJsonContext.Default.CliConfigDto);
        else _stdout.WriteLine($"ExifTool configured at: {path}");
        return 0;
    }

    // ══════════════════════════════════════════════════════════════════════
    // Helpers & Usage Documentation
    // ══════════════════════════════════════════════════════════════════════

    private CliConfigDto BuildConfigDto(AppSettings s) => new(
        string.IsNullOrWhiteSpace(s.Language) ? "auto" : s.Language,
        string.IsNullOrWhiteSpace(s.ThemeVariant) ? "Dark" : s.ThemeVariant,
        s.FfmpegPath,
        !string.IsNullOrWhiteSpace(s.FfmpegPath) && File.Exists(s.FfmpegPath),
        s.ExifToolPath,
        !string.IsNullOrWhiteSpace(s.ExifToolPath) && File.Exists(s.ExifToolPath),
        _exifToolDownloader.GetCacheRoot(),
        s.ExifToolCreateBackups,
        s.ExifToolPreserveModifyDate,
        s.OutputSubfolderName,
        s.IsVideoCompressionEnabled);

    private string[] DiscoverImageFiles(IReadOnlyList<string> paths, bool recursive)
    {
        var results = new List<string>();
        foreach (var raw in paths)
        {
            var full = Path.GetFullPath(raw);
            if (Directory.Exists(full))
                results.AddRange(_folderService.GetImageFiles(full, recursive));
            else if (File.Exists(full))
                results.Add(full);
        }
        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private string[] DiscoverVideoFiles(IReadOnlyList<string> paths, bool recursive)
    {
        var results = new List<string>();
        foreach (var raw in paths)
        {
            var full = Path.GetFullPath(raw);
            if (Directory.Exists(full))
                results.AddRange(_videoService.GetVideoFiles(new[] { full }, recursive));
            else if (File.Exists(full) && _videoService.IsSupportedVideo(full))
                results.Add(full);
        }
        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private List<string> SortSlideshowImages(List<string> paths, SlideshowSortMode mode) => mode switch
    {
        SlideshowSortMode.ExifDate => paths.OrderBy(p => SafeExifDate(p) ?? File.GetCreationTime(p)).ToList(),
        SlideshowSortMode.FileDate => paths.OrderBy(File.GetCreationTime).ToList(),
        SlideshowSortMode.FileName => paths.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList(),
        _ => paths.OrderBy(p => Regex.Replace(Path.GetFileName(p), "[0-9]+", m => m.Value.PadLeft(20, '0')), StringComparer.OrdinalIgnoreCase).ToList()
    };

    private DateTime? SafeExifDate(string path)
    {
        try { return _exifService.GetDateFromExif(path); }
        catch { return null; }
    }

    private static bool TryParseResolution(string value, out int width, out int height)
    {
        switch (value.ToLowerInvariant())
        {
            case "1080p" or "fullhd" or "fhd": width = 1920; height = 1080; return true;
            case "720p" or "hd": width = 1280; height = 720; return true;
            case "portrait" or "1080p-portrait": width = 1080; height = 1920; return true;
            case "square": width = 1080; height = 1080; return true;
            case "4k" or "uhd": width = 3840; height = 2160; return true;
            default:
                var parts = value.Split('x', 'X');
                if (parts.Length == 2 &&
                    int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width) &&
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height) &&
                    width >= 64 && height >= 64)
                    return true;
                width = height = 0;
                return false;
        }
    }

    private void WriteJson<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        _stdout.WriteLine(JsonSerializer.Serialize(value, typeInfo));
    }

    private int FailUsage(string message)
    {
        _stderr.WriteLine(message);
        return 2;
    }

    private void PrintCommandHelp(string command)
    {
        switch (command.ToLowerInvariant())
        {
            case "images" or "rename": PrintImagesHelp(); break;
            case "exif" or "gps": PrintExifHelp(); break;
            case "video" or "videos": PrintVideoHelp(); break;
            case "slideshow" or "slidetune": PrintSlideshowHelp(); break;
            case "config" or "settings": PrintConfigHelp(); break;
            default: PrintRootHelp(); break;
        }
    }

    public void PrintRootHelp()
    {
        _stdout.WriteLine("TidyMemo: Local Photo & Video Studio (GUI & CLI)");
        _stdout.WriteLine();
        _stdout.WriteLine("Usage:");
        _stdout.WriteLine("  TidyMemo                                     Launch the Studio graphical interface");
        _stdout.WriteLine("  TidyMemo <command> <subcommand> [options]    Run a CLI workflow");
        _stdout.WriteLine("  TidyMemo <project.slidetune> [options]       Render a SlideTune project (legacy alias)");
        _stdout.WriteLine();
        _stdout.WriteLine("Commands:");
        _stdout.WriteLine("  images      Rename & organize photos from dates/EXIF metadata, explore EXIF tokens");
        _stdout.WriteLine("  exif        Inspect & edit EXIF/IPTC/XMP/GPS tags, sync GPX/KML/NMEA tracks, manage favorites");
        _stdout.WriteLine("  video       Compress, speed up, convert, or export GIFs from videos");
        _stdout.WriteLine("  slideshow   Render .slidetune projects or create MP4 slideshows directly");
        _stdout.WriteLine("  config      Show/update settings, download or detect FFmpeg & ExifTool");
        _stdout.WriteLine();
        _stdout.WriteLine("Global options: --help (-h), --version (-V), --json, --dry-run, --quiet (-q)");
        _stdout.WriteLine("Exit codes:     0=success, 1=runtime error, 2=usage/config error, 130=cancelled");
        _stdout.WriteLine("Run 'TidyMemo <command> --help' for details on each command.");
    }

    private void PrintImagesHelp()
    {
        _stdout.WriteLine("TidyMemo images: Photo Renaming, Folder Organization & EXIF Token Explorer");
        _stdout.WriteLine("  TidyMemo images preview <paths...> [options]");
        _stdout.WriteLine("  TidyMemo images rename  <paths...> [options] [--dry-run]");
        _stdout.WriteLine("  TidyMemo images exif-tokens <paths...> [--recursive] [--json]");
        _stdout.WriteLine("  TidyMemo images patterns [--json]");
        _stdout.WriteLine("Options: --recursive (-r), --date-source taken|created|modified, --pattern <name|tokens>,");
        _stdout.WriteLine("         --custom-date-format <fmt>, --organize, --folder-pattern \"%year%/%month%\", --json, --quiet");
    }

    private void PrintVideoHelp()
    {
        _stdout.WriteLine("TidyMemo video: Batch Video Toolkit");
        _stdout.WriteLine("  TidyMemo video compress <paths...> [--preset balanced] [--codec default|h264|h265] [--crf 0-51] [--encoder-preset medium]");
        _stdout.WriteLine("  TidyMemo video speed    <paths...> --factor <1..100>");
        _stdout.WriteLine("  TidyMemo video convert  <paths...> --format mp4|mkv|mov|webm|avi");
        _stdout.WriteLine("  TidyMemo video gif      <paths...> [--width 640] [--fps 12] [--speed <factor>]");
        _stdout.WriteLine("  TidyMemo video presets  [--json]");
        _stdout.WriteLine("Common:  --recursive (-r), --output-subfolder Final, --suffix <str> | --no-suffix, --ffmpeg <path>, --dry-run, --json");
    }

    private void PrintSlideshowHelp()
    {
        _stdout.WriteLine("TidyMemo slideshow: SlideTune Slideshow Renderer & Creator");
        _stdout.WriteLine("  TidyMemo slideshow render <project.slidetune> [--output <video.mp4>] [--ffmpeg <path>]");
        _stdout.WriteLine("  TidyMemo slideshow create <paths...> --output <video.mp4> [--save-project <file.slidetune>] [options]");
        _stdout.WriteLine("  TidyMemo slideshow transitions [--json]");
        _stdout.WriteLine("  TidyMemo slideshow motions     [--json]");
        _stdout.WriteLine("Options: --recursive, --sort natural|filename|exif-date|file-date, --resolution 1080p|720p|portrait|square|4k|WxH,");
        _stdout.WriteLine("         --duration 3, --fps 30, --quality 18, --encoder-preset medium, --mode basic|background,");
        _stdout.WriteLine("         --bg-type solid|gradient|image, --bg-color #000000, --bg-end-color #303060, --bg-gradient-dir ..., --bg-image <file>,");
        _stdout.WriteLine("         --scale 0.8, --border [--border-width 6 --border-color #FFFFFF], --shadow [--shadow-x/y/blur/opacity],");
        _stdout.WriteLine("         --transition-mode none|native|random, --transition <id>, --transition-duration 0.8,");
        _stdout.WriteLine("         --motion-mode none|preset|random|random-soft|random-kenburns, --motion <id>, --motion-intensity subtle|normal|strong,");
        _stdout.WriteLine("         --motion-easing linear|ease-in|ease-out|ease-in-out, --motion-seed 1, --audio <file>, --volume 0.6");
    }

    private void PrintConfigHelp()
    {
        _stdout.WriteLine("TidyMemo config: Settings & Local Toolchains");
        _stdout.WriteLine("  TidyMemo config show [--json]");
        _stdout.WriteLine("  TidyMemo config set [--ffmpeg <path>] [--exiftool <path>] [--output-subfolder <name>] [--theme dark|light] [--language auto|fr|en]");
        _stdout.WriteLine("                      [--exiftool-backups true|false] [--exiftool-preserve-date true|false] [--video-enabled true|false]");
        _stdout.WriteLine("  TidyMemo config setup-ffmpeg");
        _stdout.WriteLine("  TidyMemo config setup-exiftool [--detect]");
    }
}
