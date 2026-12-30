using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using TidyMemo.Services;
using TidyMemo.ViewModels;
using TidyMemo.Views;

namespace TidyMemo;

public class App : Application
{
    public override void Initialize()
    {
        Name = "TidyMemo";
        AvaloniaXamlLoader.Load(this);
        var settings = new SettingsService().Load();
        RequestedThemeVariant = string.Equals(settings.ThemeVariant, "Light", StringComparison.OrdinalIgnoreCase)
            ? ThemeVariant.Light
            : ThemeVariant.Dark;
        LocalizationService.Instance.ApplyLanguage(settings.Language);
        LocalizationService.Instance.LanguageChanged += (_, _) => UpdateAppNativeMenuLabels();
        UpdateAppNativeMenuLabels();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;
            desktop.MainWindow.DataContext =
                new MainWindowViewModel(new DialogService(mainWindow));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void UpdateAppNativeMenuLabels()
    {
        var menu = NativeMenu.GetMenu(this);
        if (menu is null || menu.Items.Count < 3) return;
        if (menu.Items[0] is NativeMenuItem aboutItem)
            aboutItem.Header = LocalizationService.Instance.Get("Menu.Help.About");
        if (menu.Items[2] is NativeMenuItem prefItem)
            prefItem.Header = LocalizationService.Instance.Get("Menu.File.Preferences");
    }

    private void OnAboutNativeMenuClick(object? sender, EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow.DataContext: MainWindowViewModel vm })
        {
            vm.IsPreferencesOpen = false;
            vm.IsAboutOpen = true;
        }
    }

    private void OnPreferencesNativeMenuClick(object? sender, EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow.DataContext: MainWindowViewModel vm })
        {
            vm.IsAboutOpen = false;
            vm.IsPreferencesOpen = true;
        }
    }
}
