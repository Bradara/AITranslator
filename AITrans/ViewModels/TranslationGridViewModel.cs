using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AITrans.Models;

namespace AITrans.ViewModels;

/// <summary>What the Markdown and Subtitles tabs share around their Original/Translation grid: the
/// current row and going to another one, and search and replace.</summary>
public abstract partial class TranslationGridViewModel : ViewModelBase
{
    /// <summary>The rows of the grid. Implementations raise its change when the collection is replaced.</summary>
    public abstract IReadOnlyList<ITranslationRow> Rows { get; }

    /// <summary>Makes a row (0-based) the current one, without scrolling to it.</summary>
    public abstract void NotifyActiveRow(int idx);

    [ObservableProperty]
    private string _statusText = "Ready";

    /// <summary>Set by commands to signal the view to scroll to a specific row index. View resets to -1 after handling.</summary>
    [ObservableProperty]
    private int _scrollToRow = -1;

    /// <summary>1-based row number currently active (last clicked/scrolled-to), shown next to the "go to row" navigator.</summary>
    [ObservableProperty]
    private int _currentRowNumber = 1;

    /// <summary>Bound to the "go to row" navigator input.</summary>
    [ObservableProperty]
    private int _goToRowNumber = 1;

    /// <summary>Bound to the search box; searches original and translated text.</summary>
    [ObservableProperty]
    private string _searchText = "";

    /// <summary>Shows the current match position, e.g. "3 / 7", or "No matches".</summary>
    [ObservableProperty]
    private string _searchStatusText = "";

    /// <summary>Bound to the replace box; replaces occurrences of SearchText within TranslatedText only.</summary>
    [ObservableProperty]
    private string _replaceText = "";

    /// <summary>Toggled by the regex button; when true, SearchText is interpreted as a .NET regular expression.</summary>
    [ObservableProperty]
    private bool _isRegexSearch;

    /// <summary>Shows the search and replace row. While it is hidden nothing is highlighted.</summary>
    [ObservableProperty]
    private bool _isSearchVisible;

    private List<int> _searchMatchIndices = [];
    private int _currentSearchMatchPos = -1;
    private Regex? _compiledSearchRegex;

    [RelayCommand]
    private void GoToRow()
    {
        if (Rows.Count == 0) return;
        var idx = Math.Clamp(GoToRowNumber - 1, 0, Rows.Count - 1);
        NotifyActiveRow(idx);
        ScrollToRow = idx;
    }

    // ── Search: highlights matching rows and steps through them ─────────────

    partial void OnSearchTextChanged(string value) => PerformSearch();

    partial void OnIsRegexSearchChanged(bool value) => PerformSearch();

    partial void OnIsSearchVisibleChanged(bool value) => PerformSearch();

    [RelayCommand]
    private void CloseSearch() => IsSearchVisible = false;

    // The go-to box doubles as the current row indicator.
    partial void OnCurrentRowNumberChanged(int value) => GoToRowNumber = value;

    protected void PerformSearch() => RecomputeSearchMatches(keepPosition: false);

    /// <summary>Re-scans Rows for SearchText and refreshes highlight state.
    /// When <paramref name="keepPosition"/> is true (used after a Replace), the current
    /// position in the match list is preserved/clamped instead of jumping back to the first
    /// match — since a replaced row typically drops out of the list, this naturally lands on
    /// what was the next match.</summary>
    protected void RecomputeSearchMatches(bool keepPosition)
    {
        foreach (var p in Rows)
        {
            p.IsSearchMatch = false;
            p.IsCurrentSearchMatch = false;
        }

        var term = IsSearchVisible ? SearchText.Trim() : "";
        if (term.Length == 0)
        {
            _searchMatchIndices = [];
            _currentSearchMatchPos = -1;
            _compiledSearchRegex = null;
            SearchStatusText = "";
            return;
        }

        if (IsRegexSearch)
        {
            try
            {
                _compiledSearchRegex = new Regex(term, RegexOptions.IgnoreCase);
            }
            catch (ArgumentException)
            {
                _searchMatchIndices = [];
                _currentSearchMatchPos = -1;
                SearchStatusText = "Invalid regex";
                return;
            }
        }
        else
        {
            _compiledSearchRegex = null;
        }

        _searchMatchIndices = Rows
            .Select((p, i) => (p, i))
            .Where(t => Contains(t.p.OriginalText, term) || Contains(t.p.TranslatedText, term))
            .Select(t => t.i)
            .ToList();

        foreach (var idx in _searchMatchIndices)
            Rows[idx].IsSearchMatch = true;

        if (_searchMatchIndices.Count == 0)
        {
            _currentSearchMatchPos = -1;
            SearchStatusText = "No matches";
            return;
        }

        _currentSearchMatchPos = keepPosition
            ? Math.Clamp(_currentSearchMatchPos, 0, _searchMatchIndices.Count - 1)
            : 0;
        GoToCurrentSearchMatch();
    }

