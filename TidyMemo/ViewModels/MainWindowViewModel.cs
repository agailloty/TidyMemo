using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using TidyMemo.Common;
using TidyMemo.Models;
using TidyMemo.Services;

namespace TidyMemo.ViewModels;

public class MainWindowViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;
    private readonly FolderService _folderService;
    private readonly RenamerService _renamerService;
    private readonly ExifService _exifService;

    private bool _isSelectExifVisible;
    private ObservableCollection<PreviewModel> _renamePreviews = new();
    private RenamerPatternModel _selectedDateRenamerPattern = null!;
    private int _totalImagesCount;
    private int _disambiguatedCount;
    private bool _isRenameEnabled;
    private bool _hasImages;
    private RenamerDateType _selectedRenamerDateType = null!;
    private string _customFormat = string.Empty;
    private bool _isCustomSelected;
    private bool _isCustomDateFormat;
    private string _customDateFormat = string.Empty;
    private bool _includeSubfolders;
    private int _selectedModuleIndex = 1; // Open directly into Médias & Renommage
    private bool _organizeIntoFolders;
    private string _folderPattern = "%year%/%month%";

    // Studio Chrome State
    private bool _imagesShowLeftPanel = true;
    private bool _imagesShowInspector = true;
    private int _imagesInspectorTabIndex;
    private bool _isPreferencesOpen;
    private int _preferencesSectionIndex = 1; // Engines by default
    private bool _isAboutOpen;
    private string _globalStatusMessage = LocalizationService.Instance.Get("Status.Ready");

    public LocalizationService Loc => LocalizationService.Instance;
    public bool ShowInWindowMenuBar => !OperatingSystem.IsMacOS();

    public event EventHandler<string>? CopyTextRequested;
    public event EventHandler? AboutRequested;
    public event EventHandler? QuitRequested;

    public MainWindowViewModel(IDialogService dialogService)
    {
        _dialogService = dialogService;
        _folderService = new FolderService();
        _renamerService = new RenamerService();
        _exifService = new ExifService();

        PathFolders = new ObservableCollection<DirectoryInfo>();
        BuiltInRenamerPatterns = _renamerService.GetBuiltInRenamerPatterns().AsReadOnly();
        SelectedDateRenamerPattern = BuiltInRenamerPatterns.First();

        RenamerDateTypes = new ObservableCollection<RenamerDateType>(BuildRenamerDateTypes());
        SelectedRenamerDateType = RenamerDateTypes[1];

        LocalizationService.Instance.LanguageChanged += (_, _) => OnLanguageChanged();

        var settingsService = new SettingsService();
        Settings = new SettingsViewModel(settingsService, dialogService, new FfmpegDownloadService(), new ExifToolDownloadService());

        void OpenEnginesPreferences()
        {
            PreferencesSectionIndex = 1;
            IsPreferencesOpen = true;
        }

        ExifGpsEditor = new ExifGpsEditorViewModel(
            new ExifToolService(),
            dialogService,
            Settings,
            new FavoriteGpsStore(),
            new GpsTrackParser(),
            new GpsTrackSynchronizer(),
            OpenEnginesPreferences);
        VideoCompressor = new VideoCompressorViewModel(
            new VideoCompressorService(), dialogService, Settings,
            OpenEnginesPreferences);
        SlideTune = new SlideshowViewModel(
            new SlideshowService(), _exifService, dialogService, Settings,
            OpenEnginesPreferences);

        // Existing commands
        AddFolderCommand = new AsyncRelayCommand(AddFolder);
        RemoveFolderCommand = new AsyncRelayCommand<DirectoryInfo>(RemoveFolder);
        SelectExifMetadataCommand = new AsyncRelayCommand(OpenExifMetadataDialog);
        ValidateCustomFormatCommand = new AsyncRelayCommand(UpdateImageCount);
        RenameCommand = new AsyncRelayCommand(RenameImages);
        ClearImagesCommand = new RelayCommand(ClearImages);
        ShowExifExplorerCommand = new AsyncRelayCommand(OpenExifMetadataDialog);

        // Workspace navigation commands
        ShowHomeCommand = new RelayCommand(() => { IsPreferencesOpen = false; SelectedModuleIndex = 0; });
        ShowImagesCommand = new RelayCommand(() => { IsPreferencesOpen = false; SelectedModuleIndex = 1; });
        ShowExifGpsCommand = new RelayCommand(() => { IsPreferencesOpen = false; SelectedModuleIndex = 2; });
        ShowVideosCommand = new RelayCommand(() => { IsPreferencesOpen = false; SelectedModuleIndex = 3; });
        ShowSlideTuneCommand = new RelayCommand(() => { IsPreferencesOpen = false; SelectedModuleIndex = 4; });
        ShowSettingsCommand = new RelayCommand(OpenEnginesPreferences);

        // Studio Preferences & Dialogs
        OpenPreferencesCommand = new RelayCommand(() => IsPreferencesOpen = true);
        OpenPreferencesSectionCommand = new RelayCommand<string>(idx =>
        {
            if (int.TryParse(idx, out var section))
                PreferencesSectionIndex = section;
            IsPreferencesOpen = true;
        });
        SelectPreferencesSectionCommand = new RelayCommand<string>(idx =>
        {
            if (int.TryParse(idx, out var section))
                PreferencesSectionIndex = section;
        });
        ClosePreferencesCommand = new RelayCommand(() => IsPreferencesOpen = false);
        ShowAboutCommand = new RelayCommand(() => AboutRequested?.Invoke(this, EventArgs.Empty));
        CloseAboutCommand = new RelayCommand(() => IsAboutOpen = false);
        OpenWebsiteCommand = new RelayCommand(() => OpenExternalUrl("https://gailloty.net"));
        OpenGitHubCommand = new RelayCommand(() => OpenExternalUrl("https://github.com/agailloty/TidyMemo"));
        QuitCommand = new RelayCommand(() => QuitRequested?.Invoke(this, EventArgs.Empty));

        // Contextual real menu commands
        FileAddFolderCommand = new AsyncRelayCommand(ExecuteContextualAddFolderAsync);
        FileAddFilesCommand = new AsyncRelayCommand(ExecuteContextualAddFilesAsync);
        FileSaveCommand = new AsyncRelayCommand(ExecuteContextualSaveAsync);
        FileSaveAsCommand = new AsyncRelayCommand(ExecuteContextualSaveAsAsync);
        ResetActiveWorkspaceCommand = new RelayCommand(ExecuteContextualReset);
        ToggleLeftPanelCommand = new RelayCommand(ToggleActiveLeftPanel);
        ToggleInspectorCommand = new RelayCommand(ToggleActiveInspector);
        ToggleTimelineCommand = new RelayCommand(() => SlideTune.ShowTimeline = !SlideTune.ShowTimeline);
        CopyCliCommand = new RelayCommand(CopyActiveCliCommand);
        CopyCliSnippetCommand = new RelayCommand<string>(CopyLiteralCliSnippet);

        // Images Studio helpers
        SelectImagesInspectorTabCommand = new RelayCommand<string>(idx =>
        {
            if (int.TryParse(idx, out var tab)) ImagesInspectorTabIndex = tab;
        });
        InsertTokenCommand = new AsyncRelayCommand<string>(InsertTokenAsync);
    }

    #region Commands
    public ICommand RemoveFolderCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand ValidateCustomFormatCommand { get; }
    public ICommand SelectExifMetadataCommand { get; }
    public ICommand? OKCommand { get; }
    public ICommand ShowExifExplorerCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand ClearImagesCommand { get; }
    public ICommand ShowHomeCommand { get; }
    public ICommand ShowImagesCommand { get; }
    public ICommand ShowExifGpsCommand { get; }
    public ICommand ShowVideosCommand { get; }
    public ICommand ShowSlideTuneCommand { get; }
    public ICommand ShowSettingsCommand { get; }

    public ICommand OpenPreferencesCommand { get; }
    public ICommand OpenPreferencesSectionCommand { get; }
    public ICommand SelectPreferencesSectionCommand { get; }
    public ICommand ClosePreferencesCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand CloseAboutCommand { get; }
    public ICommand OpenWebsiteCommand { get; }
    public ICommand OpenGitHubCommand { get; }
    public ICommand QuitCommand { get; }
    public ICommand FileAddFolderCommand { get; }
    public ICommand FileAddFilesCommand { get; }
    public ICommand FileSaveCommand { get; }
    public ICommand FileSaveAsCommand { get; }
    public ICommand ResetActiveWorkspaceCommand { get; }
    public ICommand ToggleLeftPanelCommand { get; }
    public ICommand ToggleInspectorCommand { get; }
    public ICommand ToggleTimelineCommand { get; }
    public ICommand CopyCliCommand { get; }
    public ICommand CopyCliSnippetCommand { get; }
    public ICommand SelectImagesInspectorTabCommand { get; }
    public ICommand InsertTokenCommand { get; }
    #endregion

    #region Properties
    public SettingsViewModel Settings { get; }
    public ExifGpsEditorViewModel ExifGpsEditor { get; }
    public VideoCompressorViewModel VideoCompressor { get; }
    public SlideshowViewModel SlideTune { get; }

    public int SelectedModuleIndex
    {
        get => _selectedModuleIndex;
        set
        {
            if (SetProperty(ref _selectedModuleIndex, value))
            {
                OnPropertyChanged(nameof(IsHomeActive));
                OnPropertyChanged(nameof(IsImagesActive));
                OnPropertyChanged(nameof(IsExifGpsActive));
                OnPropertyChanged(nameof(IsVideosActive));
                OnPropertyChanged(nameof(IsSlideTuneActive));
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    public bool IsHomeActive => SelectedModuleIndex == 0;
    public bool IsImagesActive => SelectedModuleIndex == 1;
    public bool IsExifGpsActive => SelectedModuleIndex == 2;
    public bool IsVideosActive => SelectedModuleIndex == 3;
    public bool IsSlideTuneActive => SelectedModuleIndex == 4;

    public string WindowTitle => SelectedModuleIndex switch
    {
        0 => Loc.Get("Window.Title.Home"),
        1 => Loc.Get("Window.Title.Images"),
        2 => Loc.Get("Window.Title.ExifGps"),
        3 => Loc.Get("Window.Title.Videos"),
        4 => SlideTune.IsProjectOpen
            ? Loc.Format("Window.Title.SlideTuneProject", SlideTune.ProjectTitle)
            : Loc.Get("Window.Title.SlideTune"),
        _ => "TidyMemo"
    };

    public bool ImagesShowLeftPanel
    {
        get => _imagesShowLeftPanel;
        set => SetProperty(ref _imagesShowLeftPanel, value);
    }

    public bool ImagesShowInspector
    {
        get => _imagesShowInspector;
        set => SetProperty(ref _imagesShowInspector, value);
    }

    public int ImagesInspectorTabIndex
    {
        get => _imagesInspectorTabIndex;
        set
        {
            if (SetProperty(ref _imagesInspectorTabIndex, value))
            {
                OnPropertyChanged(nameof(IsImagesPatternTab));
                OnPropertyChanged(nameof(IsImagesFolderTab));
                OnPropertyChanged(nameof(IsImagesExifTab));
            }
        }
    }

    public bool IsImagesPatternTab => ImagesInspectorTabIndex == 0;
    public bool IsImagesFolderTab => ImagesInspectorTabIndex == 1;
    public bool IsImagesExifTab => ImagesInspectorTabIndex == 2;

    public bool IsPreferencesOpen
    {
        get => _isPreferencesOpen;
        set => SetProperty(ref _isPreferencesOpen, value);
    }

    public int PreferencesSectionIndex
    {
        get => _preferencesSectionIndex;
        set
        {
            if (SetProperty(ref _preferencesSectionIndex, value))
            {
                OnPropertyChanged(nameof(IsPrefGeneral));
                OnPropertyChanged(nameof(IsPrefEngines));
                OnPropertyChanged(nameof(IsPrefOutput));
                OnPropertyChanged(nameof(IsPrefShortcuts));
                OnPropertyChanged(nameof(IsPrefCli));
            }
        }
    }

    public bool IsPrefGeneral => PreferencesSectionIndex == 0;
    public bool IsPrefEngines => PreferencesSectionIndex == 1;
    public bool IsPrefOutput => PreferencesSectionIndex == 2;
    public bool IsPrefShortcuts => PreferencesSectionIndex == 3;
    public bool IsPrefCli => PreferencesSectionIndex == 4;

    public string AppVersion => AppVersionInfo.Version;

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch errors in restricted environments
        }
    }

    public bool IsAboutOpen
    {
        get => _isAboutOpen;
        set => SetProperty(ref _isAboutOpen, value);
    }

    public string GlobalStatusMessage
    {
        get => _globalStatusMessage;
        set => SetProperty(ref _globalStatusMessage, value);
    }

    public ObservableCollection<DirectoryInfo> PathFolders { get; set; }

    public int TotalImagesCount
    {
        get => _totalImagesCount;
        set
        {
            if (SetProperty(ref _totalImagesCount, value))
            {
                HasImages = value > 0;
                OnPropertyChanged(nameof(RenameButtonText));
                OnPropertyChanged(nameof(ImagesSummaryText));
            }
        }
    }

    public int DisambiguatedCount
    {
        get => _disambiguatedCount;
        set
        {
            if (SetProperty(ref _disambiguatedCount, value))
                OnPropertyChanged(nameof(ImagesSummaryText));
        }
    }

    public string RenameButtonText => TotalImagesCount > 0
        ? Loc.Format("Images.RenameBtnCount", TotalImagesCount)
        : Loc.Get("Images.RenameBtn");
    public string ImagesSummaryText => TotalImagesCount == 0
        ? Loc.Get("Images.SummaryEmpty")
        : Loc.Format("Images.SummaryCount", TotalImagesCount, DisambiguatedCount);

    public string FolderPreviewSample
    {
        get
        {
            var now = DateTime.Now;
            return (FolderPattern ?? "%year%/%month%")
                .Replace("%year%", now.ToString("yyyy"))
                .Replace("%month%", now.ToString("MM"))
                .Replace("%monthname%", now.ToString("MMMM"));
        }
    }

    public bool HasImages
    {
        get => _hasImages;
        set => SetProperty(ref _hasImages, value);
    }

    public ReadOnlyCollection<RenamerPatternModel> BuiltInRenamerPatterns { get; }

    public RenamerPatternModel SelectedDateRenamerPattern
    {
        get => _selectedDateRenamerPattern;
        set
        {
            if (SetProperty(ref _selectedDateRenamerPattern, value))
            {
                IsSelectExifVisible = value?.Name == "Custom";
                IsCustomSelected = IsSelectExifVisible;
                IsCustomDateFormat = value?.Name == "Custom Date Time";
            }
            Task.Run(UpdateImageCount);
        }
    }

    public bool IsCustomSelected
    {
        get => _isCustomSelected;
        set => SetProperty(ref _isCustomSelected, value);
    }

    public bool IsSelectExifVisible
    {
        get => _isSelectExifVisible;
        set => SetProperty(ref _isSelectExifVisible, value);
    }

    public ObservableCollection<PreviewModel> RenamePreviews
    {
        get => _renamePreviews;
        set => SetProperty(ref _renamePreviews, value);
    }

    public bool IsRenameEnabled
    {
        get => _isRenameEnabled;
        set => SetProperty(ref _isRenameEnabled, value);
    }

    public ObservableCollection<RenamerDateType> RenamerDateTypes { get; set; }

    public RenamerDateType SelectedRenamerDateType
    {
        get => _selectedRenamerDateType;
        set
        {
            if (SetProperty(ref _selectedRenamerDateType, value))
            {
                SelectedDateRenamerPattern = _selectedDateRenamerPattern;
            }
        }
    }

    public string CustomFormat
    {
        get => _customFormat;
        set => SetProperty(ref _customFormat, value);
    }

    public string CustomDateFormat
    {
        get => _customDateFormat;
        set => SetProperty(ref _customDateFormat, value);
    }

    public bool IsCustomDateFormat
    {
        get => _isCustomDateFormat;
        set => SetProperty(ref _isCustomDateFormat, value);
    }

    public bool IncludeSubfolders
    {
        get => _includeSubfolders;
        set
        {
            if (SetProperty(ref _includeSubfolders, value))
                Task.Run(UpdateImageCount);
        }
    }

    public bool OrganizeIntoFolders
    {
        get => _organizeIntoFolders;
        set
        {
            if (SetProperty(ref _organizeIntoFolders, value)) Task.Run(UpdateImageCount);
        }
    }

    public string FolderPattern
    {
        get => _folderPattern;
        set
        {
            if (SetProperty(ref _folderPattern, value))
                OnPropertyChanged(nameof(FolderPreviewSample));
        }
    }
    #endregion

    #region Studio Contextual Menu Implementations
    private async Task ExecuteContextualAddFolderAsync()
    {
        switch (SelectedModuleIndex)
        {
            case 2:
                await ExifGpsEditor.AddFolderCommand.ExecuteAsync(null);
                break;
            case 3:
                if (VideoCompressor.AddFolderCommand is IAsyncRelayCommand vFolder)
                    await vFolder.ExecuteAsync(null);
                break;
            case 4:
                await SlideTune.AddFolderCommand.ExecuteAsync(null);
                break;
            default:
                SelectedModuleIndex = 1;
                await AddFolder();
                break;
        }
    }

    private async Task ExecuteContextualAddFilesAsync()
    {
        switch (SelectedModuleIndex)
        {
            case 2:
                await ExifGpsEditor.AddFilesCommand.ExecuteAsync(null);
                break;
            case 3:
                if (VideoCompressor.AddFileCommand is IAsyncRelayCommand vFile)
                    await vFile.ExecuteAsync(null);
                break;
            case 4:
                await SlideTune.AddImagesCommand.ExecuteAsync(null);
                break;
            default:
                SelectedModuleIndex = 2;
                await ExifGpsEditor.AddFilesCommand.ExecuteAsync(null);
                break;
        }
    }

    private async Task ExecuteContextualSaveAsync()
    {
        switch (SelectedModuleIndex)
        {
            case 2:
                if (ExifGpsEditor.SaveChangesCommand.CanExecute(null))
                    await ExifGpsEditor.SaveChangesCommand.ExecuteAsync(null);
                break;
            case 4:
                if (SlideTune.SaveProjectCommand.CanExecute(null))
                    await SlideTune.SaveProjectCommand.ExecuteAsync(null);
                break;
            default:
                GlobalStatusMessage = Loc.Get("Status.NothingToSave");
                break;
        }
    }

    private async Task ExecuteContextualSaveAsAsync()
    {
        if (SelectedModuleIndex == 4 && SlideTune.SaveProjectAsCommand.CanExecute(null))
            await SlideTune.SaveProjectAsCommand.ExecuteAsync(null);
    }

    private void ExecuteContextualReset()
    {
        switch (SelectedModuleIndex)
        {
            case 1:
                ClearImages();
                break;
            case 2:
                ExifGpsEditor.ClearAllCommand.Execute(null);
                break;
            case 3:
                if (VideoCompressor.ClearCommand.CanExecute(null))
                    VideoCompressor.ClearCommand.Execute(null);
                break;
            case 4:
                if (SlideTune.ClearCommand.CanExecute(null))
                    SlideTune.ClearCommand.Execute(null);
                break;
        }
    }

    private void ToggleActiveLeftPanel()
    {
        switch (SelectedModuleIndex)
        {
            case 1: ImagesShowLeftPanel = !ImagesShowLeftPanel; break;
            case 2: ExifGpsEditor.ShowMediaPool = !ExifGpsEditor.ShowMediaPool; break;
            case 3: VideoCompressor.ShowPresetsPanel = !VideoCompressor.ShowPresetsPanel; break;
            case 4: SlideTune.ShowMediaPool = !SlideTune.ShowMediaPool; break;
        }
    }

    private void ToggleActiveInspector()
    {
        switch (SelectedModuleIndex)
        {
            case 1: ImagesShowInspector = !ImagesShowInspector; break;
            case 2: ExifGpsEditor.ShowInspectorPanel = !ExifGpsEditor.ShowInspectorPanel; break;
            case 3: VideoCompressor.ShowInspectorPanel = !VideoCompressor.ShowInspectorPanel; break;
            case 4: SlideTune.ShowInspector = !SlideTune.ShowInspector; break;
        }
    }

    private void CopyActiveCliCommand()
    {
        var cmd = BuildEquivalentCliCommand();
        CopyTextRequested?.Invoke(this, cmd);
        GlobalStatusMessage = Loc.Format("Status.CliCopied", cmd);
    }

    private void CopyLiteralCliSnippet(string? snippet)
    {
        if (string.IsNullOrWhiteSpace(snippet)) return;
        CopyTextRequested?.Invoke(this, snippet);
        GlobalStatusMessage = Loc.Format("Status.Copied", snippet);
    }

    private static IReadOnlyList<RenamerDateType> BuildRenamerDateTypes() => new[]
    {
        new RenamerDateType(LocalizationService.Instance.Get("Images.DateType.Creation"), DateType.Creation),
        new RenamerDateType(LocalizationService.Instance.Get("Images.DateType.PhotoTaken"), DateType.PhotoTaken),
        new RenamerDateType(LocalizationService.Instance.Get("Images.DateType.Modification"), DateType.Modification),
    };

    private void OnLanguageChanged()
    {
        var currentDateType = SelectedRenamerDateType?.DateType ?? DateType.PhotoTaken;
        RenamerDateTypes.Clear();
        foreach (var dt in BuildRenamerDateTypes())
            RenamerDateTypes.Add(dt);
        SelectedRenamerDateType = RenamerDateTypes.FirstOrDefault(d => d.DateType == currentDateType) ?? RenamerDateTypes[1];

        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(RenameButtonText));
        OnPropertyChanged(nameof(ImagesSummaryText));
        GlobalStatusMessage = Loc.Get("Status.Ready");
        if (RenamePreviews.Count > 0)
            RenamePreviews = new ObservableCollection<PreviewModel>(RenamePreviews);
    }

    public string BuildEquivalentCliCommand() => SelectedModuleIndex switch
    {
        2 => ExifGpsEditor.BuildEquivalentCliCommand(),
        3 => VideoCompressor.BuildEquivalentCliCommand(),
        4 => SlideTune.BuildEquivalentCliCommand(),
        _ => BuildImagesCliCommand()
    };

    private string BuildImagesCliCommand()
    {
        var folders = PathFolders.Count > 0
            ? string.Join(" ", PathFolders.Select(f => $"\"{f.FullName}\""))
            : "\"./photos\"";
        var rec = IncludeSubfolders ? " --recursive" : string.Empty;
        var dateSource = SelectedRenamerDateType.DateType switch
        {
            DateType.Creation => "created",
            DateType.Modification => "modified",
            _ => "taken"
        };
        var patternArg = IsCustomSelected && !string.IsNullOrWhiteSpace(CustomFormat)
            ? $" --pattern \"{CustomFormat}\""
            : IsCustomDateFormat && !string.IsNullOrWhiteSpace(CustomDateFormat)
                ? $" --custom-date-format \"{CustomDateFormat}\""
                : SelectedDateRenamerPattern.Name != "Choose pattern"
                    ? $" --pattern \"{SelectedDateRenamerPattern.Name}\""
                    : " --pattern \"YYYY-MM-DD_HHMMSS\"";
        var orgArg = OrganizeIntoFolders ? $" --organize --folder-pattern \"{FolderPattern}\"" : string.Empty;
        return $"TidyMemo images rename {folders}{rec} --date-source {dateSource}{patternArg}{orgArg}";
    }

    private async Task InsertTokenAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var customPattern = BuiltInRenamerPatterns.FirstOrDefault(p => p.Name == "Custom");
        if (customPattern is not null && SelectedDateRenamerPattern != customPattern)
            SelectedDateRenamerPattern = customPattern;
        CustomFormat = string.IsNullOrEmpty(CustomFormat) ? token : $"{CustomFormat}_{token}";
        await UpdateImageCount();
    }
    #endregion

    #region Private methods
    private async Task RemoveFolder(DirectoryInfo? folder)
    {
        if (folder == null || !PathFolders.Contains(folder)) return;
        PathFolders.Remove(folder);
        await UpdateImageCount();
    }

    private async Task AddFolder()
    {
        var selectedPath = await _dialogService.ShowFolderBrowserDialogAsync();
        if (selectedPath != null)
        {
            var directory = new DirectoryInfo(selectedPath);
            if (PathFolders.All(folder => folder.FullName != directory.FullName))
            {
                PathFolders.Add(new DirectoryInfo(selectedPath));
                await UpdateImageCount();
            }
        }
    }

    private async Task<PreviewModel[]> GetImagePreviews()
    {
        var dateRenamerPattern = SelectedDateRenamerPattern;
        if (SelectedDateRenamerPattern.Name == "Custom" && !string.IsNullOrEmpty(CustomFormat))
        {
            dateRenamerPattern = new RenamerPatternModel
            {
                Name = CustomFormat,
                Description = "Custom format",
            };
        }

        if (SelectedDateRenamerPattern.Name == "Custom Date Time" && !string.IsNullOrEmpty(CustomDateFormat))
        {
            dateRenamerPattern = new RenamerPatternModel
            {
                Name = CustomDateFormat,
                Description = "Custom format",
                IsCustomDateFormat = true,
            };
        }

        var results = new List<PreviewModel>();
        foreach (var folder in PathFolders)
        {
            var files = _folderService.GetImageFiles(folder.FullName, IncludeSubfolders);
            var organization = new PhotoOrganizationOptions
            {
                Enabled = OrganizeIntoFolders,
                RootFolder = folder.FullName,
                FolderPattern = FolderPattern
            };
            results.AddRange(await _renamerService.GetRenamePreviews(files, dateRenamerPattern,
                SelectedRenamerDateType.DateType, IsCustomSelected, organization));
        }
        return results.ToArray();
    }

    private async Task OpenExifMetadataDialog()
    {
        if (!PathFolders.Any())
        {
            GlobalStatusMessage = Loc.Get("Status.AddFolderForExif");
            return;
        }
        var path = PathFolders.First().FullName;
        var files = _folderService.GetImageFiles(path, IncludeSubfolders);
        if (files.Any())
        {
            var exifTags = _exifService.RetrieveExifTags(files);
            var tagItems = new ObservableCollection<ExifTokenItemViewModel>();
            foreach (var tag in exifTags)
            {
                var tagItem = new ExifTokenItemViewModel
                {
                    TagName = tag,
                    TagKey = _exifService.TokenizeExifName(tag),
                    IsSelected = false,
                    IsEnabled = true,
                };
                tagItems.Add(tagItem);
            }
            var data = new ExifInput { ExifTags = tagItems };
            var res = await _dialogService.ShowExifMetadataDialogAsync(data);
            if (res != null && res.ClosingResult == ClosingResult.Ok)
            {
                var selectedTags = res.ExifTokens.Select(e => e.TagKey).ToList();
                var customPattern = BuiltInRenamerPatterns.FirstOrDefault(p => p.Name == "Custom");
                if (customPattern is not null) SelectedDateRenamerPattern = customPattern;
                CustomFormat = string.Join('_', selectedTags);
                await UpdateImageCount();
            }
        }
    }

    private async Task UpdateImageCount()
    {
        IsBusy = true;
        var imagePreviews = await GetImagePreviews();
        RenamePreviews = new ObservableCollection<PreviewModel>(imagePreviews);
        TotalImagesCount = RenamePreviews.Count;
        DisambiguatedCount = RenamePreviews.Count(p => p.IsDisambiguated);
        IsRenameEnabled = TotalImagesCount > 0;
        IsBusy = false;
    }

    private async Task RenameImages()
    {
        var previews = RenamePreviews;
        var renamed = 0;
        foreach (var preview in previews)
        {
            var oldPath = Path.Join(preview.FolderPath, preview.OldFilename);
            var destinationFolder = preview.DestinationFolderPath ?? preview.FolderPath ?? string.Empty;
            Directory.CreateDirectory(destinationFolder);
            var newPath = Path.Join(destinationFolder, preview.NewNameWithExtension);
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) continue;
            File.Move(oldPath, newPath, overwrite: false);
            renamed++;
        }
        GlobalStatusMessage = Loc.Format("Status.RenamedCount", renamed);
        await UpdateImageCount();
    }

    private void ClearImages()
    {
        PathFolders.Clear();
        RenamePreviews.Clear();
        TotalImagesCount = 0;
        DisambiguatedCount = 0;
        IsRenameEnabled = false;
        IncludeSubfolders = false;
        OrganizeIntoFolders = false;
        FolderPattern = "%year%/%month%";
        CustomFormat = string.Empty;
        CustomDateFormat = string.Empty;
        SelectedRenamerDateType = RenamerDateTypes[1];
        SelectedDateRenamerPattern = BuiltInRenamerPatterns.First();
        GlobalStatusMessage = Loc.Get("Status.ImagesReset");
    }
    #endregion
}
