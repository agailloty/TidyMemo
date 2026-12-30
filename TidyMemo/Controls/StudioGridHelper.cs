using System.Runtime.CompilerServices;
using Avalonia.Controls;

namespace TidyMemo.Controls;

/// <summary>
/// Cleanly collapses and restores Pixel-sized Grid columns/rows alongside a Star (*) center pane,
/// preventing GridSplitter from converting the center pane into fixed pixels or leaving empty gaps on window resize.
/// </summary>
public static class StudioGridHelper
{
    private sealed class SavedLength { public double Value; }
    private static readonly ConditionalWeakTable<DefinitionBase, SavedLength> SavedLengths = new();

    public static void SetColumnExpanded(Grid grid, int columnIndex, bool isExpanded, double defaultWidth, double minWidth, double maxWidth)
    {
        if (columnIndex < 0 || columnIndex >= grid.ColumnDefinitions.Count)
            return;

        var col = grid.ColumnDefinitions[columnIndex];
        if (isExpanded)
        {
            var restoreWidth = SavedLengths.TryGetValue(col, out var saved) && saved.Value >= minWidth
                ? saved.Value
                : defaultWidth;
            col.MinWidth = minWidth;
            col.MaxWidth = maxWidth;
            col.Width = new GridLength(restoreWidth, GridUnitType.Pixel);
        }
        else
        {
            if (col.ActualWidth >= minWidth)
                SavedLengths.GetOrCreateValue(col).Value = col.ActualWidth;
            col.MinWidth = 0;
            col.MaxWidth = double.PositiveInfinity;
            col.Width = new GridLength(0, GridUnitType.Pixel);
        }
    }

    public static void SetRowExpanded(Grid grid, int rowIndex, bool isExpanded, double defaultHeight, double minHeight, double maxHeight)
    {
        if (rowIndex < 0 || rowIndex >= grid.RowDefinitions.Count)
            return;

        var row = grid.RowDefinitions[rowIndex];
        if (isExpanded)
        {
            var restoreHeight = SavedLengths.TryGetValue(row, out var saved) && saved.Value >= minHeight
                ? saved.Value
                : defaultHeight;
            row.MinHeight = minHeight;
            row.MaxHeight = maxHeight;
            row.Height = new GridLength(restoreHeight, GridUnitType.Pixel);
        }
        else
        {
            if (row.ActualHeight >= minHeight)
                SavedLengths.GetOrCreateValue(row).Value = row.ActualHeight;
            row.MinHeight = 0;
            row.MaxHeight = double.PositiveInfinity;
            row.Height = new GridLength(0, GridUnitType.Pixel);
        }
    }
}