    private bool Contains(string? text, string term)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return _compiledSearchRegex is { } regex
            ? regex.IsMatch(text)
            : text.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private int CountOccurrences(string? text, string term)
    {
        if (string.IsNullOrEmpty(text) || term.Length == 0) return 0;

        if (_compiledSearchRegex is { } regex)
            return regex.Matches(text).Count;

        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(term, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            idx += term.Length;
        }
        return count;
    }

    /// <summary>Replaces matches of SearchText within <paramref name="text"/> with ReplaceText,
    /// using regex replacement (so $1 etc. backreferences work) when regex mode is on.</summary>
    private string ReplaceMatches(string text, string term)
        => _compiledSearchRegex is { } regex
            ? regex.Replace(text, ReplaceText)
            : text.Replace(term, ReplaceText, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void FindNext()
    {
        if (_searchMatchIndices.Count == 0) return;
        _currentSearchMatchPos = (_currentSearchMatchPos + 1) % _searchMatchIndices.Count;
        GoToCurrentSearchMatch();
    }

    [RelayCommand]
    private void FindPrevious()
    {
        if (_searchMatchIndices.Count == 0) return;
        _currentSearchMatchPos = (_currentSearchMatchPos - 1 + _searchMatchIndices.Count) % _searchMatchIndices.Count;
        GoToCurrentSearchMatch();
    }

    private void GoToCurrentSearchMatch()
    {
        foreach (var idx in _searchMatchIndices)
            Rows[idx].IsCurrentSearchMatch = false;

        var rowIndex = _searchMatchIndices[_currentSearchMatchPos];
        Rows[rowIndex].IsCurrentSearchMatch = true;
        SearchStatusText = $"{_currentSearchMatchPos + 1} / {_searchMatchIndices.Count}";
        ScrollToRow = rowIndex;
    }

    /// <summary>Replaces all occurrences of SearchText in the current match row's translation,
    /// then advances to the next match. Only touches TranslatedText — the original stays intact.</summary>
    [RelayCommand]
    private void Replace()
    {
        var term = SearchText.Trim();
        if (term.Length == 0 || _searchMatchIndices.Count == 0 || _currentSearchMatchPos < 0) return;
        if (IsRegexSearch && _compiledSearchRegex is null) return;

        var rowIndex = _searchMatchIndices[_currentSearchMatchPos];
        var row = Rows[rowIndex];
        if (Contains(row.TranslatedText, term))
            row.TranslatedText = ReplaceMatches(row.TranslatedText, term);

        RecomputeSearchMatches(keepPosition: true);
    }

    /// <summary>Replaces every occurrence of SearchText across all rows' translations in one go.</summary>
    [RelayCommand]
    private void ReplaceAll()
    {
        var term = SearchText.Trim();
        if (term.Length == 0) return;
        if (IsRegexSearch && _compiledSearchRegex is null)
        {
            StatusText = "Invalid regex";
            return;
        }

        var rowsChanged = 0;
        var occurrences = 0;
        foreach (var row in Rows)
        {
            var hits = CountOccurrences(row.TranslatedText, term);
            if (hits == 0) continue;
            row.TranslatedText = ReplaceMatches(row.TranslatedText, term);
            rowsChanged++;
            occurrences += hits;
        }

        RecomputeSearchMatches(keepPosition: false);
        StatusText = occurrences > 0
            ? $"Replaced {occurrences} occurrence(s) in {rowsChanged} row(s)."
            : "No matches in translation.";
    }
}
