using System;
using System.ComponentModel;
using Avalonia.Controls;
using TidyMemo.Controls;
using TidyMemo.ViewModels;

namespace TidyMemo.Views;

public partial class SlideshowView : UserControl
{
    private SlideshowViewModel? _boundViewModel;

    public SlideshowView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _boundViewModel = DataContext as SlideshowViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            SyncPaneLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SlideshowViewModel.ShowMediaPool)
            or nameof(SlideshowViewModel.ShowTimeline)
            or nameof(SlideshowViewModel.ShowInspector))
        {
            SyncPaneLayout();
        }
    }

    private void SyncPaneLayout()
    {
        if (_boundViewModel is null) return;
        if (TopStageGrid is not null)
            StudioGridHelper.SetColumnExpanded(TopStageGrid, 0, _boundViewModel.ShowMediaPool, 235, 175, 360);
        if (TimelineGrid is not null)
            StudioGridHelper.SetRowExpanded(TimelineGrid, 2, _boundViewModel.ShowTimeline, 156, 120, 260);
        if (WorkspaceGrid is not null)
            StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 2, _boundViewModel.ShowInspector, 310, 250, 440);
    }
}
