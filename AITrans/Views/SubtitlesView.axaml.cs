using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AITrans.Models;
using AITrans.ViewModels;

namespace AITrans.Views;

public partial class SubtitlesView : UserControl
{
    private readonly GridRowTracker _rowTracker;
    private int _pendingScrollRow = -1;
    private SubtitlesViewModel? _subscribedVm;

    public SubtitlesView()
    {
        InitializeComponent();
        SubtitleGrid.SelectionChanged += OnGridSelectionChanged;
        _rowTracker = new GridRowTracker(SubtitleGrid, () => DataContext as SubtitlesViewModel);
        SearchBar.Closed += (_, _) => SubtitleGrid.Focus();
        RowNav.Closed += (_, _) => SubtitleGrid.Focus();
    }

    // ── Active row: restored and scrolled to on tab activation ──────────────

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty) return;

        if (!change.GetNewValue<bool>()) return;

        if (DataContext is SubtitlesViewModel vm)
            vm.RequestRestoreScroll();
        Dispatcher.UIThread.Post(RestoreOrScrollToPending, DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is SubtitlesViewModel vm)
            vm.RequestRestoreScroll();
        Dispatcher.UIThread.Post(RestoreOrScrollToPending, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _rowTracker.Detach();
        if (DataContext is SubtitlesViewModel vm)
            vm.PersistSessionState();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedVm != null)
        {
            _subscribedVm.PropertyChanged -= OnVmPropertyChanged;
            _subscribedVm = null;
        }
        if (DataContext is SubtitlesViewModel vm)
        {
            _subscribedVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
            UpdateColumnsForMode(vm);
        }
    }

    /// <summary>The second column shows the time code for SRT and the JSON key for HoMM3 map texts.</summary>
    private void UpdateColumnsForMode(SubtitlesViewModel vm)
    {
        if (SubtitleGrid?.Columns.Count > 1 && SubtitleGrid.Columns[1] is { } timeColumn)
        {
            timeColumn.Header = vm.IsMapTextsMode ? "Key" : "Time";
            timeColumn.Width = new DataGridLength(vm.IsMapTextsMode ? 260 : 180);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubtitlesViewModel.IsMapTextsMode) && sender is SubtitlesViewModel modeVm)
        {
            UpdateColumnsForMode(modeVm);
            return;
        }
        if (e.PropertyName != nameof(SubtitlesViewModel.ScrollToRow)) return;
        if (sender is not SubtitlesViewModel vm || vm.ScrollToRow < 0) return;

        _pendingScrollRow = vm.ScrollToRow;
        vm.ScrollToRow = -1; // consume the signal

        if (IsVisible)
            Dispatcher.UIThread.Post(RestoreOrScrollToPending, DispatcherPriority.Loaded);
    }

    private void RestoreOrScrollToPending()
    {
        _rowTracker.Attach();
        if (_pendingScrollRow < 0) return;
        var rowIndex = _pendingScrollRow;
        _pendingScrollRow = -1;
        _rowTracker.NavigateTo(rowIndex);
    }

    private void OnSubtitleGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SubtitleGrid).Properties.IsRightButtonPressed) return;

        if (e.Source is not Control source) return;
        var row = source.GetVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        if (row == null || row.DataContext == null) return;

        if (!row.IsSelected)
            SubtitleGrid.SelectedItem = row.DataContext;
    }

    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is SubtitlesViewModel vm)
        {
            var indices = SubtitleGrid.SelectedItems
                .OfType<SrtEntry>()
                .Select(entry => entry.Index - 1) // SRT index is 1-based, collection is 0-based
                .Where(i => i >= 0)
                .OrderBy(i => i)
                .ToList();
            vm.SetSelectedIndices(indices);
            if (indices.Count > 0)
                _rowTracker.RowSelected(indices[0]);
        }
    }

    // ── Per-column context menu: copy selected rows' Original/Translation ──
    // Single selected row copies just that cell; multiple rows are joined as
    // separate entries (see SubtitlesViewModel.GetSelected*Text).

    private async void OnCopyOriginalClick(object? sender, RoutedEventArgs e) => await CopySelectedColumnAsync(isOriginal: true);

    private async void OnCopyTranslationClick(object? sender, RoutedEventArgs e) => await CopySelectedColumnAsync(isOriginal: false);

    private async Task CopySelectedColumnAsync(bool isOriginal)
    {
        if (DataContext is not SubtitlesViewModel vm) return;

        var text = isOriginal ? vm.GetSelectedOriginalText() : vm.GetSelectedTranslatedText();
        if (string.IsNullOrEmpty(text))
        {
            vm.StatusText = "No rows selected.";
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;

        await clipboard.SetTextAsync(text);
        vm.StatusText = isOriginal ? "Original text copied to clipboard." : "Translation copied to clipboard.";
    }

    private void OnDeleteSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SubtitlesViewModel vm)
            vm.DeleteSelectedCommand.Execute(null);
    }

    private void OnInsertRowBelowClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SubtitlesViewModel vm)
            vm.InsertRowBelowCommand.Execute(null);
    }

    // ── Edit menu: search row, go to row ───────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.Control || DataContext is not SubtitlesViewModel vm) return;

        if (e.Key == Key.F)
        {
            if (vm.IsSearchVisible) SearchBar.FocusSearch();
            else vm.IsSearchVisible = true;
            e.Handled = true;
        }
        else if (e.Key == Key.G && vm.Rows.Count > 0)
        {
            RowNav.FocusBox();
            e.Handled = true;
        }
    }

    private void OnGoToRowMenuClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(RowNav.FocusBox, DispatcherPriority.Background);

    private async void OnRestoreCacheClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SubtitlesViewModel vm) return;
        // Window(...) requires the classic desktop multi-window platform — constructing one at all
        // throws fatally on Browser/Android (ISingleViewApplicationLifetime has no windowing).
        if (TopLevel.GetTopLevel(this) is not Window parent)
        {
            vm.StatusText = "Историята на кеша не е налична на тази платформа.";
            return;
        }
        var window = new CacheHistoryWindow(vm.CacheService, isSubtitle: true);
        await window.ShowDialog(parent);
        vm.RefreshCacheInfo();
        if (window.SelectedKey != null)
            vm.LoadCacheFromKey(window.SelectedKey);
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open SRT or Heroes 3 map texts",
            AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("SRT subtitles / Heroes 3 map texts") { Patterns = ["*.srt", "*.json"] },
                new FilePickerFileType("SRT Subtitles") { Patterns = ["*.srt"] },
                new FilePickerFileType("Heroes 3 map texts (homm-hub.com)") { Patterns = ["*.json"] }
            ]
        });

        if (files.Count > 0 && DataContext is SubtitlesViewModel vm2)
        {
            await vm2.LoadFileAsync(files[0]);
        }
    }

    // Posted, so the menu the click came from is gone before the question opens in its place.
    private void OnCloseFileClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => FlyoutBase.ShowAttachedFlyout(FileMenuBtn));

    private void OnCloseFileConfirmClick(object? sender, RoutedEventArgs e)
    {
        FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();
        if (DataContext is SubtitlesViewModel vm)
            vm.CloseFile();
    }

    private void OnCloseFileCancelClick(object? sender, RoutedEventArgs e) => FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();

    private async void OnCloseFileSaveClick(object? sender, RoutedEventArgs e)
    {
        FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();
        if (DataContext is not SubtitlesViewModel vm || !await SaveTranslationWithPickerAsync(vm)) return;

        var saved = vm.StatusText; // may hold a warning about the saved text
        vm.CloseFile();
        vm.StatusText = $"{saved} · {vm.StatusText}";
    }

    private async void OnLoadTranslationClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        if (DataContext is not SubtitlesViewModel vm || !vm.CanLoadTranslation()) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Translation",
            AllowMultiple = false,
            FileTypeFilter = [
                vm.IsMapTextsMode
                    ? new FilePickerFileType("Heroes 3 map texts (homm-hub.com)") { Patterns = ["*.json"] }
                    : new FilePickerFileType("SRT Subtitles") { Patterns = ["*.srt"] }
            ]
        });

        if (files.Count > 0)
            await vm.LoadTranslationAsync(files[0]);
    }

    private async void OnSaveFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SubtitlesViewModel vm)
            await SaveTranslationWithPickerAsync(vm);
    }

    /// <summary>Returns false when the user cancelled the picker or the file could not be written.</summary>
    private async Task<bool> SaveTranslationWithPickerAsync(SubtitlesViewModel vm)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return false;
        var mapTexts = vm.IsMapTextsMode;
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = mapTexts ? "Save translated map texts" : "Save Translated SRT",
            DefaultExtension = mapTexts ? "json" : "srt",
            SuggestedFileName = vm.SuggestedSaveFileName(),
            FileTypeChoices = [
                mapTexts
                    ? new FilePickerFileType("Heroes 3 map texts (homm-hub.com)") { Patterns = ["*.json"] }
                    : new FilePickerFileType("SRT Subtitles") { Patterns = ["*.srt"] }
            ]
        });

        if (file == null) return false;
        try
        {
            await vm.SaveFileAsync(file);
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            vm.StatusText = $"Error: {ex.Message}";
            return false;
        }
    }
}
