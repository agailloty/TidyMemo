using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace TidyMemo.ViewModels;

public partial class SlideshowItemViewModel : ViewModelBase
{
    public SlideshowItemViewModel(string path, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        LoadThumbnailAsync();
    }

    public Guid Id { get; }
    public string Path { get; }
    public string FileName { get; }

    [ObservableProperty]
    private int _position;

    [ObservableProperty]
    private Bitmap? _thumbnail;

    [ObservableProperty]
    private string _durationBadge = "3.0s";

    private void LoadThumbnailAsync()
    {
        if (Application.Current is null || string.IsNullOrWhiteSpace(Path) || !File.Exists(Path))
            return;

        _ = Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(Path);
                var bmp = Bitmap.DecodeToWidth(stream, 200);
                Dispatcher.UIThread.Post(() => Thumbnail = bmp);
            }
            catch
            {
                // Ignore corrupt or unsupported preview thumbnails
            }
        });
    }
}
