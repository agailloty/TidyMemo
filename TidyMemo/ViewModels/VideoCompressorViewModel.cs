using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.ViewModels;

public partial class VideoCompressorViewModel : ViewModelBase
{
    private readonly VideoCompressorService _compressorService;
    private readonly IDialogService _dialogService;
    private readonly SettingsViewModel _settings;
    private CancellationTokenSource? _cts;

    // ── Observable properties ────────────────────────────────────────────────

    [ObservableProperty]
    private VideoCompressionPreset _selectedPreset = null!;

    [ObservableProperty]
    private VideoCodecOption _selectedVideoCodec = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdvancedCompressionMode))]
    private bool _useAdvancedCompressionSettings;

    [ObservableProperty]
    private int _customCrf = 30;

    [ObservableProperty]
    private string _customFfmpegPreset = "medium";

    [ObservableProperty]
    private bool _usePostfix = true;

    [ObservableProperty]
    private string _postfix = "V";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _isRunning;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private int _processedCount;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private bool _includeSubfolders;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompressionMode))]
    [NotifyPropertyChangedFor(nameof(IsAdvancedCompressionMode))]
    [NotifyPropertyChangedFor(nameof(IsSpeedMode))]
    [NotifyPropertyChangedFor(nameof(IsConvertMode))]
    [NotifyPropertyChangedFor(nameof(IsGifMode))]
    [NotifyPropertyChangedFor(nameof(ActionButtonText))]
    private VideoProcessingOperationOption _selectedOperation = null!;

    [ObservableProperty]
    private double _speedMultiplier = 2;

    [ObservableProperty]
    private string _outputFormat = "mp4";

    [ObservableProperty]
    private int _gifWidth = 640;

    [ObservableProperty]
    private int _gifFps = 12;

    // ── Studio Panel Visibility & Inspector Tabs ─────────────────────────────
    [ObservableProperty]
    private bool _showPresetsPanel = true;

    [ObservableProperty]
    private bool _showInspectorPanel = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorVideoTab))]
    [NotifyPropertyChangedFor(nameof(IsInspectorAdvancedTab))]
    [NotifyPropertyChangedFor(nameof(IsInspectorOutputTab))]
    private int _inspectorTabIndex;

    public bool IsInspectorVideoTab => InspectorTabIndex == 0;
    public bool IsInspectorAdvancedTab => InspectorTabIndex == 1;
    public bool IsInspectorOutputTab => InspectorTabIndex == 2;

    // ── Collections ──────────────────────────────────────────────────────────

    public ObservableCollection<DirectoryInfo> Folders { get; } = new();
    public ObservableCollection<VideoCompressionJobViewModel> Jobs { get; } = new();
    public IReadOnlyList<VideoCompressionPreset> Presets { get; private set; }
    public IReadOnlyList<VideoCodecOption> VideoCodecs { get; private set; }
    public IReadOnlyList<string> FfmpegPresets { get; } = new[]
    {
        "ultrafast", "superfast", "veryfast", "faster", "fast", "medium",
        "slow", "slower", "veryslow", "placebo"
    };
    public IReadOnlyList<VideoProcessingOperationOption> Operations { get; private set; }
    public IReadOnlyList<double> SpeedMultipliers { get; } = new[] { 1.25, 1.5, 2, 3, 4 };
    public IReadOnlyList<string> OutputFormats { get; } = new[] { "mp4", "mkv", "mov", "webm", "avi" };
    public IReadOnlyList<int> GifWidths { get; } = new[] { 320, 480, 640, 800 };
    public IReadOnlyList<int> GifFrameRates { get; } = new[] { 8, 10, 12, 15, 20 };

    // ── Commands ─────────────────────────────────────────────────────────────

    public ICommand AddFolderCommand { get; }
    public ICommand AddFileCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand RemoveJobCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand OpenFfmpegSettingsCommand { get; }
    public ICommand SelectOperationCommand { get; }
    public ICommand SelectPresetCommand { get; }
    public ICommand SelectInspectorTabCommand { get; }

    // ── Computed ─────────────────────────────────────────────────────────────

    public bool CanStart => Jobs.Count > 0 && !IsRunning && IsFfmpegConfigured;
    public bool CanClear => !IsRunning && (Jobs.Count > 0 || Folders.Count > 0 || !string.IsNullOrEmpty(StatusMessage));
    public bool IsFfmpegConfigured => _settings.IsFfmpegConfigured;
    public SettingsViewModel Settings => _settings;
    public bool IsCompressionMode => SelectedOperation?.Operation == VideoProcessingOperation.Compress;
    public bool IsAdvancedCompressionMode => IsCompressionMode && UseAdvancedCompressionSettings;
    public bool IsSpeedMode => SelectedOperation?.Operation is
        VideoProcessingOperation.SpeedUp or VideoProcessingOperation.SpeedUpAndExportGif;
    public bool IsConvertMode => SelectedOperation?.Operation == VideoProcessingOperation.Convert;
    public bool IsGifMode => SelectedOperation?.Operation is
        VideoProcessingOperation.ExportGif or VideoProcessingOperation.SpeedUpAndExportGif;
    public string ActionButtonText => SelectedOperation?.Operation switch
    {
        VideoProcessingOperation.SpeedUp => LocalizationService.Instance.Get("Video.Action.SpeedUp"),
        VideoProcessingOperation.Convert => LocalizationService.Instance.Get("Video.Action.Convert"),
        VideoProcessingOperation.ExportGif => LocalizationService.Instance.Get("Video.Action.ExportGif"),
        VideoProcessingOperation.SpeedUpAndExportGif => LocalizationService.Instance.Get("Video.Action.SpeedGif"),
        _ => Jobs.Count > 0
            ? LocalizationService.Instance.Format("Video.Action.CompressCount", Jobs.Count)
            : LocalizationService.Instance.Get("Video.Action.Compress")
    };

    public string QueueSummaryText
    {
        get
        {
            if (Jobs.Count == 0) return LocalizationService.Instance.Get("Video.QueueEmpty");
            var done = Jobs.Count(j => j.Status == VideoCompressionJobStatus.Done);
            var totalIn = Jobs.Where(j => j.InputSize > 0).Sum(j => j.InputSize);
            var totalOut = Jobs.Where(j => j.OutputSize > 0).Sum(j => j.OutputSize);
            if (done > 0 && totalIn > 0 && totalOut > 0)
            {
                var saved = Math.Max(0, totalIn - totalOut);
                var pct = (1.0 - (double)totalOut / totalIn) * 100;
                return LocalizationService.Instance.Format("Video.QueueStats", Jobs.Count, done, pct, saved / 1_000_000.0);
            }
            return LocalizationService.Instance.Format("Video.QueueReady", Jobs.Count);
        }
    }

    public string SampleOutputPreview
    {
        get
        {
            var sampleInput = Jobs.FirstOrDefault()?.InputPath ?? "ma_video.mp4";
            var baseName = Path.GetFileNameWithoutExtension(sampleInput);
            var ext = GetOutputExtension(sampleInput);
            var suffix = UsePostfix ? GetOutputSuffix() : string.Empty;
            return $"{baseName}{suffix}{ext}";
        }
    }

    public string OutputSubfolderDisplay =>
        string.IsNullOrWhiteSpace(_settings.OutputSubfolderName) ? "Final" : _settings.OutputSubfolderName;

    // ── Constructor ──────────────────────────────────────────────────────────

    public VideoCompressorViewModel(
        VideoCompressorService compressorService,
        IDialogService dialogService,
        SettingsViewModel settings,
        Action openFfmpegSettings)
    {
        _compressorService = compressorService;
        _dialogService = dialogService;
        _settings = settings;

        Presets = BuildPresets();
        _selectedPreset = Presets[0]; // FFmpeg encoder defaults
        VideoCodecs = BuildVideoCodecs();
        _selectedVideoCodec = VideoCodecs[0]; // Preserve every existing preset's behavior
        Operations = BuildOperations();
        _selectedOperation = Operations[0];

        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync);
        AddFileCommand = new AsyncRelayCommand(AddFileAsync);
        RemoveFolderCommand = new RelayCommand<DirectoryInfo>(RemoveFolder);
        RemoveJobCommand = new RelayCommand<VideoCompressionJobViewModel>(job => { if (job is not null) Jobs.Remove(job); });
        StartCommand = new AsyncRelayCommand(StartCompressionAsync, () => CanStart);
        CancelCommand = new RelayCommand(CancelCompression, () => IsRunning);
        ClearCommand = new RelayCommand(Clear, () => CanClear);
        OpenFfmpegSettingsCommand = new RelayCommand(openFfmpegSettings);
        SelectOperationCommand = new RelayCommand<VideoProcessingOperationOption>(op => { if (op is not null) SelectedOperation = op; });
        SelectPresetCommand = new RelayCommand<VideoCompressionPreset>(preset =>
        {
            if (preset is null) return;
            SelectedPreset = preset;
            foreach (var job in Jobs.Where(j => j.IsPresetEditable))
                job.SelectedPreset = preset;
        });
        SelectInspectorTabCommand = new RelayCommand<string>(tab =>
        {
            if (int.TryParse(tab, out var idx)) InspectorTabIndex = idx;
        });

        Folders.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanClear));
            ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
            ((RelayCommand)ClearCommand).NotifyCanExecuteChanged();
        };

        Jobs.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanClear));
            OnPropertyChanged(nameof(ActionButtonText));
            OnPropertyChanged(nameof(QueueSummaryText));
            OnPropertyChanged(nameof(SampleOutputPreview));
            ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
            ((RelayCommand)ClearCommand).NotifyCanExecuteChanged();
        };

        _settings.PropertyChanged += OnSettingsPropertyChanged;
        LocalizationService.Instance.LanguageChanged += (_, _) => RefreshLocalizedCollections();
    }

    private void RefreshLocalizedCollections()
    {
        var currentOp = SelectedOperation?.Operation ?? VideoProcessingOperation.Compress;
        var currentCodec = SelectedVideoCodec?.FfmpegEncoder;
        var currentPresetIndex = Presets is not null ? Math.Max(0, Presets.ToList().IndexOf(SelectedPreset)) : 0;

        Operations = BuildOperations();
        VideoCodecs = BuildVideoCodecs();
        Presets = BuildPresets();

        OnPropertyChanged(nameof(Operations));
        OnPropertyChanged(nameof(VideoCodecs));
        OnPropertyChanged(nameof(Presets));

        SelectedOperation = Operations.FirstOrDefault(o => o.Operation == currentOp) ?? Operations[0];
        SelectedVideoCodec = VideoCodecs.FirstOrDefault(c => c.FfmpegEncoder == currentCodec) ?? VideoCodecs[0];
        SelectedPreset = Presets[Math.Min(currentPresetIndex, Presets.Count - 1)];

        OnPropertyChanged(nameof(ActionButtonText));
        OnPropertyChanged(nameof(QueueSummaryText));
    }

    // ── Command implementations ───────────────────────────────────────────────

    private async Task AddFolderAsync()
    {
        var path = await _dialogService.ShowFolderBrowserDialogAsync();
        if (!string.IsNullOrEmpty(path))
        {
            var dir = new DirectoryInfo(path);
            if (Folders.All(f => f.FullName != dir.FullName))
            {
                Folders.Add(dir);
                ScanAndAddJobs(dir);
            }
        }
    }

    private async Task AddFileAsync()
    {
        var path = await _dialogService.ShowFilePickerAsync(
            "Select a video",
            new[] { "*.mp4", "*.mov", "*.avi", "*.mkv", "*.wmv", "*.flv", "*.m4v", "*.webm" });

        if (!string.IsNullOrWhiteSpace(path) && _compressorService.IsSupportedVideo(path))
            AddJob(path);
    }

    private void RemoveFolder(DirectoryInfo? folder)
    {
        if (folder is null) return;
        Folders.Remove(folder);
        var prefix = folder.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        var toRemove = Jobs
            .Where(j => j.InputPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var job in toRemove)
            Jobs.Remove(job);
    }

    private void ScanAndAddJobs(DirectoryInfo folder)
    {
        var files = _compressorService.GetVideoFiles(new[] { folder.FullName }, IncludeSubfolders);
        foreach (var file in files)
            AddJob(file);
    }

    private void AddJob(string file)
    {
        if (Jobs.Any(j => j.InputPath.Equals(file, StringComparison.OrdinalIgnoreCase)))
            return;

        var info = new FileInfo(file);
        Jobs.Add(new VideoCompressionJobViewModel
        {
            InputFilename = info.Name,
            InputPath = file,
            Presets = Presets,
            SelectedPreset = SelectedPreset
        });
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsViewModel.OutputSubfolderName))
        {
            OnPropertyChanged(nameof(OutputSubfolderDisplay));
            return;
        }
        if (args.PropertyName is not nameof(SettingsViewModel.FfmpegPath)) return;
        OnPropertyChanged(nameof(IsFfmpegConfigured));
        OnPropertyChanged(nameof(CanStart));
        ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
    }

    private async Task StartCompressionAsync()
    {
        if (string.IsNullOrEmpty(_settings.FfmpegPath) || Jobs.Count == 0) return;

        _cts = new CancellationTokenSource();
        IsRunning = true;

        var outputSubfolder = string.IsNullOrWhiteSpace(_settings.OutputSubfolderName)
            ? "Final"
            : _settings.OutputSubfolderName;

        // Compute output paths and reset statuses
        foreach (var job in Jobs)
        {
            var baseName = Path.GetFileNameWithoutExtension(job.InputPath);
            var ext = GetOutputExtension(job.InputPath);
            var suffix = UsePostfix ? GetOutputSuffix() : string.Empty;
            var outName = $"{baseName}{suffix}{ext}";
            if (string.Equals(outName, job.InputFilename, StringComparison.OrdinalIgnoreCase))
                outName = $"{baseName}_output{ext}";
            var inputDir = new FileInfo(job.InputPath).DirectoryName ?? string.Empty;
            job.OutputFilename = outName;
            job.OutputPath = Path.Combine(inputDir, outputSubfolder, outName);
            job.InputSize = 0;
            job.OutputSize = 0;
            job.ErrorMessage = null;
            job.Status = VideoCompressionJobStatus.Queued;
        }

        TotalCount = Jobs.Count;
        ProcessedCount = 0;
        StatusMessage = $"0 / {TotalCount} files processed";

        // Process each job sequentially
        for (var i = 0; i < Jobs.Count; i++)
        {
            if (_cts.IsCancellationRequested) break;

            var job = Jobs[i];
            job.Status = VideoCompressionJobStatus.Processing;
            StatusMessage = $"Processing {job.InputFilename}...";

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(job.OutputPath)!);

                var progressReporter = new Progress<string>(line =>
                    StatusMessage = $"[{job.InputFilename}] {line}");

                var result = await _compressorService.ProcessAsync(
                    job.InputPath,
                    job.OutputPath,
                    new VideoProcessingOptions
                    {
                        Operation = SelectedOperation.Operation,
                        CompressionPreset = GetCompressionPreset(job),
                        SpeedMultiplier = Math.Clamp(SpeedMultiplier, 1, 100),
                        OutputFormat = OutputFormat,
                        GifWidth = GifWidth,
                        GifFps = GifFps
                    },
                    _settings.FfmpegPath,
                    progressReporter,
                    _cts.Token);

                if (result.Success)
                {
                    job.InputSize = result.InputSize;
                    job.OutputSize = result.OutputSize;
                    job.Status = VideoCompressionJobStatus.Done;
                }
                else
                {
                    job.ErrorMessage = result.ErrorMessage;
                    job.Status = VideoCompressionJobStatus.Failed;
                }
            }
            catch (OperationCanceledException)
            {
                job.Status = VideoCompressionJobStatus.Cancelled;
                for (var j = i + 1; j < Jobs.Count; j++)
                    Jobs[j].Status = VideoCompressionJobStatus.Cancelled;
                break;
            }

            ProcessedCount++;
            StatusMessage = $"{ProcessedCount} / {TotalCount} files processed";
        }

        var doneCount = Jobs.Count(j => j.Status == VideoCompressionJobStatus.Done);
        var failedCount = Jobs.Count(j => j.Status == VideoCompressionJobStatus.Failed);
        StatusMessage = failedCount > 0
            ? LocalizationService.Instance.Format("Video.DoneErrors", doneCount, failedCount, TotalCount)
            : LocalizationService.Instance.Format("Video.DoneOk", doneCount, TotalCount);
        OnPropertyChanged(nameof(QueueSummaryText));

        IsRunning = false;
        _cts.Dispose();
        _cts = null;
    }

    private void CancelCompression() => _cts?.Cancel();

    private void Clear()
    {
        Folders.Clear();
        Jobs.Clear();
        SelectedOperation = Operations[0];
        SelectedPreset = Presets[0];
        SelectedVideoCodec = VideoCodecs[0];
        UseAdvancedCompressionSettings = false;
        CustomCrf = 30;
        CustomFfmpegPreset = "medium";
        UsePostfix = true;
        Postfix = "V";
        IncludeSubfolders = false;
        SpeedMultiplier = 2;
        OutputFormat = "mp4";
        GifWidth = 640;
        GifFps = 12;
        ProcessedCount = 0;
        TotalCount = 0;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(CanClear));
        ((RelayCommand)ClearCommand).NotifyCanExecuteChanged();
    }

    private string GetOutputExtension(string inputPath) => SelectedOperation.Operation switch
    {
        VideoProcessingOperation.ExportGif or VideoProcessingOperation.SpeedUpAndExportGif => ".gif",
        VideoProcessingOperation.SpeedUp => ".mp4",
        VideoProcessingOperation.Convert => $".{OutputFormat.ToLowerInvariant()}",
        _ => Path.GetExtension(inputPath)
    };

    private string GetOutputSuffix()
    {
        return Postfix;
    }

    // ── Partial hooks ─────────────────────────────────────────────────────────

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
        ((RelayCommand)CancelCommand).NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanClear));
        ((RelayCommand)ClearCommand).NotifyCanExecuteChanged();
        foreach (var job in Jobs)
            job.IsPresetEditable = !value;
    }

    partial void OnIncludeSubfoldersChanged(bool value)
    {
        var standaloneJobs = Jobs
            .Where(job => Folders.All(folder => !IsInsideFolder(job.InputPath, folder.FullName)))
            .ToList();
        Jobs.Clear();
        foreach (var job in standaloneJobs)
            Jobs.Add(job);
        foreach (var folder in Folders)
            ScanAndAddJobs(folder);
    }

    partial void OnSelectedOperationChanged(VideoProcessingOperationOption value)
    {
        Postfix = value.Operation switch
        {
            VideoProcessingOperation.Compress => "V",
            VideoProcessingOperation.SpeedUp => $"_x{SpeedMultiplier:0.##}",
            VideoProcessingOperation.Convert => "_converted",
            VideoProcessingOperation.ExportGif => "_gif",
            VideoProcessingOperation.SpeedUpAndExportGif => $"_x{SpeedMultiplier:0.##}_gif",
            _ => "_output"
        };
        OnPropertyChanged(nameof(SampleOutputPreview));
    }

    partial void OnPostfixChanged(string value) => OnPropertyChanged(nameof(SampleOutputPreview));
    partial void OnUsePostfixChanged(bool value) => OnPropertyChanged(nameof(SampleOutputPreview));
    partial void OnOutputFormatChanged(string value) => OnPropertyChanged(nameof(SampleOutputPreview));

    public string BuildEquivalentCliCommand()
    {
        var inputs = Folders.Count > 0
            ? string.Join(" ", Folders.Select(f => $"\"{f.FullName}\""))
            : Jobs.Count > 0
                ? string.Join(" ", Jobs.Take(3).Select(j => $"\"{j.InputPath}\""))
                : "\"./videos\"";
        var rec = IncludeSubfolders ? " --recursive" : string.Empty;
        var suffix = UsePostfix ? $" --suffix \"{Postfix}\"" : " --no-suffix";
        var subfolder = $" --output-subfolder \"{OutputSubfolderDisplay}\"";

        return SelectedOperation.Operation switch
        {
            VideoProcessingOperation.SpeedUp =>
                $"TidyMemo video speed {inputs} --factor {SpeedMultiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)}{rec}{subfolder}{suffix}",
            VideoProcessingOperation.Convert =>
                $"TidyMemo video convert {inputs} --format {OutputFormat}{rec}{subfolder}{suffix}",
            VideoProcessingOperation.ExportGif =>
                $"TidyMemo video gif {inputs} --width {GifWidth} --fps {GifFps}{rec}{subfolder}{suffix}",
            VideoProcessingOperation.SpeedUpAndExportGif =>
                $"TidyMemo video gif {inputs} --width {GifWidth} --fps {GifFps} --speed {SpeedMultiplier.ToString(System.Globalization.CultureInfo.InvariantCulture)}{rec}{subfolder}{suffix}",
            _ => UseAdvancedCompressionSettings
                ? $"TidyMemo video compress {inputs} --crf {CustomCrf} --encoder-preset {CustomFfmpegPreset}{(SelectedVideoCodec.FfmpegEncoder is not null ? $" --codec {(SelectedVideoCodec.FfmpegEncoder == "libx265" ? "h265" : "h264")}" : "")}{rec}{subfolder}{suffix}"
                : $"TidyMemo video compress {inputs} --preset \"{SelectedPreset.Name}\"{(SelectedVideoCodec.FfmpegEncoder is not null ? $" --codec {(SelectedVideoCodec.FfmpegEncoder == "libx265" ? "h265" : "h264")}" : "")}{rec}{subfolder}{suffix}"
        };
    }

    partial void OnSpeedMultiplierChanged(double value)
    {
        if (SelectedOperation?.Operation == VideoProcessingOperation.SpeedUp)
            Postfix = $"_x{value:0.##}";
        else if (SelectedOperation?.Operation == VideoProcessingOperation.SpeedUpAndExportGif)
            Postfix = $"_x{value:0.##}_gif";
    }

    private static bool IsInsideFolder(string filePath, string folderPath)
    {
        var prefix = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        return filePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // ── Preset definitions ────────────────────────────────────────────────────

    private static IReadOnlyList<VideoCompressionPreset> BuildPresets()
    {
        var fr = LocalizationService.Instance.IsFrench;
        return new List<VideoCompressionPreset>
        {
            new() { Name = fr ? "Auto (défaut)" : "Auto (default)", Description = fr ? "Réglages FFmpeg par défaut (format, résolution, audio et métadonnées préservés)" : "FFmpeg defaults (keeps source format, resolution, audio and metadata)", Crf = 0, FfmpegPreset = "medium", UseEncoderDefaults = true },
            new() { Name = "Compact", Description = fr ? "CRF 30 · medium (compression efficace et taille réduite)" : "CRF 30 · medium (efficient compression and reduced size)", Crf = 30, FfmpegPreset = "medium" },
            new() { Name = fr ? "Très haute qualité" : "Very high quality", Description = fr ? "CRF 18 · slow (qualité quasi originale, fichiers volumineux)" : "CRF 18 · slow (near-original quality, large files)", Crf = 18, FfmpegPreset = "slow" },
            new() { Name = fr ? "Haute qualité" : "High quality", Description = fr ? "CRF 22 · medium (excellente qualité, bonne compression)" : "CRF 22 · medium (excellent quality, good compression)", Crf = 22, FfmpegPreset = "medium" },
            new() { Name = fr ? "Équilibré" : "Balanced", Description = fr ? "CRF 27 · veryfast (bon compromis qualité/taille, recommandé)" : "CRF 27 · veryfast (good quality/size trade-off, recommended)", Crf = 27, FfmpegPreset = "veryfast" },
            new() { Name = fr ? "Taille réduite" : "Reduced size", Description = fr ? "CRF 30 · veryfast (fichiers légers, légère perte de qualité)" : "CRF 30 · veryfast (lighter files, slight quality loss)", Crf = 30, FfmpegPreset = "veryfast" },
            new() { Name = fr ? "Taille minimale" : "Minimum size", Description = fr ? "CRF 36 · ultrafast (compression maximale, qualité réduite)" : "CRF 36 · ultrafast (maximum compression, reduced quality)", Crf = 36, FfmpegPreset = "ultrafast" },
            new() { Name = "Full HD (1080p)", Description = fr ? "CRF 23 · veryfast (redimensionne en 1920px si source >= 1080p)" : "CRF 23 · veryfast (scales to 1920px when source >= 1080p)", Crf = 23, FfmpegPreset = "veryfast", ScaleFilter = "1920:-2" },
            new() { Name = "HD (720p)", Description = fr ? "CRF 23 · veryfast (redimensionne en 1280px si source >= 720p)" : "CRF 23 · veryfast (scales to 1280px when source >= 720p)", Crf = 23, FfmpegPreset = "veryfast", ScaleFilter = "1280:-2" },
            new() { Name = fr ? "Réseaux sociaux" : "Social media", Description = fr ? "CRF 28 · veryfast (720p optimisé pour le partage en ligne)" : "CRF 28 · veryfast (720p optimized for online sharing)", Crf = 28, FfmpegPreset = "veryfast", ScaleFilter = "1280:-2" },
        }.AsReadOnly();
    }

    private static IReadOnlyList<VideoCodecOption> BuildVideoCodecs() =>
        new List<VideoCodecOption>
        {
            new() { Name = LocalizationService.Instance.Get("Video.Codec.Default.Name"), Description = LocalizationService.Instance.Get("Video.Codec.Default.Desc"), FfmpegEncoder = null },
            new() { Name = LocalizationService.Instance.Get("Video.Codec.H264.Name"), Description = LocalizationService.Instance.Get("Video.Codec.H264.Desc"), FfmpegEncoder = "libx264" },
            new() { Name = LocalizationService.Instance.Get("Video.Codec.H265.Name"), Description = LocalizationService.Instance.Get("Video.Codec.H265.Desc"), FfmpegEncoder = "libx265" }
        }.AsReadOnly();

    private VideoCompressionPreset GetCompressionPreset(VideoCompressionJobViewModel job)
    {
        if (!UseAdvancedCompressionSettings)
        {
            return new VideoCompressionPreset
            {
                Name = job.SelectedPreset.Name,
                Description = job.SelectedPreset.Description,
                Crf = job.SelectedPreset.Crf,
                FfmpegPreset = job.SelectedPreset.FfmpegPreset,
                UseEncoderDefaults = job.SelectedPreset.UseEncoderDefaults,
                ScaleFilter = job.SelectedPreset.ScaleFilter,
                VideoEncoder = SelectedVideoCodec.FfmpegEncoder
            };
        }

        return new VideoCompressionPreset
        {
            Name = "Custom",
            Description = $"CRF {CustomCrf} · {CustomFfmpegPreset}",
            Crf = Math.Clamp(CustomCrf, 0, 51),
            FfmpegPreset = FfmpegPresets.Contains(CustomFfmpegPreset)
                ? CustomFfmpegPreset
                : "medium",
            VideoEncoder = SelectedVideoCodec.FfmpegEncoder
        };
    }

    private static IReadOnlyList<VideoProcessingOperationOption> BuildOperations() =>
        new List<VideoProcessingOperationOption>
        {
            new() { Operation = VideoProcessingOperation.Compress, Name = LocalizationService.Instance.Get("Video.Op.Compress.Name"), Description = LocalizationService.Instance.Get("Video.Op.Compress.Desc") },
            new() { Operation = VideoProcessingOperation.SpeedUp, Name = LocalizationService.Instance.Get("Video.Op.SpeedUp.Name"), Description = LocalizationService.Instance.Get("Video.Op.SpeedUp.Desc") },
            new() { Operation = VideoProcessingOperation.Convert, Name = LocalizationService.Instance.Get("Video.Op.Convert.Name"), Description = LocalizationService.Instance.Get("Video.Op.Convert.Desc") },
            new() { Operation = VideoProcessingOperation.ExportGif, Name = LocalizationService.Instance.Get("Video.Op.Gif.Name"), Description = LocalizationService.Instance.Get("Video.Op.Gif.Desc") },
            new() { Operation = VideoProcessingOperation.SpeedUpAndExportGif, Name = LocalizationService.Instance.Get("Video.Op.SpeedGif.Name"), Description = LocalizationService.Instance.Get("Video.Op.SpeedGif.Desc") }
        }.AsReadOnly();
}
