using System;
using System.ComponentModel;
using System.IO;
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

public partial class MarkdownView : UserControl
{
    private int _pendingScrollRow = -1;
    private MarkdownViewModel? _subscribedVm;
    private readonly GridRowTracker _rowTracker;

    public MarkdownView()
    {
        InitializeComponent();
        ParagraphGrid.SelectionChanged += OnGridSelectionChanged;
        _rowTracker = new GridRowTracker(ParagraphGrid, () => DataContext as MarkdownViewModel);
        SearchBar.Closed += (_, _) => ParagraphGrid.Focus();
        RowNav.Closed += (_, _) => ParagraphGrid.Focus();
    }

    private async void OnRestoreCacheClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MarkdownViewModel vm) return;
        // Window(...) requires the classic desktop multi-window platform — constructing one at all
        // throws fatally on Browser/Android (ISingleViewApplicationLifetime has no windowing).
        if (TopLevel.GetTopLevel(this) is not Window parent)
        {
            vm.StatusText = "Историята на кеша не е налична на тази платформа.";
            return;
        }
        var window = new CacheHistoryWindow(vm.CacheService, isSubtitle: false);
        await window.ShowDialog(parent);
        vm.RefreshCacheInfo();
        if (window.SelectedKey != null)
            vm.LoadCacheFromKey(window.SelectedKey);
    }

    // ── Active row: restored and scrolled to on tab activation ──────────────
    // The DataGrid may not have realized rows yet right when the tab becomes visible, so
    // ScrollIntoView is re-issued a few times (see GridRowTracker.NavigateTo) until it settles.

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty) return;
        if (!change.GetNewValue<bool>()) return;

        RequestRowSuggestion();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RequestRowSuggestion();
    }

    private void RequestRowSuggestion()
    {
        if (DataContext is MarkdownViewModel vm)
            vm.RequestRestoreScroll();
        Dispatcher.UIThread.Post(RestoreOrScrollToPending, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _rowTracker.Detach();
        if (DataContext is MarkdownViewModel vm)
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
        if (DataContext is MarkdownViewModel vm)
        {
            _subscribedVm = vm;
            vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Dragging the splitter gives the input row a fixed height, which would stay as a gap.
        if (e.PropertyName == nameof(MarkdownViewModel.IsInputVisible))
        {
            ContentGrid.RowDefinitions[0].Height = GridLength.Auto;
            return;
        }

        if (e.PropertyName != nameof(MarkdownViewModel.ScrollToRow)) return;
        if (sender is not MarkdownViewModel vm || vm.ScrollToRow < 0) return;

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

    // ── Existing handlers ────────────────────────────────────────────────────

    private void OnParagraphGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ParagraphGrid).Properties.IsRightButtonPressed) return;

        if (e.Source is not Control source) return;
        var row = source.GetVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        if (row == null || row.DataContext == null) return;

        if (!row.IsSelected)
            ParagraphGrid.SelectedItem = row.DataContext;
    }

    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MarkdownViewModel vm)
        {
            var indices = ParagraphGrid.SelectedItems
                .OfType<MarkdownEntry>()
                .Select(entry => entry.Index - 1)
                .Where(i => i >= 0)
                .OrderBy(i => i)
                .ToList();
            vm.SetSelectedIndices(indices);
            if (indices.Count > 0)
                _rowTracker.RowSelected(indices[0]);
        }
    }

    private async void OnCopyResultClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MarkdownViewModel vm)
        {
            var text = vm.GetCombinedTranslation();
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(text);
                vm.StatusText = "Translation copied to clipboard.";
            }
        }
    }

    // ── Per-column context menu: copy selected rows' Original/Translation ──
    // Single selected row copies just that cell; multiple rows are joined as
    // separate paragraphs (see MarkdownViewModel.GetSelected*Text).

    private async void OnCopyOriginalClick(object? sender, RoutedEventArgs e) => await CopySelectedColumnAsync(isOriginal: true);

    private async void OnCopyTranslationClick(object? sender, RoutedEventArgs e) => await CopySelectedColumnAsync(isOriginal: false);

    private async Task CopySelectedColumnAsync(bool isOriginal)
    {
        if (DataContext is not MarkdownViewModel vm) return;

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
        if (DataContext is MarkdownViewModel vm)
            vm.DeleteSelectedCommand.Execute(null);
    }

    private void OnCopyOriginalToTranslationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MarkdownViewModel vm)
            vm.CopyOriginalToTranslationCommand.Execute(null);
    }

    // ── Single cells: shift one column against the other to line the rows up ─

    private void OnInsertOriginalCellClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MarkdownViewModel)?.InsertCellAbove(original: true);

    private void OnInsertTranslationCellClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MarkdownViewModel)?.InsertCellAbove(original: false);

    private void OnDeleteOriginalCellClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MarkdownViewModel)?.DeleteSelectedCells(original: true);

    private void OnDeleteTranslationCellClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MarkdownViewModel)?.DeleteSelectedCells(original: false);

    private void OnInsertRowBelowClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MarkdownViewModel vm)
            vm.InsertRowBelowCommand.Execute(null);
    }

    // ── Edit menu: search row, go to row, parsing ───────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.Control || DataContext is not MarkdownViewModel vm) return;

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

    private void OnParseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MarkdownViewModel vm) return;
        if (vm.HasTranslations && !string.IsNullOrWhiteSpace(vm.InputText))
            FlyoutBase.ShowAttachedFlyout(ParseBtn);
        else
            vm.ParseInputCommand.Execute(null);
    }

    private void OnParseConfirmClick(object? sender, RoutedEventArgs e)
    {
        FlyoutBase.GetAttachedFlyout(ParseBtn)?.Hide();
        if (DataContext is MarkdownViewModel vm)
            vm.ParseInputCommand.Execute(null);
    }

    private void OnParseCancelClick(object? sender, RoutedEventArgs e) =>
        FlyoutBase.GetAttachedFlyout(ParseBtn)?.Hide();

    private async void OnEditYamlFrontMatterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MarkdownViewModel vm) return;

        // Window(...) requires the classic desktop multi-window platform — constructing one at all
        // throws fatally on Browser/Android (ISingleViewApplicationLifetime has no windowing).
        if (TopLevel.GetTopLevel(this) is not Window parent)
        {
            vm.StatusText = "Редакторът за YAML заглавие не е наличен на тази платформа.";
            return;
        }

        var (title, author, topic, date, toc) = vm.GetFrontMatterFields();
        var window = new YamlFrontMatterWindow(title, author, topic, date, toc);
        await window.ShowDialog(parent);

        if (!window.Saved) return;

        var dateText = window.DateValue?.ToString("yyyy-MM-dd") ?? "";
        vm.SetFrontMatterFields(window.TitleText, window.AuthorText, window.TopicText, dateText, window.TocChecked);
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Markdown File",
            AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.markdown"] },
                new FilePickerFileType("All Files") { Patterns = ["*"] }
            ]
        });

        if (files.Count > 0 && DataContext is MarkdownViewModel vm)
            await vm.LoadFileAsync(files[0]);
    }

    private async void OnImportEbookClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        if (DataContext is not MarkdownViewModel vm) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import EPUB/FB2",
            AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("Ebook") { Patterns = ["*.epub", "*.fb2"] },
                new FilePickerFileType("All Files") { Patterns = ["*"] }
            ]
        });

        if (files.Count == 0) return;

        var sourcePath = files[0].Path.LocalPath;
        var outputRoot = vm.EbookWorkingFolder;

        if (string.IsNullOrWhiteSpace(outputRoot) || !Directory.Exists(outputRoot))
        {
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select working folder for ebook import",
                AllowMultiple = false
            });

            if (folders.Count == 0)
            {
                vm.StatusText = "Import canceled. Working folder not set.";
                return;
            }

            outputRoot = folders[0].Path.LocalPath;
            vm.UpdateEbookWorkingFolder(outputRoot);
        }

        await vm.ImportEbookAsync(sourcePath, outputRoot);
    }

    // Posted, so the menu the click came from is gone before the question opens in its place.
    private void OnCloseFileClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => FlyoutBase.ShowAttachedFlyout(FileMenuBtn));

    private void OnCloseFileConfirmClick(object? sender, RoutedEventArgs e)
    {
        FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();
        if (DataContext is MarkdownViewModel vm)
            vm.CloseFile();
    }

    private void OnCloseFileCancelClick(object? sender, RoutedEventArgs e) => FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();

    private async void OnCloseFileSaveClick(object? sender, RoutedEventArgs e)
    {
        FlyoutBase.GetAttachedFlyout(FileMenuBtn)?.Hide();
        if (DataContext is not MarkdownViewModel vm || !await SaveTranslationWithPickerAsync(vm)) return;

        var saved = vm.StatusText; // may hold a warning about the saved text
        vm.CloseFile();
        vm.StatusText = $"{saved} · {vm.StatusText}";
    }

    private async void OnLoadTranslationClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        if (DataContext is not MarkdownViewModel vm || !vm.CanLoadTranslation()) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Translation",
            AllowMultiple = false,
            FileTypeFilter = [
                new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.markdown"] },
                new FilePickerFileType("All Files") { Patterns = ["*"] }
            ]
        });

        if (files.Count > 0)
            await vm.LoadTranslationAsync(files[0]);
    }

    private async void OnSaveFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MarkdownViewModel vm)
            await SaveTranslationWithPickerAsync(vm);
    }

    /// <summary>Returns false when the user cancelled the picker or the file could not be written.</summary>
    private async Task<bool> SaveTranslationWithPickerAsync(MarkdownViewModel vm)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return false;

        var suggestedName = vm.LoadedFilePath is not null
            ? System.IO.Path.GetFileNameWithoutExtension(vm.LoadedFilePath) + "_translated.md"
            : "translation.md";

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Translation",
            DefaultExtension = "md",
            SuggestedFileName = suggestedName,
            FileTypeChoices = [
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] }
            ]
        });

        if (file == null) return false;
        try
        {
            await vm.SaveTranslationAsync(file);
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            vm.StatusText = $"Error: {ex.Message}";
            return false;
        }
    }

    private async void OnSaveOriginalClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        if (DataContext is not MarkdownViewModel vm) return;

        // If a file is already loaded at a real, reusable path, save directly without prompting.
        // On Browser/Android, LoadedFilePath may just be a display name with no path to reopen
        // (Path.IsPathRooted is false for those), so fall back to the picker in that case.
        if (vm.LoadedFilePath is not null && System.IO.Path.IsPathRooted(vm.LoadedFilePath))
        {
            vm.SaveOriginal(vm.LoadedFilePath);
            return;
        }

        await ShowSaveOriginalDialog(topLevel, vm);
    }

    private async void OnSaveOriginalAsClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        if (DataContext is not MarkdownViewModel vm) return;

        await ShowSaveOriginalDialog(topLevel, vm);
    }

    private async Task ShowSaveOriginalDialog(TopLevel topLevel, MarkdownViewModel vm)
    {
        var suggestedName = vm.LoadedFilePath is not null
            ? System.IO.Path.GetFileName(vm.LoadedFilePath)
            : "original.md";

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Original Text",
            DefaultExtension = "md",
            SuggestedFileName = suggestedName,
            FileTypeChoices = [
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
                new FilePickerFileType("Text") { Patterns = ["*.txt"] },
                new FilePickerFileType("All Files") { Patterns = ["*"] }
            ]
        });

        if (file != null)
            await vm.SaveOriginalAsync(file);
    }
}

