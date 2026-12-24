using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AITrans.ViewModels;

namespace AITrans.Views;

/// <summary>Scrolls a tab's grid to a row and reports its current row back to the view-model: the one
/// last navigated to or clicked while it is in view, otherwise the topmost visible one.</summary>
public sealed class GridRowTracker(DataGrid grid, Func<TranslationGridViewModel?> getVm)
{
    private ScrollBar? _scrollBar;
    private int _navigatedRow = -1;
    private bool _navigating;

    /// <summary>Starts following the grid's scrolling. Safe to call again: the scroll bar exists only
    /// once the grid's template is applied.</summary>
    public void Attach()
    {
        // The grid's own scroll bar. DataGrid scrolls without a ScrollViewer — the only ones inside
        // it belong to the text boxes in the cells.
        var bar = grid.GetVisualDescendants().OfType<ScrollBar>()
            .FirstOrDefault(b => b.TemplatedParent == grid && b.Orientation == Orientation.Vertical);
        if (bar == null || bar == _scrollBar) return;

        Detach();
        _scrollBar = bar;
        bar.ValueChanged += OnScrolled;
    }

    public void Detach()
    {
        if (_scrollBar != null) _scrollBar.ValueChanged -= OnScrolled;
        _scrollBar = null;
    }

    /// <summary>A clicked row is the current one, just like a navigated one.</summary>
    public void RowSelected(int rowIndex) => _navigatedRow = rowIndex;

    /// <summary>
    /// Right after the tab becomes visible, the DataGrid's virtualized rows may not be realized
    /// yet, so the first ScrollIntoView can silently miss. Re-issuing it a couple more times over
    /// the following dispatcher cycles lets it settle once layout has caught up.
    /// </summary>
    public void NavigateTo(int rowIndex, int attemptsLeft = 3)
    {
        _navigatedRow = rowIndex;
        _navigating = true;
        if (getVm()?.Rows is { Count: > 0 } rows)
            grid.ScrollIntoView(rows[Math.Clamp(rowIndex, 0, rows.Count - 1)], null);

        Dispatcher.UIThread.Post(() =>
        {
            if (attemptsLeft > 1)
            {
                NavigateTo(rowIndex, attemptsLeft - 1);
                return;
            }
            _navigating = false;
            UpdateActiveRow();
        }, DispatcherPriority.Background);
    }

    // Deferred until after layout — rows aren't re-arranged for the new offset yet at the
    // moment ValueChanged fires, so reading Bounds/TranslatePoint here would be stale
    // and pick a row a few positions off from what's actually on screen.
    private void OnScrolled(object? sender, RangeBaseValueChangedEventArgs e) =>
        Dispatcher.UIThread.Post(UpdateActiveRow, DispatcherPriority.Loaded);

    private void UpdateActiveRow()
    {
        if (_navigating || getVm() is not { } vm) return;

        var visible = grid.GetVisualDescendants().OfType<DataGridRow>()
            .Where(r => r.IsVisible) // the others are recycled
            .Select(r => (r.Index, Top: r.TranslatePoint(new Point(0, 0), grid)?.Y, r.Bounds.Height))
            .Where(r => r.Top + r.Height > 0 && r.Top < grid.Bounds.Height)
            .OrderBy(r => r.Top)
            .ToList();

        // The row we navigated to is rarely the topmost one (ScrollIntoView scrolls as little as
        // possible); it stays the current row until it is scrolled out of view.
        if (_navigatedRow >= 0 && visible.Any(r => r.Index == _navigatedRow))
        {
            vm.NotifyActiveRow(_navigatedRow);
            return;
        }
        _navigatedRow = -1;
        if (visible.Count > 0)
            vm.NotifyActiveRow(visible[0].Index);
    }
}
