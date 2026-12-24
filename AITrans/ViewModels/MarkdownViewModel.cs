using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AITrans.Models;
using AITrans.Services;

namespace AITrans.ViewModels;

public partial class MarkdownViewModel : ViewModelBase
{
    private readonly TranslationService _translationService;
    private readonly SettingsService _settingsService;
    private readonly SpeechService _speechService;
    private readonly CacheService _cacheService;
    private readonly EbookImportService _ebookImportService;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _speechCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string _inputText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private ObservableCollection<MarkdownEntry> _paragraphs = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private bool _isTranslating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPauseSpeech))]
    private bool _isSpeaking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPauseSpeech))]
    private bool _isSpeechPaused;

    [ObservableProperty]
    private int _progress;

    [ObservableProperty]
    private string _selectedLanguage = "Bulgarian";

    [ObservableProperty]
    private string _translationProviderMode = "С ИИ";

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string? _loadedFilePath;

    /// <summary>Raw YAML front matter block (including the --- delimiters), or null if the file has none.
    /// Kept separate from InputText so it doesn't end up parsed as a translatable paragraph.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string? _yamlFrontMatter;

    [ObservableProperty]
    private string _cacheInfo = "";

    [ObservableProperty]
    private bool _hasCache;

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

    /// <summary>Shows the input box. Hidden once its text is parsed (the grid shows the same text
    /// in the Original column) and shown again when the file is closed.</summary>
    [ObservableProperty]
    private bool _isInputVisible = true;

    private List<int> _searchMatchIndices = [];
    private int _currentSearchMatchPos = -1;
    private Regex? _compiledSearchRegex;

    private List<int> _selectedIndices = [];
    private int _lastTranslatedIndex = -1;
    private int _lastSelectedIndex = -1;

    public string[] AvailableLanguages { get; } = ["Bulgarian", "Russian", "English"];

    public string[] AvailableTranslationProviders { get; } = ["С ИИ", "DeepL", "DeepLX", "Azure", "Google"];

    public bool CanPauseSpeech => IsSpeaking && !IsSpeechPaused;

    /// <summary>Parsing again would throw these translations away.</summary>
    public bool HasTranslations => Paragraphs.Any(p => !string.IsNullOrEmpty(p.TranslatedText));

    public bool HasParagraphs => Paragraphs.Count > 0;

    /// <summary>There is something to close, and no translation is writing into it.</summary>
    public bool CanCloseFile => !IsTranslating
        && (Paragraphs.Count > 0 || InputText.Length > 0 || LoadedFilePath != null || YamlFrontMatter != null);

    internal CacheService CacheService => _cacheService;

    public MarkdownViewModel(TranslationService translationService, SettingsService settingsService, SpeechService speechService, CacheService cacheService, EbookImportService ebookImportService)
    {
        _translationService = translationService;
        _settingsService = settingsService;
        _speechService = speechService;
        _cacheService = cacheService;
        _ebookImportService = ebookImportService;
        SelectedLanguage = settingsService.Settings.DefaultLanguage;
        TranslationProviderMode = ResolveTranslationProviderMode(settingsService.Settings);
        UpdateCacheInfo();
    }

    private static string ResolveTranslationProviderMode(AppSettings s) => s switch
    {
        { UseAzureTranslatorForMarkdown: true } => "Azure",
        { UseDeepLForMarkdown: true } => "DeepL",
        { UseDeepLXForMarkdown: true } => "DeepLX",
        { UseGoogleTranslateForMarkdown: true } => "Google",
        _ => "С ИИ"
    };

    partial void OnTranslationProviderModeChanged(string value)
    {
        var s = _settingsService.Settings;
        s.UseAzureTranslatorForMarkdown = value == "Azure";
        s.UseDeepLForMarkdown = value == "DeepL";
        s.UseDeepLXForMarkdown = value == "DeepLX";
        s.UseGoogleTranslateForMarkdown = value == "Google";
        _settingsService.Save();
    }

    public string EbookWorkingFolder => _settingsService.Settings.EbookWorkingFolder;

    public void UpdateEbookWorkingFolder(string folderPath)
    {
        _settingsService.Settings.EbookWorkingFolder = folderPath ?? "";
        _settingsService.Save();
    }

    public void SetSelectedIndices(List<int> indices)
    {
        _selectedIndices = indices;
        if (_selectedIndices.Count > 0)
            UpdateLastSelectedIndex(_selectedIndices.Min());
    }

    /// <summary>Called by the view whenever the topmost visible row changes due to scrolling
    /// (mouse wheel, scrollbar drag, keyboard) so the "active row" is tracked even without a click.</summary>
    public void NotifyActiveRow(int idx) => UpdateLastSelectedIndex(idx);

    /// <summary>Text to copy for the Original column from the currently selected rows —
    /// a single selected row copies just that cell; multiple rows are joined as separate
    /// paragraphs (blank-line separated), same convention as GetCombinedTranslation.</summary>
    public string GetSelectedOriginalText() => GetSelectedColumnText(p => p.OriginalText);

    /// <summary>Same as <see cref="GetSelectedOriginalText"/> but for the Translation column.</summary>
    public string GetSelectedTranslatedText() => GetSelectedColumnText(p => p.TranslatedText);

    private string GetSelectedColumnText(Func<MarkdownEntry, string> selector)
    {
        var indices = _selectedIndices
            .Distinct()
            .Where(i => i >= 0 && i < Paragraphs.Count)
            .OrderBy(i => i)
            .ToList();

        return string.Join("\n\n", indices.Select(i => selector(Paragraphs[i])));
    }

    [RelayCommand]
    private void GoToRow()
    {
        if (Paragraphs.Count == 0) return;
        var idx = Math.Clamp(GoToRowNumber - 1, 0, Paragraphs.Count - 1);
        UpdateLastSelectedIndex(idx);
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

    private void PerformSearch() => RecomputeSearchMatches(keepPosition: false);

    /// <summary>Re-scans Paragraphs for SearchText and refreshes highlight state.
    /// When <paramref name="keepPosition"/> is true (used after a Replace), the current
    /// position in the match list is preserved/clamped instead of jumping back to the first
    /// match — since a replaced row typically drops out of the list, this naturally lands on
    /// what was the next match.</summary>
    private void RecomputeSearchMatches(bool keepPosition)
    {
        foreach (var p in Paragraphs)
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

        _searchMatchIndices = Paragraphs
            .Select((p, i) => (p, i))
            .Where(t => Contains(t.p.OriginalText, term) || Contains(t.p.TranslatedText, term))
            .Select(t => t.i)
            .ToList();

        foreach (var idx in _searchMatchIndices)
            Paragraphs[idx].IsSearchMatch = true;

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
            Paragraphs[idx].IsCurrentSearchMatch = false;

        var rowIndex = _searchMatchIndices[_currentSearchMatchPos];
        Paragraphs[rowIndex].IsCurrentSearchMatch = true;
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
        var row = Paragraphs[rowIndex];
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
        foreach (var row in Paragraphs)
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

    [RelayCommand]
    private void DeleteSelected()
    {
        if (Paragraphs.Count == 0 || _selectedIndices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }

        var indices = _selectedIndices
            .Distinct()
            .Where(i => i >= 0 && i < Paragraphs.Count)
            .OrderByDescending(i => i)
            .ToList();

        if (indices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }

        var firstRemoved = indices.Min();
        foreach (var idx in indices)
            Paragraphs.RemoveAt(idx);

        _selectedIndices.Clear();
        _lastSelectedIndex = -1;

        ReindexParagraphs();
        SyncInputTextFromParagraphs();
        OnPropertyChanged(nameof(HasParagraphs));
        PerformSearch();

        StatusText = $"Deleted {indices.Count} paragraph(s).";
        if (Paragraphs.Count > 0)
            ScrollToRow = Math.Min(firstRemoved, Paragraphs.Count - 1);
    }

    /// <summary>Overwrites the translation of every selected row with its original text — for
    /// paragraphs that must carry over to the translation unchanged.</summary>
    [RelayCommand]
    private void CopyOriginalToTranslation()
    {
        var indices = _selectedIndices
            .Distinct()
            .Where(i => i >= 0 && i < Paragraphs.Count)
            .ToList();

        if (indices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }

        foreach (var idx in indices)
            Paragraphs[idx].TranslatedText = Paragraphs[idx].OriginalText;

        RecomputeSearchMatches(keepPosition: true);
        StatusText = $"Copied original to translation in {indices.Count} row(s).";
    }

    /// <summary>Inserts a new empty row right below the last selected row (or at the end,
    /// if nothing is selected/there are no rows yet).</summary>
    [RelayCommand]
    private void InsertRowBelow()
    {
        var insertAfter = _selectedIndices.Count > 0
            ? Math.Clamp(_selectedIndices.Max(), -1, Paragraphs.Count - 1)
            : Paragraphs.Count - 1;

        var insertAt = insertAfter + 1;
        Paragraphs.Insert(insertAt, new MarkdownEntry());

        ReindexParagraphs();
        SyncInputTextFromParagraphs();
        OnPropertyChanged(nameof(HasParagraphs));
        OnPropertyChanged(nameof(CanCloseFile));
        PerformSearch();

        StatusText = "Inserted new row.";
        ScrollToRow = insertAt;
    }

    public void LoadFile(string path)
    {
        var content = File.ReadAllText(path);
        LoadFileCore(content, path, Path.GetFileName(path));
    }

    /// <summary>
    /// Loads from a picked <see cref="IStorageFile"/> via its stream, rather than a raw OS path.
    /// Works on Browser/Android, where the picked file may have no real local path.
    /// </summary>
    public async Task LoadFileAsync(IStorageFile file)
    {
        var content = await file.ReadAllTextAsync();
        LoadFileCore(content, file.GetDisplayPath(), file.Name);
    }

    private void LoadFileCore(string content, string displayPath, string fileName)
    {
        var (frontMatter, body) = ExtractFrontMatter(content);
        YamlFrontMatter = frontMatter;
        InputText = body;
        LoadedFilePath = displayPath;
        ParseParagraphs();
        RequestRestoreScroll();
        StatusText = $"Loaded {Paragraphs.Count} paragraphs from {fileName}";
    }

    /// <summary>Closes the original and its translation and empties the tab. Files on disk and
    /// cached sessions are not touched.</summary>
    public void CloseFile()
    {
        if (!CanCloseFile) return;
        if (IsSpeaking) StopSpeech();
        PersistSessionState(); // the last row is remembered for the next time the file is opened

        Paragraphs = [];
        InputText = "";
        IsInputVisible = true;
        YamlFrontMatter = null;
        LoadedFilePath = null;
        _selectedIndices = [];
        _lastSelectedIndex = -1;
        _lastTranslatedIndex = -1;
        CurrentRowNumber = 1;
        GoToRowNumber = 1;
        Progress = 0;
        PerformSearch();
        OnPropertyChanged(nameof(HasParagraphs));
        UpdateCacheInfo();
        StatusText = "Файлът е затворен.";
    }

    /// <summary>Loads a previously saved translation into the Translation column, next to the
    /// original that is already loaded. The original, its path and YAML front matter stay as they are.</summary>
    public async Task LoadTranslationAsync(IStorageFile file)
    {
        try
        {
            LoadTranslationCore(await file.ReadAllTextAsync(), file.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    /// <summary>False (with an explanation in the status bar) when a translation can't be loaded right now.</summary>
    public bool CanLoadTranslation()
    {
        if (IsTranslating)
        {
            StatusText = "Изчакайте или прекратете текущия превод, преди да заредите друг.";
            return false;
        }
        if (Paragraphs.Count == 0) ParseParagraphs(); // pasted text that hasn't been parsed yet
        if (Paragraphs.Count > 0) return true;
        StatusText = "Първо заредете оригинала от меню Файл, после превода към него.";
        return false;
    }

    private void LoadTranslationCore(string content, string fileName)
    {
        if (!CanLoadTranslation()) return;

        // As saved first: the clean-up for originals would drop very short translations ("Да") and
        // shift every row after them. Files that were not saved from here may still have the rulers and
        // page numbers the original has lost, so the second candidate drops those, but never a word.
        var (_, body) = ExtractFrontMatter(content.TrimStart('\uFEFF'));
        var allParts = SplitParagraphs(body, clean: false);
        var wordParts = allParts
            .Where(p => p.Any(char.IsLetter) || (p.Length >= 3 && !Regex.IsMatch(p, @"^[-*_|=\s]+$")))
            .ToList();
        var (rows, parts) = TranslationMatcher.MatchParagraphs(
            [.. Paragraphs.Select(p => p.OriginalText)],
            [allParts, wordParts]);
        if (parts.Count == 0)
        {
            StatusText = $"В {fileName} няма текст.";
            return;
        }

        var originalCount = Paragraphs.Count;
        foreach (var p in Paragraphs)
            p.TranslatedText = "";

        var untranslated = 0;
        var matched = Math.Min(rows.Count, parts.Count);
        for (int i = 0; i < matched; i++)
        {
            var row = Paragraphs[rows[i]];
            // Code blocks and bare links are the same in both languages, so they are not "untranslated".
            if (TranslationMatcher.SameText(parts[i], row.OriginalText)
                && !IsFencedCodeBlock(row.OriginalText) && !MarkdownLinkProtector.IsLinkOnly(row.OriginalText))
                untranslated++;
            else
                row.TranslatedText = parts[i];
        }

        // Keep surplus paragraphs visible in rows of their own, so saving again doesn't lose them.
        for (int i = matched; i < parts.Count; i++)
            Paragraphs.Add(new MarkdownEntry { Index = Paragraphs.Count + 1, TranslatedText = parts[i] });

        RecomputeSearchMatches(keepPosition: true);

        var status = $"Зареден превод от {fileName}: {matched} параграфа.";
        if (untranslated > 0) status += $" {untranslated} съвпадат с оригинала и са оставени празни.";
        if (rows.Count != parts.Count)
            status += $" ⚠ Броят се различава (оригинал: {originalCount}, превод: {parts.Count}), редовете може да са разместени.";
        StatusText = status;
    }

    public void SaveTranslation(string path)
    {
        File.WriteAllText(path, WithFrontMatter(GetCombinedTranslation()));
        StatusText = $"Saved to {Path.GetFileName(path)}";
        // Cache is preserved so translation progress isn't lost
        UpdateCacheInfo();
    }

    public async Task SaveTranslationAsync(IStorageFile file)
    {
        await file.WriteAllTextAsync(WithFrontMatter(GetCombinedTranslation()));
        StatusText = $"Saved to {file.Name}";
        UpdateCacheInfo();
    }

    public void SaveOriginal(string path)
    {
        var warning = ApplyOriginalEdits();
        File.WriteAllText(path, WithFrontMatter(GetOriginalText()), System.Text.Encoding.UTF8);
        LoadedFilePath = path;
        StatusText = $"Original saved to {Path.GetFileName(path)}.{warning}";
    }

    public async Task SaveOriginalAsync(IStorageFile file)
    {
        var warning = ApplyOriginalEdits();
        await file.WriteAllTextAsync(WithFrontMatter(GetOriginalText()));
        LoadedFilePath = file.GetDisplayPath();
        StatusText = $"Original saved to {file.Name}.{warning}";
    }

    /// <summary>Carries edits made in the Original column over to InputText, which is what gets saved,
    /// cached and parsed. Returns a warning when an edit could not be placed, "" otherwise.</summary>
    private string ApplyOriginalEdits()
    {
        static string Lf(string s) => s.Replace("\r\n", "\n");

        if (string.IsNullOrWhiteSpace(InputText)
            || Paragraphs.All(p => Lf(p.OriginalText) == p.OriginalInInput)) return "";

        var input = Lf(InputText);
        var merged = ParagraphEditMerger.Merge(input, SplitChunks(input),
            [.. Paragraphs.Select(p => (p.OriginalInInput, Lf(p.OriginalText)))], out var missed);
        InputText = InputText.Contains("\r\n") ? merged.Replace("\n", "\r\n") : merged;
        foreach (var p in Paragraphs)
            p.OriginalInInput = Lf(p.OriginalText);

        return missed == 0 ? "" :
            $" ⚠ {missed} поправки в колоната Original не са пренесени, защото същият текст е променен и в полето за въвеждане.";
    }

    // The input box may be out of date with the grid while it is hidden.
    partial void OnIsInputVisibleChanged(bool value)
    {
        if (value) ApplyOriginalEdits();
    }

    private string GetOriginalText()
    {
        var text = InputText;
        if (string.IsNullOrWhiteSpace(text) && Paragraphs.Count > 0)
            text = string.Join("\n\n", Paragraphs.Select(p => p.OriginalText));
        return text;
    }

    private string WithFrontMatter(string body)
        => string.IsNullOrWhiteSpace(YamlFrontMatter) ? body : YamlFrontMatter.TrimEnd() + "\n\n" + body;

    private static readonly Regex FrontMatterRegex = new(@"\A---\s*\r?\n.*?\r?\n---[ \t]*\r?\n?", RegexOptions.Singleline);

    private static (string? FrontMatter, string Body) ExtractFrontMatter(string content)
    {
        var match = FrontMatterRegex.Match(content);
        if (!match.Success) return (null, content);
        return (match.Value.Trim(), content[match.Length..].TrimStart('\n', '\r'));
    }

    /// <summary>Reads Title/Author/Topic/Date/TOC out of the current YAML front matter, for pre-filling the editor dialog.</summary>
    public (string Title, string Author, string Topic, string Date, bool Toc) GetFrontMatterFields()
    {
        string title = "", author = "", topic = "", date = "";
        bool toc = false;
        if (!string.IsNullOrWhiteSpace(YamlFrontMatter))
        {
            foreach (var line in YamlFrontMatter.Split('\n'))
            {
                var trimmed = line.Trim();
                var idx = trimmed.IndexOf(':');
                if (idx <= 0) continue;

                var key = trimmed[..idx].Trim().ToLowerInvariant();
                var value = trimmed[(idx + 1)..].Trim().Trim('"');
                switch (key)
                {
                    case "title": title = value; break;
                    case "author": author = value; break;
                    case "topic": case "subject": topic = value; break;
                    case "date": date = value; break;
                    case "toc": toc = value.ToLowerInvariant() is "true" or "1" or "yes"; break;
                }
            }
        }
        return (title, author, topic, date, toc);
    }

    /// <summary>Builds/replaces the YAML front matter block from the editor dialog's fields.
    /// Clears it entirely when every field is left blank and TOC is off.</summary>
    public void SetFrontMatterFields(string title, string author, string topic, string date, bool toc)
    {
        title = title.Trim();
        author = author.Trim();
        topic = topic.Trim();
        date = date.Trim();

        if (title.Length == 0 && author.Length == 0 && topic.Length == 0 && date.Length == 0 && !toc)
        {
            YamlFrontMatter = null;
            StatusText = "YAML front matter removed.";
            return;
        }

        var sb = new StringBuilder();
        sb.Append("---\n");
        if (title.Length > 0) sb.Append($"title: \"{EscapeYamlValue(title)}\"\n");
        if (author.Length > 0) sb.Append($"author: \"{EscapeYamlValue(author)}\"\n");
        if (topic.Length > 0) sb.Append($"topic: \"{EscapeYamlValue(topic)}\"\n");
        if (date.Length > 0) sb.Append($"date: {date}\n");
        sb.Append($"toc: {(toc ? "true" : "false")}\n");
        sb.Append("---");

        YamlFrontMatter = sb.ToString();
        StatusText = "YAML front matter updated.";
    }

    private static string EscapeYamlValue(string value) => value.Replace("\"", "\\\"");

    public async Task ImportEbookAsync(string sourcePath, string outputRoot)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            StatusText = "Import canceled.";
            return;
        }

        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            StatusText = "Working folder not set.";
            return;
        }

        try
        {
            StatusText = "Importing ebook...";
            var result = await _ebookImportService.ImportAsync(sourcePath, outputRoot, CancellationToken.None);
            InputText = result.Markdown;
            LoadedFilePath = result.MarkdownPath;
            ParseParagraphs();
            StatusText = $"Imported {Paragraphs.Count} paragraphs, {result.ImageCount} images.";
        }
        catch (Exception ex)
        {
            StatusText = $"Import failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SaveCache()
    {
        if (Paragraphs.Count == 0) { StatusText = "Nothing to cache."; return; }
        ApplyOriginalEdits();
        var sessionKey = LoadedFilePath ?? "unsaved";
        _cacheService.SaveMarkdownSession(sessionKey, InputText, SelectedLanguage, Paragraphs);
        PersistSessionState();
        UpdateCacheInfo();
        StatusText = $"Session cached ({Paragraphs.Count} paragraphs).";
    }

    [RelayCommand]
    private void LoadCache()
    {
        var key = LoadedFilePath ?? "unsaved";
        if (_cacheService.GetMarkdownCacheInfo(key) == null)
            key = _cacheService.GetLatestMarkdownSession()?.SessionKey ?? "";
        if (string.IsNullOrEmpty(key)) { StatusText = "No cached session found."; return; }
        LoadCacheFromKey(key);
    }

    public void LoadCacheFromKey(string key)
    {
        var result = _cacheService.LoadMarkdownSession(key);
        if (result == null) { StatusText = "Cached session not found."; return; }

        var (inputText, paragraphs) = result.Value;
        InputText = inputText;
        // Older sessions may hold grid edits that never reached the input text; compare with what it has.
        var inInput = SplitParagraphs(inputText, clean: true);
        for (int i = 0; i < paragraphs.Count; i++)
            paragraphs[i].OriginalInInput = inInput.Count == paragraphs.Count ? inInput[i] : paragraphs[i].OriginalText;
        if (key != "unsaved" && key != "current" && File.Exists(key))
            LoadedFilePath = key;
        Paragraphs = new ObservableCollection<MarkdownEntry>(paragraphs);
        IsInputVisible = Paragraphs.Count == 0;
        OnPropertyChanged(nameof(HasParagraphs));
        var info = _cacheService.GetMarkdownCacheInfo(key);
        StatusText = $"Restored {paragraphs.Count} paragraphs from cache ({info?.TranslatedParagraphs}/{info?.TotalParagraphs} translated).";
        UpdateCacheInfo();
        RequestRestoreScroll();
        PerformSearch();
    }

    public void RefreshCacheInfo() => UpdateCacheInfo();

    /// <summary>
    /// Restores the last active row for this session: syncs the "go to row" navigator and signals
    /// the view to scroll to it. Used when a cached session loads and when the tab regains visibility.
    /// </summary>
    public void RequestRestoreScroll()
    {
        if (Paragraphs.Count == 0) return;
        var idx = GetRestoreRowIndex();
        GoToRowNumber = idx + 1;
        ScrollToRow = idx;
    }

    private void UpdateCacheInfo()
    {
        var all = _cacheService.GetAllMarkdownSessions();
        if (all.Count == 0)
        {
            HasCache = false;
            CacheInfo = "";
            return;
        }
        HasCache = true;
        var key = LoadedFilePath ?? "unsaved";
        var info = all.Find(s => s.SessionKey == key) ?? all[0];
        CacheInfo = all.Count == 1
            ? $"Cached: {info.FileName} — {info.TranslatedParagraphs}/{info.TotalParagraphs} paragraphs — {info.SavedAt.ToLocalTime():HH:mm}"
            : $"Cached: {all.Count} sessions (latest: {info.FileName} — {info.SavedAt.ToLocalTime():HH:mm})";
    }

    private void ReindexParagraphs()
    {
        for (int i = 0; i < Paragraphs.Count; i++)
            Paragraphs[i].Index = i + 1;
    }

    private void SyncInputTextFromParagraphs()
    {
        InputText = Paragraphs.Count == 0
            ? ""
            : string.Join("\n\n", Paragraphs.Select(p => p.OriginalText));
        foreach (var p in Paragraphs)
            p.OriginalInInput = p.OriginalText.Replace("\r\n", "\n");
    }

    /// <summary>Splits the input text again, keeping edits made in the Original column.</summary>
    [RelayCommand]
    private void ParseInput()
    {
        var warning = ApplyOriginalEdits();
        ParseParagraphs();
        StatusText += warning;
    }

    private void ParseParagraphs()
    {
        if (string.IsNullOrWhiteSpace(InputText)) return;

        var parts = SplitParagraphs(InputText, clean: true);

        var entries = new ObservableCollection<MarkdownEntry>();
        for (int i = 0; i < parts.Count; i++)
        {
            entries.Add(new MarkdownEntry { Index = i + 1, OriginalText = parts[i], OriginalInInput = parts[i] });
        }

        Paragraphs = entries;
        IsInputVisible = entries.Count == 0;
        RequestRestoreScroll();
        PerformSearch();
        StatusText = $"Parsed {parts.Count} paragraphs.";
        OnPropertyChanged(nameof(HasParagraphs));
    }

    /// <summary>Splits markdown into paragraphs. With <paramref name="clean"/>, very short and
    /// decoration-only lines and paragraphs are dropped; without it only empty paragraphs are.</summary>
    private static List<string> SplitParagraphs(string text, bool clean) =>
        SplitChunks(text).Select(c => clean ? c.Clean : c.Raw).Where(p => p.Length > 0).ToList();

    /// <summary>All non-empty pieces of the text in order: the exact source of each and the paragraph
    /// made of it, or "" when it is dropped.</summary>
    private static List<(string Raw, string Clean)> SplitChunks(string text)
    {
        // Split on double newlines (blank lines) to get paragraphs.
        // Also filter short/decoration lines *within* each paragraph to avoid Avalonia
        // TextWrapping crash: "Cannot split: requested length N consumes entire run"
        static string CleanParagraph(string para)
        {
            var lines = para.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length >= 3)
                .Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, @"^[-*_|=\\s]+$"))
                .ToList();
            var result = string.Join("\n", lines).Trim();
            return result.Length >= 3 && !Regex.IsMatch(result, @"^[-*_|=\\s]+$") ? result : "";
        }

        // Fenced code blocks (```...```) are kept verbatim as a single paragraph — blank lines,
        // indentation and short lines like "}" inside them are part of the code.
        var chunks = new List<(string, string)>();
        foreach (var (segment, isCode) in SplitFencedCodeBlocks(text.Replace("\r\n", "\n")))
        {
            if (isCode)
            {
                chunks.Add((segment, segment));
                continue;
            }

            chunks.AddRange(segment
                .Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .Select(p => (p, CleanParagraph(p))));
        }
        return chunks;
    }

    /// <summary>Splits text into alternating prose and fenced code block segments. A code block
    /// starts with a line beginning with ``` and runs through the next line that is just ```
    /// (or to the end of the text if it is never closed).</summary>
    private static List<(string Text, bool IsCode)> SplitFencedCodeBlocks(string text)
    {
        var segments = new List<(string, bool)>();
        var prose = new List<string>();
        var lines = text.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("```"))
            {
                prose.Add(lines[i]);
                continue;
            }

            var end = i + 1;
            while (end < lines.Length && lines[end].Trim() != "```")
                end++;
            end = Math.Min(end, lines.Length - 1);

            if (prose.Count > 0)
            {
                segments.Add((string.Join("\n", prose), false));
                prose.Clear();
            }
            segments.Add((string.Join("\n", lines[i..(end + 1)]).TrimEnd(), true));
            i = end;
        }

        if (prose.Count > 0)
            segments.Add((string.Join("\n", prose), false));
        return segments;
    }

    /// <summary>True when the paragraph is a fenced code block (starts and ends with ```).</summary>
    private static bool IsFencedCodeBlock(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length >= 6 && trimmed.StartsWith("```") && trimmed.EndsWith("```");
    }

    [RelayCommand]
    private async Task TranslateAsync()
    {
        if (Paragraphs.Count == 0)
        {
            ParseParagraphs();
            if (Paragraphs.Count == 0) return;
        }
        await TranslateRangeAsync(0, Paragraphs.Count - 1);
    }

    [RelayCommand]
    private async Task TranslateSelectedAsync()
    {
        if (_selectedIndices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }
        await TranslateIndicesAsync(_selectedIndices);
    }

    [RelayCommand]
    private async Task TranslateFromSelectedAsync()
    {
        if (_selectedIndices.Count == 0)
        {
            StatusText = "No row selected.";
            return;
        }
        var fromIndex = _selectedIndices.Min();
        await TranslateRangeAsync(fromIndex, Paragraphs.Count - 1);
    }

    [RelayCommand]
    private void CancelTranslation()
    {
        _cts?.Cancel();
    }

    [RelayCommand]
    private async Task ReadOriginalAsync()
    {
        var settings = _settingsService.Settings;
        if (SpeechService.GetConfigurationError(settings) is { } speechError)
        {
            StatusText = speechError;
            return;
        }
        if (Paragraphs.Count == 0) return;

        var fromIndex = _selectedIndices.Count > 0 ? _selectedIndices.Min() : 0;
        var texts = Paragraphs.Skip(fromIndex).Select(p => p.OriginalText).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (texts.Count == 0) return;

        IsSpeaking = true;
        IsSpeechPaused = false;
        _speechCts = new CancellationTokenSource();
        StatusText = fromIndex > 0 ? $"Reading original from paragraph {fromIndex + 1}..." : "Reading original...";

        try
        {
            await _speechService.SpeakParagraphsAsync(
                texts, settings.SpeechSourceLanguage,
                settings, _speechCts.Token);
            StatusText = "Done reading.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Reading stopped.";
        }
        catch (Exception ex)
        {
            StatusText = $"Speech error: {ex.Message}";
        }
        finally
        {
            IsSpeaking = false;
            IsSpeechPaused = false;
            _speechCts?.Dispose();
            _speechCts = null;
        }
    }

    [RelayCommand]
    private async Task ReadTranslationAsync()
    {
        var settings = _settingsService.Settings;
        if (SpeechService.GetConfigurationError(settings) is { } speechError)
        {
            StatusText = speechError;
            return;
        }
        if (Paragraphs.Count == 0) return;

        var fromIndex = _selectedIndices.Count > 0 ? _selectedIndices.Min() : 0;
        var texts = Paragraphs.Skip(fromIndex)
            .Select(p => !string.IsNullOrEmpty(p.TranslatedText) ? p.TranslatedText : p.OriginalText)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        if (texts.Count == 0) return;

        IsSpeaking = true;
        IsSpeechPaused = false;
        _speechCts = new CancellationTokenSource();
        StatusText = fromIndex > 0 ? $"Reading translation from paragraph {fromIndex + 1}..." : "Reading translation...";

        try
        {
            await _speechService.SpeakParagraphsAsync(
                texts, SelectedLanguage,
                settings, _speechCts.Token);
            StatusText = "Done reading.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Reading stopped.";
        }
        catch (Exception ex)
        {
            StatusText = $"Speech error: {ex.Message}";
        }
        finally
        {
            IsSpeaking = false;
            IsSpeechPaused = false;
            _speechCts?.Dispose();
            _speechCts = null;
        }
    }

    [RelayCommand]
    private async Task PauseSpeechAsync()
    {
        if (!IsSpeaking || IsSpeechPaused) return;
        await _speechService.PauseAsync();
        IsSpeechPaused = true;
        StatusText = "Reading paused.";
    }

    [RelayCommand]
    private async Task ResumeSpeechAsync()
    {
        if (!IsSpeaking || !IsSpeechPaused) return;
        await _speechService.ResumeAsync();
        IsSpeechPaused = false;
        StatusText = "Reading resumed.";
    }

    [RelayCommand]
    private void StopSpeech()
    {
        _speechCts?.Cancel();
        _speechService.Stop();
        IsSpeechPaused = false;
    }

    /// <summary>
    /// Combines all translations back into one text block.
    /// </summary>
    public string GetCombinedTranslation()
    {
        return string.Join("\n\n", Paragraphs
            .Select(p => !string.IsNullOrEmpty(p.TranslatedText) ? p.TranslatedText : p.OriginalText));
    }

    private async Task TranslateRangeAsync(int from, int to)
    {
        var indices = Enumerable.Range(from, to - from + 1).ToList();
        await TranslateIndicesAsync(indices);
    }

    private async Task TranslateIndicesAsync(List<int> indices)
    {
        if (Paragraphs.Count == 0 || indices.Count == 0) return;

        var settings = _settingsService.Settings;

        IsTranslating = true;
        Progress = 0;
        _cts = new CancellationTokenSource();

        int translated = 0;
        var total = indices.Count;
        StatusText = $"Translating {total} paragraphs...";

        try
        {
            var indexMap = indices.Where(i => i >= 0 && i < Paragraphs.Count).ToList();

            // Paragraphs that are nothing but a link/image (e.g. a standalone ![](images/x.jpg))
            // have no translatable content — copy them through untouched instead of risking a
            // provider mangling the URL or a placeholder round-trip. Fenced code blocks (```...```)
            // are copied through the same way — code must not be translated.
            var linkOnly = indexMap.Where(i => MarkdownLinkProtector.IsLinkOnly(Paragraphs[i].OriginalText)
                                            || IsFencedCodeBlock(Paragraphs[i].OriginalText)).ToList();
            foreach (var i in linkOnly)
            {
                Paragraphs[i].TranslatedText = Paragraphs[i].OriginalText;
                SetLastTranslatedIndex(i);
                translated++;
                StatusText = $"Translated {translated}/{total}...";
            }
            indexMap = indexMap.Except(linkOnly).ToList();

            if (indexMap.Count == 0)
            {
                StatusText = $"Done. {translated} of {total} paragraphs translated.";
                return;
            }

            // Shield markdown link/image URLs (e.g. ../images/00001.jpeg) from translation —
            // otherwise providers translate path segments along with the prose and break the link.
            var linkMaps = new List<string>[indexMap.Count];
            var texts = indexMap.Select((i, batchIdx) =>
            {
                var (protectedText, urls) = MarkdownLinkProtector.Protect(Paragraphs[i].OriginalText);
                linkMaps[batchIdx] = urls;
                return protectedText;
            }).ToList();

            var progressReporter = new Progress<int>(p => Progress = p);

            void OnEntryTranslated(int batchIdx, string text)
            {
                if (batchIdx >= 0 && batchIdx < indexMap.Count)
                {
                    var realIdx = indexMap[batchIdx];
                    Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(text, linkMaps[batchIdx]);
                    SetLastTranslatedIndex(realIdx);
                    translated++;
                    StatusText = $"Translated {translated}/{total}...";
                }
            }

            if (settings.UseAzureTranslatorForMarkdown)
            {
                if (string.IsNullOrWhiteSpace(settings.AzureTranslatorApiKey))
                {
                    StatusText = "Error: Azure Translator API key not set. Go to Settings tab.";
                    return;
                }

                var translations = await _translationService.TranslateAzureTranslatorBatchAsync(
                    texts, SelectedLanguage,
                    settings.AzureTranslatorApiKey, settings.AzureTranslatorEndpoint, settings.AzureTranslatorRegion,
                    progressReporter, OnEntryTranslated, _cts.Token, settings.DelayBetweenRequestsMs);

                for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
                {
                    var realIdx = indexMap[i];
                    if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Paragraphs[realIdx].TranslatedText))
                        Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(translations[i], linkMaps[i]);
                }
            }
            else if (settings.UseDeepLForMarkdown)
            {
                if (string.IsNullOrWhiteSpace(settings.DeepLApiKey))
                {
                    StatusText = "Error: DeepL API key not set. Go to Settings tab.";
                    return;
                }

                var translations = await _translationService.TranslateDeepLBatchAsync(
                    texts, SelectedLanguage, settings.DeepLApiKey, settings.DeepLFreeApi,
                    progressReporter, OnEntryTranslated, _cts.Token, settings.DelayBetweenRequestsMs);

                for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
                {
                    var realIdx = indexMap[i];
                    if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Paragraphs[realIdx].TranslatedText))
                        Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(translations[i], linkMaps[i]);
                }
            }
            else if (settings.UseDeepLXForMarkdown)
            {
                var translations = await _translationService.TranslateDeepLXBatchAsync(
                    texts, SelectedLanguage, settings.DeepLXEndpoint, settings.DeepLXToken,
                    progressReporter, OnEntryTranslated, _cts.Token, settings.DelayBetweenRequestsMs);

                for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
                {
                    var realIdx = indexMap[i];
                    if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Paragraphs[realIdx].TranslatedText))
                        Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(translations[i], linkMaps[i]);
                }
            }
            else if (settings.UseGoogleTranslateForMarkdown)
            {
                var translations = await _translationService.TranslateGoogleFreeBatchAsync(
                    texts, SelectedLanguage,
                    progressReporter, OnEntryTranslated, _cts.Token, settings.DelayBetweenRequestsMs);

                for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
                {
                    var realIdx = indexMap[i];
                    if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Paragraphs[realIdx].TranslatedText))
                        Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(translations[i], linkMaps[i]);
                }
            }
            else
            {
                var apiKey = settings.ActiveApiKey;
                if (string.IsNullOrWhiteSpace(apiKey) && settings.ActiveProviderRequiresApiKey)
                {
                    StatusText = "Error: API key not set. Go to Settings tab.";
                    return;
                }

                // Use the dedicated markdown batch size setting
                var batchSize = settings.MarkdownBatchSize > 0 ? settings.MarkdownBatchSize : 10;

                var translations = await _translationService.TranslateSubtitleBatchAsync(
                    texts, SelectedLanguage, apiKey, settings.ActiveModel, settings.ActiveEndpoint,
                    batchSize, settings.DelayBetweenRequestsMs,
                    progressReporter, OnEntryTranslated, settings, _cts.Token);

                for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
                {
                    var realIdx = indexMap[i];
                    if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Paragraphs[realIdx].TranslatedText))
                        Paragraphs[realIdx].TranslatedText = MarkdownLinkProtector.Restore(translations[i], linkMaps[i]);
                }
            }

            StatusText = $"Done. {translated} of {total} paragraphs translated.";
        }
        catch (OperationCanceledException)
        {
            StatusText = $"Cancelled. {translated} of {total} paragraphs translated.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error after {translated}/{total}: {ex.Message}";
        }
        finally
        {
            IsTranslating = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void PersistSessionState()
    {
        if (Paragraphs.Count == 0) return;
        var key = GetSessionKey();
        var lastIdx = GetLastTranslatedIndexFromParagraphs();
        if (!string.IsNullOrWhiteSpace(key) && lastIdx >= 0)
            _settingsService.Settings.MarkdownLastTranslatedIndexByFile[key] = lastIdx;
        if (!string.IsNullOrWhiteSpace(key) && _lastSelectedIndex >= 0)
            _settingsService.Settings.MarkdownLastSelectedIndexByFile[key] = _lastSelectedIndex;
        _settingsService.Save();
    }

    private string GetSessionKey() => LoadedFilePath ?? "unsaved";

    private int GetLastTranslatedIndexFromParagraphs()
    {
        for (int i = Paragraphs.Count - 1; i >= 0; i--)
        {
            if (!string.IsNullOrEmpty(Paragraphs[i].TranslatedText))
                return i;
        }
        return -1;
    }

    private void SetLastTranslatedIndex(int idx)
    {
        if (idx < 0) return;
        _lastTranslatedIndex = Math.Max(_lastTranslatedIndex, idx);
        var key = GetSessionKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.MarkdownLastTranslatedIndexByFile[key] = _lastTranslatedIndex;
    }

    private void UpdateLastSelectedIndex(int idx)
    {
        if (idx < 0) return;
        _lastSelectedIndex = idx;
        CurrentRowNumber = idx + 1;
        var key = GetSessionKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.MarkdownLastSelectedIndexByFile[key] = _lastSelectedIndex;
    }

    private int GetRestoreRowIndex()
    {
        if (Paragraphs.Count == 0) return -1;
        var key = GetSessionKey();
        if (_settingsService.Settings.MarkdownLastSelectedIndexByFile.TryGetValue(key, out var selectedIdx)
            && selectedIdx >= 0)
        {
            _lastSelectedIndex = selectedIdx;
            var clamped = Math.Clamp(selectedIdx, 0, Paragraphs.Count - 1);
            CurrentRowNumber = clamped + 1;
            return clamped;
        }
        if (!_settingsService.Settings.MarkdownLastTranslatedIndexByFile.TryGetValue(key, out var lastIdx))
            lastIdx = GetLastTranslatedIndexFromParagraphs();
        _lastTranslatedIndex = lastIdx;
        if (lastIdx >= 0 && !string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.MarkdownLastTranslatedIndexByFile[key] = lastIdx;
        var result = lastIdx < 0 ? 0 : Math.Min(lastIdx + 1, Paragraphs.Count - 1);
        CurrentRowNumber = result + 1;
        return result;
    }
}
