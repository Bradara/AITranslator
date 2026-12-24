using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AITrans.Models;
using AITrans.ViewModels;

namespace AITrans.Views;

public partial class FlashcardsView : UserControl
{
    public FlashcardsView()
    {
        InitializeComponent();
    }

    private FlashcardsViewModel? Vm => DataContext as FlashcardsViewModel;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && change.GetNewValue<bool>() && Vm != null && Vm.WordList.Count > 0)
            Vm.IsWordListVisible = true;
    }

    // ── In-place editing in the word list ─────────────────────────────────────

    private void OnWordDoubleTapped(object? sender, TappedEventArgs e)
    {
        // A fast double click on one of the row's buttons is not an edit
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) != null) return;
        if (sender is Panel row) BeginWordEdit(row);
    }

    private void OnEditWordClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Parent: Panel row }) BeginWordEdit(row);
    }

    private static void BeginWordEdit(Panel row)
    {
        if (row.DataContext is not WordListEntry { IsEditing: false } entry) return;
        FlashcardsViewModel.BeginWordEdit(entry);

        // The box has just become visible; it can take the focus after the next layout pass
        var box = row.GetVisualDescendants().OfType<TextBox>().First();
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private async void OnWordBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm == null || sender is not TextBox { DataContext: WordListEntry entry }) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await Vm.CommitWordEditAsync(entry); // stays open when the word can't be used
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FlashcardsViewModel.CancelWordEdit(entry);
        }
    }

    private async void OnWordBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || sender is not TextBox { DataContext: WordListEntry entry }) return;
        if (!await Vm.CommitWordEditAsync(entry))
            FlashcardsViewModel.CancelWordEdit(entry);
    }

    // ── Open "All cards" modal window ─────────────────────────────────────────

    private async void OnShowAllCardsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        // Window(...) requires the classic desktop multi-window platform — constructing one at all
        // throws fatally on Browser/Android (ISingleViewApplicationLifetime has no windowing).
        if (TopLevel.GetTopLevel(this) is not Window parent)
        {
            Vm.StatusText = "Редакторът за всички карти не е наличен на тази платформа.";
            return;
        }
        var window = new FlashCardEditWindow(Vm.FlashcardService, Vm.Cards);
        await window.ShowDialog(parent);
        // Cards may have been edited, deleted or moved to another category
        Vm.RebuildAfterEdit();
    }

    // ── CSV import (file dialog) ──────────────────────────────────────────────

    private async void OnImportCsvClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title       = "Избери CSV файл за импорт",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV файлове") { Patterns = ["*.csv"] },
                new FilePickerFileType("Всички файлове") { Patterns = ["*"] }
            ]
        });

        if (files.Count > 0 && Vm != null)
            await Vm.ImportCsvCommand.ExecuteAsync(files[0].Path.LocalPath);
    }

    // ── CSV export (file dialog) ──────────────────────────────────────────────

    private async void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title           = "Запази карти като CSV",
            SuggestedFileName = "flashcards.csv",
            FileTypeChoices =
            [
                new FilePickerFileType("CSV файлове") { Patterns = ["*.csv"] },
                new FilePickerFileType("Всички файлове") { Patterns = ["*"] }
            ]
        });

        if (file != null && Vm != null)
            await Vm.ExportCsvCommand.ExecuteAsync(file.Path.LocalPath);
    }

    // ── Submit answer on Enter key in the answer TextBox ────────────────────

    private async void OnAnswerBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Vm != null)
            await Vm.SubmitAnswerCommand.ExecuteAsync(null);
    }
}
