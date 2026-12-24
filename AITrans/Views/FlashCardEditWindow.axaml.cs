using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AITrans.Models;
using AITrans.Services;
using AITrans.ViewModels;

namespace AITrans.Views;

/// <summary>
/// Modal window for viewing, editing and deleting all flash cards.
/// Pass the live <see cref="ObservableCollection{FlashCard}"/> so the main view
/// reflects changes immediately after the window closes.
/// </summary>
public partial class FlashCardEditWindow : Window
{
    /// <summary>Exposed as x:Static so the Rating ComboBox can use it as ItemsSource.</summary>
    public static readonly CardRating[] RatingValues = Enum.GetValues<CardRating>();

    private readonly FlashcardService _service;
    private readonly ObservableCollection<FlashCard> _cards;

    // Current search term and sort state
    private string _search = "";
    private string _sortProperty = "";
    private bool   _sortAscending = true;

    private CategoryOption _category = CategoryOption.All;
    private bool _refreshingCategories;

    // Parameterless ctor required by Avalonia XAML compiler
    public FlashCardEditWindow()
    {
        InitializeComponent();
        _service = null!;
        _cards   = null!;
    }

    public FlashCardEditWindow(FlashcardService service, ObservableCollection<FlashCard> cards)
    {
        _service = service;
        _cards   = cards;
        InitializeComponent();
        RefreshCategories();
        ApplyView();
    }

    // ── Categories ────────────────────────────────────────────────────────────

    /// <summary>Rebuilds the filter entries and suggestions; an unused category falls back to all cards.</summary>
    private void RefreshCategories()
    {
        var options = CategoryOption.Build(_cards);
        _category = CategoryOption.Find(options, _category.Value);

        _refreshingCategories = true;
        CategoryFilterBox.ItemsSource  = options;
        CategoryFilterBox.SelectedItem = _category;
        _refreshingCategories = false;

        BulkCategoryBox.ItemsSource = CardCategories.Names(_cards);
    }

    private void OnCategoryFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingCategories || CategoryFilterBox.SelectedItem is not CategoryOption option) return;
        _category = option;
        ApplyView();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        int count = CardsGrid.SelectedItems.Count;
        BulkCategoryButton.IsEnabled = count > 0;
        BulkStatus.Text = count == 0 ? "Избери редове с Ctrl/Shift + клик" : $"Избрани: {count}";
    }

    private async void OnSetCategoryClick(object? sender, RoutedEventArgs e)
    {
        CardsGrid.CommitEdit();
        var selected = CardsGrid.SelectedItems.OfType<FlashCard>().ToList();
        if (selected.Count == 0) return;

        var category = CardCategories.Normalize(BulkCategoryBox.Text, _cards);
        await _service.SetCategoryAsync(selected, category);

        RefreshCategories();
        ApplyView();
        BulkStatus.Text = category.Length == 0
            ? $"Без категория: {selected.Count} карти"
            : $"„{category}“ → {selected.Count} карти";
    }

    // ── Search ────────────────────────────────────────────────────────────────

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text ?? "";
        ApplyView();
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";   // triggers OnSearchTextChanged
    }

    // ── Sorting ───────────────────────────────────────────────────────────────

    private void OnColumnSorting(object? sender, DataGridColumnEventArgs e)
    {
        var prop = e.Column.SortMemberPath;
        if (string.IsNullOrEmpty(prop)) return;

        if (_sortProperty == prop)
            _sortAscending = !_sortAscending;
        else
        {
            _sortProperty  = prop;
            _sortAscending = true;
        }

        ApplyView();
        e.Handled = true; // prevent default sort (we manage ItemsSource ourselves)
    }

    // ── Filter + sort → rebind ────────────────────────────────────────────────

    private void ApplyView()
    {
        IEnumerable<FlashCard> view = _category.Filter(_cards);

        // Filter
        if (!string.IsNullOrWhiteSpace(_search))
        {
            var term = _search.Trim();
            view = view.Where(c =>
                c.FrontText.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.BackText .Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.UsageText.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                c.Category .Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        // Sort
        view = _sortProperty switch
        {
            nameof(FlashCard.FrontText)    => _sortAscending ? view.OrderBy(c => c.FrontText)    : view.OrderByDescending(c => c.FrontText),
            nameof(FlashCard.BackText)     => _sortAscending ? view.OrderBy(c => c.BackText)     : view.OrderByDescending(c => c.BackText),
            nameof(FlashCard.UsageText)    => _sortAscending ? view.OrderBy(c => c.UsageText)    : view.OrderByDescending(c => c.UsageText),
            nameof(FlashCard.Category)     => _sortAscending ? view.OrderBy(c => c.Category)     : view.OrderByDescending(c => c.Category),
            nameof(FlashCard.CorrectCount) => _sortAscending ? view.OrderBy(c => c.CorrectCount) : view.OrderByDescending(c => c.CorrectCount),
            nameof(FlashCard.WrongCount)   => _sortAscending ? view.OrderBy(c => c.WrongCount)   : view.OrderByDescending(c => c.WrongCount),
            nameof(FlashCard.Rating)       => _sortAscending ? view.OrderBy(c => c.Rating)       : view.OrderByDescending(c => c.Rating),
            _ => view
        };

        CardsGrid.ItemsSource = view.ToList();
    }

    // ── Cell key handling ─────────────────────────────────────────────────────

    /// <summary>
    /// Ctrl+Enter inserts a newline at the caret.
    /// Plain Enter is NOT handled here — it bubbles up to the DataGrid which commits the edit.
    /// </summary>
    private void OnCellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return && e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && sender is TextBox tb)
        {
            var idx  = tb.CaretIndex;
            var text = tb.Text ?? "";
            tb.Text       = text.Insert(idx, "\n");
            tb.CaretIndex = idx + 1;
            e.Handled     = true;
        }
    }

    // ── Cell edit ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The card as it was before the current cell edit. The editors write to the card on every
    /// keystroke, so cancelling has to put the old values back.
    /// </summary>
    private (string Front, string Back, string Usage, string Category, CardRating Rating) _beforeEdit;

    private void OnBeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.DataContext is FlashCard card)
            _beforeEdit = (card.FrontText, card.BackText, card.UsageText, card.Category, card.Rating);
    }

    private async void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.Row.DataContext is not FlashCard card) return;
        if (e.EditAction != DataGridEditAction.Commit)
        {
            (card.FrontText, card.BackText, card.UsageText, card.Category, card.Rating) = _beforeEdit;
            return;
        }

        await Task.Yield();
        card.Category = CardCategories.Normalize(card.Category, _cards, except: card);
        await _service.UpdateCardAsync(card);

        RefreshCategories();
        // Refresh view to reflect any text changes in the filter
        ApplyView();
    }

    // ── Delete button ─────────────────────────────────────────────────────────

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (btn.DataContext is not FlashCard card) return;

        await _service.DeleteCardAsync(card.Id);
        _cards.Remove(card);
        RefreshCategories();
        ApplyView();
    }

    // ── Close ─────────────────────────────────────────────────────────────────

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
