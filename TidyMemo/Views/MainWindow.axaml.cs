using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using TidyMemo.Controls;
using TidyMemo.Services;
using TidyMemo.ViewModels;

namespace TidyMemo.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _hookedViewModel;
    private AboutWindow? _aboutWindow;

    public MainWindow()
    {
        InitializeComponent();
        var dialogService = new DialogService(this);
        DataContext = new MainWindowViewModel(dialogService);
        var screen = Screens.Primary;
        if (screen is not null)
        {
            Width = Math.Max(1180, screen.WorkingArea.Width * 0.72);
            Height = Math.Max(740, screen.WorkingArea.Height * 0.78);
        }

        DataContextChanged += (_, _) => HookViewModel();
        KeyDown += OnWindowKeyDown;
        HookViewModel();
    }

    private Grid? OverlayGrid => this.FindControl<Grid>("MainWindowOverlay");
    private Grid? ImagesGrid => this.FindControl<Grid>("ImagesWorkspaceGrid");
    public MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void HookViewModel()
    {
        if (_hookedViewModel is not null)
        {
            _hookedViewModel.CopyTextRequested -= OnCopyTextRequested;
            _hookedViewModel.AboutRequested -= OnAboutRequested;
            _hookedViewModel.QuitRequested -= OnQuitRequested;
            _hookedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _hookedViewModel = DataContext as MainWindowViewModel;
        if (_hookedViewModel is not null)
        {
            _hookedViewModel.CopyTextRequested += OnCopyTextRequested;
            _hookedViewModel.AboutRequested += OnAboutRequested;
            _hookedViewModel.QuitRequested += OnQuitRequested;
            _hookedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            SyncImagesPaneLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.ImagesShowLeftPanel)
            or nameof(MainWindowViewModel.ImagesShowInspector))
        {
            SyncImagesPaneLayout();
        }
    }

    private void SyncImagesPaneLayout()
    {
        if (_hookedViewModel is null || ImagesGrid is null) return;
        StudioGridHelper.SetColumnExpanded(ImagesGrid, 0, _hookedViewModel.ImagesShowLeftPanel, 220, 170, 360);
        StudioGridHelper.SetColumnExpanded(ImagesGrid, 4, _hookedViewModel.ImagesShowInspector, 295, 240, 420);
    }

    private async void OnCopyTextRequested(object? sender, string text)
    {
        try
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
        }
        catch
        {
            // Ignore clipboard failures on headless environments
        }
    }

    private void OnAboutRequested(object? sender, EventArgs e) => ShowAboutWindow();

    public void ShowAboutWindow()
    {
        if (_aboutWindow is not null)
        {
            _aboutWindow.Activate();
            return;
        }

        var about = new AboutWindow();
        about.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow = about;
        about.Show(this);
    }

    private void OnQuitRequested(object? sender, EventArgs e) => Close();

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is MainWindowViewModel vm)
        {
            if (vm.IsAboutOpen)
            {
                vm.IsAboutOpen = false;
                e.Handled = true;
            }
            else if (vm.IsPreferencesOpen)
            {
                vm.IsPreferencesOpen = false;
                e.Handled = true;
            }
        }
    }

    public void ShowOverlay()
    {
        if (OverlayGrid is null) return;
        OverlayGrid.IsVisible = true;
        OverlayGrid.ZIndex = 1000;
    }

    public void HideOverlay()
    {
        if (OverlayGrid is null) return;
        OverlayGrid.IsVisible = false;
        OverlayGrid.ZIndex = -1;
    }
}
