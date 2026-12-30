using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using TidyMemo.Services;

namespace TidyMemo.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        if (this.FindControl<TextBlock>("VersionText") is { } versionText)
            versionText.Text = AppVersionInfo.Version;
        if (this.FindControl<TextBlock>("CommitText") is { } commitText)
            commitText.Text = AppVersionInfo.Commit;
        if (this.FindControl<TextBlock>("AuthorText") is { } authorText)
            authorText.Text = AppVersionInfo.Author;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void OnVersionClick(object? sender, RoutedEventArgs e) => OpenUrl(AppVersionInfo.ReleasesUrl);
    private void OnCommitClick(object? sender, RoutedEventArgs e) => OpenUrl(AppVersionInfo.CommitUrl);
    private void OnWebsiteClick(object? sender, RoutedEventArgs e) => OpenUrl(AppVersionInfo.WebsiteUrl);
    private void OnGitHubClick(object? sender, RoutedEventArgs e) => OpenUrl(AppVersionInfo.GitHubUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures
        }
    }
}
