using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TidyMemo.Controls;
using TidyMemo.ViewModels;

namespace TidyMemo.Views;

public partial class ExifGpsEditorView : UserControl
{
    private ExifGpsEditorViewModel? _boundViewModel;

    public ExifGpsEditorView()
    {
        InitializeComponent();

        MapControl.MapClicked += (_, coord) =>
            _boundViewModel?.HandleMapClicked(coord.Latitude, coord.Longitude);

        MapControl.PhotoMarkerClicked += (_, filePath) =>
            _boundViewModel?.HandlePhotoMarkerClicked(filePath);

        MapControl.FavoriteMarkerClicked += (_, favId) =>
            _boundViewModel?.HandleFavoriteMarkerClicked(favId);

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.FitBoundsRequested -= OnFitBoundsRequested;
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _boundViewModel = DataContext as ExifGpsEditorViewModel;

        if (_boundViewModel != null)
        {
            _boundViewModel.FitBoundsRequested += OnFitBoundsRequested;
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            SyncPaneLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ExifGpsEditorViewModel.ShowMediaPool)
            or nameof(ExifGpsEditorViewModel.ShowMapPanel)
            or nameof(ExifGpsEditorViewModel.ShowInspectorPanel))
        {
            SyncPaneLayout();
        }
    }

    private void SyncPaneLayout()
    {
        if (_boundViewModel is null || WorkspaceGrid is null) return;

        var showLeft = _boundViewModel.ShowMediaPool;
        var showCenter = _boundViewModel.ShowMapPanel;
        var showRight = _boundViewModel.ShowInspectorPanel;

        if (showCenter)
        {
            StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 0, showLeft, 260, 190, 420);
            WorkspaceGrid.ColumnDefinitions[2].MinWidth = 240;
            WorkspaceGrid.ColumnDefinitions[2].MaxWidth = double.PositiveInfinity;
            WorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 4, showRight, 350, 300, 520);
        }
        else
        {
            WorkspaceGrid.ColumnDefinitions[2].MinWidth = 0;
            WorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(0, GridUnitType.Pixel);

            if (showLeft && showRight)
            {
                WorkspaceGrid.ColumnDefinitions[0].MinWidth = 190;
                WorkspaceGrid.ColumnDefinitions[0].MaxWidth = double.PositiveInfinity;
                WorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                WorkspaceGrid.ColumnDefinitions[4].MinWidth = 300;
                WorkspaceGrid.ColumnDefinitions[4].MaxWidth = double.PositiveInfinity;
                WorkspaceGrid.ColumnDefinitions[4].Width = new GridLength(1.2, GridUnitType.Star);
            }
            else if (showLeft)
            {
                WorkspaceGrid.ColumnDefinitions[0].MinWidth = 190;
                WorkspaceGrid.ColumnDefinitions[0].MaxWidth = double.PositiveInfinity;
                WorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 4, false, 350, 300, 520);
            }
            else if (showRight)
            {
                StudioGridHelper.SetColumnExpanded(WorkspaceGrid, 0, false, 260, 190, 420);
                WorkspaceGrid.ColumnDefinitions[4].MinWidth = 300;
                WorkspaceGrid.ColumnDefinitions[4].MaxWidth = double.PositiveInfinity;
                WorkspaceGrid.ColumnDefinitions[4].Width = new GridLength(1, GridUnitType.Star);
            }
        }
    }

    private void OnFitBoundsRequested(object? sender, IReadOnlyList<(double Latitude, double Longitude)> points)
    {
        MapControl.FitBounds(points);
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => MapControl.ZoomIn();

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => MapControl.ZoomOut();
}
