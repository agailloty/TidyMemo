using System;
using System.ComponentModel;
using Avalonia.Controls;
using TidyMemo.Controls;
using TidyMemo.ViewModels;

namespace TidyMemo.Views;

public partial class VideoCompressorView : UserControl
{
    private VideoCompressorViewModel? _boundViewModel;

    public VideoCompressorView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _boundViewModel = DataContext as VideoCompressorViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            SyncPaneLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VideoCompressorViewModel.ShowPresetsPanel)
            or nameof(VideoCompressorViewModel.ShowInspectorPanel))
        {
            SyncPaneLayout();
        }
    }

    private void SyncPaneLayout()
    {
        if (_boundViewModel is null || WorkspaceGrid is null) return;
        StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 0, _boundViewModel.ShowPresetsPanel, 240, 185, 360);
        StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 4, _boundViewModel.ShowInspectorPanel, 295, 240, 420);
    }
}
