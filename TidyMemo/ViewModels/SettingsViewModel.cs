using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly AppSettings _appSettings;
    private readonly FfmpegDownloadService _ffmpegDownloadService;
    private readonly ExifToolDownloadService _exifToolDownloadService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoLanguage))]
    [NotifyPropertyChangedFor(nameof(IsFrenchLanguage))]
    [NotifyPropertyChangedFor(nameof(IsEnglishLanguage))]
    private string _language = "auto";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme))]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    private string _themeVariant = "Dark";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFfmpegConfigured))]
    [NotifyPropertyChangedFor(nameof(IsVideoTabVisible))]
    [NotifyPropertyChangedFor(nameof(FfmpegConfigurationMessage))]
    private string _ffmpegPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExifToolConfigured))]
    [NotifyPropertyChangedFor(nameof(ExifToolConfigurationMessage))]
    private string _exifToolPath = string.Empty;

    [ObservableProperty]
    private bool _exifToolCreateBackups;

    [ObservableProperty]
    private bool _exifToolPreserveModifyDate = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadExifToolCommand))]
    private bool _isDownloadingExifTool;

    [ObservableProperty]
    private double _exifToolDownloadProgress;

    [ObservableProperty]
    private string _exifToolDownloadStatus = string.Empty;

    [ObservableProperty]
    private string _outputSubfolderName = "Final";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoTabVisible))]
    private bool _isVideoCompressionEnabled;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadFfmpegCommand))]
    private bool _isDownloadingFfmpeg;

    [ObservableProperty]
    private double _ffmpegDownloadProgress;

    [ObservableProperty]
    private string _ffmpegDownloadStatus = string.Empty;

    public bool IsAutoLanguage => string.Equals(Language, "auto", StringComparison.OrdinalIgnoreCase);
    public bool IsFrenchLanguage => string.Equals(Language, "fr", StringComparison.OrdinalIgnoreCase);
    public bool IsEnglishLanguage => string.Equals(Language, "en", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<LanguageOption> SupportedLanguages => LocalizationService.Instance.SupportedLanguages;

    public bool IsDarkTheme => !string.Equals(ThemeVariant, "Light", StringComparison.OrdinalIgnoreCase);
    public bool IsLightTheme => string.Equals(ThemeVariant, "Light", StringComparison.OrdinalIgnoreCase);

    public bool IsFfmpegConfigured =>
        !string.IsNullOrWhiteSpace(FfmpegPath) && File.Exists(FfmpegPath);

    public bool IsExifToolConfigured =>
        !string.IsNullOrWhiteSpace(ExifToolPath) && File.Exists(ExifToolPath);

    public bool IsVideoTabVisible => IsVideoCompressionEnabled && IsFfmpegConfigured;

    public string FfmpegConfigurationMessage => string.IsNullOrWhiteSpace(FfmpegPath)
        ? LocalizationService.Instance.Get("Settings.FfmpegMissing")
        : LocalizationService.Instance.Get("Settings.FfmpegNotFound");

    public string ExifToolConfigurationMessage => string.IsNullOrWhiteSpace(ExifToolPath)
        ? LocalizationService.Instance.Get("Settings.ExifToolMissing")
        : LocalizationService.Instance.Get("Settings.ExifToolNotFound");

    public string DetectedPlatform => _ffmpegDownloadService.PlatformDescription;
    public string ExifToolPlatformDescription => _exifToolDownloadService.PlatformDescription;
    public string ExifToolManifestVersion => _exifToolDownloadService.ManifestVersion;
    public string ExifToolCacheDirectory => _exifToolDownloadService.GetCacheRoot();

    public TransitionMode SlideshowTransitionMode => _appSettings.SlideshowTransitionMode;
    public string SlideshowTransitionId => _appSettings.SlideshowTransitionId;
    public double SlideshowTransitionDuration => _appSettings.SlideshowTransitionDuration;
    public PhotoMotionMode SlideshowMotionMode => _appSettings.SlideshowMotionMode;
    public string SlideshowMotionId => _appSettings.SlideshowMotionId;
    public MotionIntensity SlideshowMotionIntensity => _appSettings.SlideshowMotionIntensity;
    public MotionEasing SlideshowMotionEasing => _appSettings.SlideshowMotionEasing;
    public int SlideshowMotionRandomSeed => _appSettings.SlideshowMotionRandomSeed;

    public SettingsViewModel(
        SettingsService settingsService,
        IDialogService dialogService,
        FfmpegDownloadService ffmpegDownloadService,
        ExifToolDownloadService? exifToolDownloadService = null)
    {
        _settingsService = settingsService;
        _dialogService = dialogService;
        _appSettings = settingsService.Load();
        _ffmpegDownloadService = ffmpegDownloadService;
        _exifToolDownloadService = exifToolDownloadService ?? new ExifToolDownloadService();

        // Assign backing fields directly to avoid triggering Save() during init
        _language = string.IsNullOrWhiteSpace(_appSettings.Language) ? "auto" : _appSettings.Language;
        _themeVariant = string.IsNullOrWhiteSpace(_appSettings.ThemeVariant) ? "Dark" : _appSettings.ThemeVariant;
        _ffmpegPath = _appSettings.FfmpegPath;
        _exifToolPath = _appSettings.ExifToolPath;
        _exifToolCreateBackups = _appSettings.ExifToolCreateBackups;
        _exifToolPreserveModifyDate = _appSettings.ExifToolPreserveModifyDate;
        _outputSubfolderName = _appSettings.OutputSubfolderName;
        _isVideoCompressionEnabled = _appSettings.IsVideoCompressionEnabled;
        ApplyThemeVariant();
        LocalizationService.Instance.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(FfmpegConfigurationMessage));
            OnPropertyChanged(nameof(ExifToolConfigurationMessage));
            OnPropertyChanged(nameof(SupportedLanguages));
        };

        // Auto-discover cached or system exiftool if not yet configured
        if (string.IsNullOrWhiteSpace(_exifToolPath) || !File.Exists(_exifToolPath))
        {
            var discovered = _exifToolDownloadService.TryFindCachedOrSystemExifTool();
            if (!string.IsNullOrWhiteSpace(discovered))
            {
                _exifToolPath = discovered;
                _appSettings.ExifToolPath = discovered;
            }
        }
    }

    private bool CanDownloadFfmpeg() => !IsDownloadingFfmpeg;

    [RelayCommand(CanExecute = nameof(CanDownloadFfmpeg))]
    private async Task DownloadFfmpegAsync()
    {
        IsDownloadingFfmpeg = true;
        FfmpegDownloadProgress = 0;
        FfmpegDownloadStatus = $"Downloading ffmpeg for {DetectedPlatform}...";

        try
        {
            var progress = new Progress<double>(value => FfmpegDownloadProgress = value * 100);
            FfmpegPath = await _ffmpegDownloadService.DownloadAsync(progress);
            FfmpegDownloadStatus = "ffmpeg downloaded and configured successfully.";
        }
        catch (Exception exception)
        {
            FfmpegDownloadStatus = $"Download failed: {exception.Message}";
        }
        finally
        {
            IsDownloadingFfmpeg = false;
        }
    }

    private bool CanDownloadExifTool() => !IsDownloadingExifTool;

    [RelayCommand(CanExecute = nameof(CanDownloadExifTool))]
    private async Task DownloadExifToolAsync()
    {
        IsDownloadingExifTool = true;
        ExifToolDownloadProgress = 0;
        ExifToolDownloadStatus = $"Fetching verified ExifTool {ExifToolManifestVersion} for {ExifToolPlatformDescription}...";

        try
        {
            var progress = new Progress<double>(value => ExifToolDownloadProgress = value * 100);
            ExifToolPath = await _exifToolDownloadService.EnsureDownloadedAsync(progress);
            ExifToolDownloadStatus = $"ExifTool {ExifToolManifestVersion} verified (SHA-256) and cached successfully.";
        }
        catch (Exception exception)
        {
            ExifToolDownloadStatus = $"Download failed: {exception.Message}";
        }
        finally
        {
            IsDownloadingExifTool = false;
        }
    }

    [RelayCommand]
    private void DetectExifTool()
    {
        var found = _exifToolDownloadService.TryFindCachedOrSystemExifTool();
        if (!string.IsNullOrWhiteSpace(found))
        {
            ExifToolPath = found;
            ExifToolDownloadStatus = $"Detected ExifTool at {found}";
        }
        else
        {
            ExifToolDownloadStatus = "No cached or system ExifTool installation found. Use Download to fetch it from the manifest.";
        }
    }

    partial void OnLanguageChanged(string value)
    {
        LocalizationService.Instance.ApplyLanguage(value);
        PersistSettings();
    }

    [RelayCommand]
    private void SetLanguage(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
            Language = code;
    }

    partial void OnThemeVariantChanged(string value)
    {
        ApplyThemeVariant();
        PersistSettings();
    }

    [RelayCommand]
    private void SetDarkTheme() => ThemeVariant = "Dark";

    [RelayCommand]
    private void SetLightTheme() => ThemeVariant = "Light";

    [RelayCommand]
    private void ToggleTheme() => ThemeVariant = IsDarkTheme ? "Light" : "Dark";

    [RelayCommand]
    private void OpenExifToolCache()
    {
        try
        {
            Directory.CreateDirectory(ExifToolCacheDirectory);
            Process.Start(new ProcessStartInfo(ExifToolCacheDirectory) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void ApplyThemeVariant()
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = IsLightTheme
            ? Avalonia.Styling.ThemeVariant.Light
            : Avalonia.Styling.ThemeVariant.Dark;
    }

    partial void OnFfmpegPathChanged(string value) => PersistSettings();

    partial void OnExifToolPathChanged(string value) => PersistSettings();

    partial void OnExifToolCreateBackupsChanged(bool value) => PersistSettings();

    partial void OnExifToolPreserveModifyDateChanged(bool value) => PersistSettings();

    partial void OnOutputSubfolderNameChanged(string value) => PersistSettings();

    partial void OnIsVideoCompressionEnabledChanged(bool value) => PersistSettings();

    [RelayCommand]
    private async Task BrowseFfmpegAsync()
    {
        var path = await _dialogService.ShowFilePickerAsync(
            "Select ffmpeg",
            new[] { "*" });
        if (!string.IsNullOrEmpty(path))
            FfmpegPath = path;
    }

    [RelayCommand]
    private async Task BrowseExifToolAsync()
    {
        var path = await _dialogService.ShowFilePickerAsync(
            "Select exiftool",
            new[] { "*" });
        if (!string.IsNullOrEmpty(path))
            ExifToolPath = path;
    }

    private void PersistSettings()
    {
        _appSettings.Language = Language;
        _appSettings.ThemeVariant = ThemeVariant;
        _appSettings.FfmpegPath = FfmpegPath;
        _appSettings.ExifToolPath = ExifToolPath;
        _appSettings.ExifToolCreateBackups = ExifToolCreateBackups;
        _appSettings.ExifToolPreserveModifyDate = ExifToolPreserveModifyDate;
        _appSettings.OutputSubfolderName = OutputSubfolderName;
        _appSettings.IsVideoCompressionEnabled = IsVideoCompressionEnabled;
        _settingsService.Save(_appSettings);
    }

    public void SaveSlideshowTransition(TransitionMode mode, string transitionId, double duration)
    {
        _appSettings.SlideshowTransitionMode = mode;
        _appSettings.SlideshowTransitionId = transitionId;
        _appSettings.SlideshowTransitionDuration = duration;
        PersistSettings();
    }

    public void SaveSlideshowMotion(PhotoMotionMode mode, string motionId, MotionIntensity intensity,
        MotionEasing easing, int randomSeed)
    {
        _appSettings.SlideshowMotionMode = mode;
        _appSettings.SlideshowMotionId = motionId;
        _appSettings.SlideshowMotionIntensity = intensity;
        _appSettings.SlideshowMotionEasing = easing;
        _appSettings.SlideshowMotionRandomSeed = randomSeed;
        PersistSettings();
    }
}
