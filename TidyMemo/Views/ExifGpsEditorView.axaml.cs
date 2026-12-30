using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
            _boundViewModel.FitBoundsRequested -= OnFitBoundsRequested;

        _boundViewModel = DataContext as ExifGpsEditorViewModel;

        if (_boundViewModel != null)
            _boundViewModel.FitBoundsRequested += OnFitBoundsRequested;
    }

    private void OnFitBoundsRequested(object? sender, IReadOnlyList<(double Latitude, double Longitude)> points)
    {
        MapControl.FitBounds(points);
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e)
    {
        MapControl.ZoomIn();
    }

    private void OnZoomOutClick(object? sender, RoutedEventArgs e)
    {
        MapControl.ZoomOut();
    }
}
