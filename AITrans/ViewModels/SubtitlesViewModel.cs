using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AITrans.Models;
using AITrans.Services;

namespace AITrans.ViewModels;

public partial class SubtitlesViewModel : TranslationGridViewModel
{
    private readonly TranslationService _translationService;
    private readonly SettingsService _settingsService;
    private readonly CacheService _cacheService;
    private CancellationTokenSource? _cts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private ObservableCollection<SrtEntry> _entries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private bool _isTranslating;

    [ObservableProperty]
    private int _progress;

    [ObservableProperty]
    private string _selectedLanguage = "Bulgarian";

    [ObservableProperty]
    private string _translationProviderMode = "С ИИ";

    /// <summary>How many subtitle lines are grouped into a single request when translating with
    /// a local provider (Ollama/LM Studio). 1 keeps the original one-line-per-request behavior;
    /// higher values give the model surrounding context for short replicas.</summary>
    [ObservableProperty]
    private int _localBatchSize = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string? _loadedFilePath;

    [ObservableProperty]
    private string _cacheInfo = "";

    [ObservableProperty]
    private bool _hasCache;

    // Indices selected in the DataGrid
    private List<int> _selectedIndices = [];
    private int _lastTranslatedIndex = -1;
    private int _lastSelectedIndex = -1;

    public string[] AvailableLanguages { get; } = ["Bulgarian", "Russian", "English"];

    public string[] AvailableTranslationProviders { get; } = ["С ИИ", "DeepL", "DeepLX", "Azure", "Google"];

    public override IReadOnlyList<ITranslationRow> Rows => Entries;

    public bool HasEntries => Entries.Count > 0;

    /// <summary>There is something to close, and no translation is writing into it.</summary>
    public bool CanCloseFile => !IsTranslating && (Entries.Count > 0 || LoadedFilePath != null);

    /// <summary>True when the loaded file is a HoMM3 map-texts JSON (homm-hub.com) instead of an SRT.</summary>
    public bool IsMapTextsMode => Entries.Count > 0 && Entries[0].IsMapText;

    partial void OnEntriesChanged(ObservableCollection<SrtEntry> value)
    {
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsMapTextsMode));
    }

    internal CacheService CacheService => _cacheService;

    public SubtitlesViewModel(TranslationService translationService, SettingsService settingsService, CacheService cacheService)
    {
        _translationService = translationService;
        _settingsService = settingsService;
        _cacheService = cacheService;
        SelectedLanguage = settingsService.Settings.DefaultLanguage;
        TranslationProviderMode = ResolveTranslationProviderMode(settingsService.Settings);
        _localBatchSize = Math.Max(1, settingsService.Settings.SubtitlesLocalBatchSize);
        UpdateCacheInfo(null);
    }

    partial void OnLocalBatchSizeChanged(int value)
    {
        var clamped = Math.Max(1, value);
        _settingsService.Settings.SubtitlesLocalBatchSize = clamped;
        _settingsService.Save();
    }

    private static string ResolveTranslationProviderMode(AppSettings s) => s switch
    {
        { UseAzureTranslatorForSubtitles: true } => "Azure",
        { UseDeepLForSubtitles: true } => "DeepL",
        { UseDeepLXForSubtitles: true } => "DeepLX",
        { UseGoogleTranslateForSubtitles: true } => "Google",
        _ => "С ИИ"
    };

    partial void OnTranslationProviderModeChanged(string value)
    {
        var s = _settingsService.Settings;
        s.UseAzureTranslatorForSubtitles = value == "Azure";
        s.UseDeepLForSubtitles = value == "DeepL";
        s.UseDeepLXForSubtitles = value == "DeepLX";
        s.UseGoogleTranslateForSubtitles = value == "Google";
        _settingsService.Save();
    }

    /// <summary>Called by the view when the current row changes, by a click or by scrolling.</summary>
    public override void NotifyActiveRow(int idx) => UpdateLastSelectedIndex(idx);

    public void SetSelectedIndices(List<int> indices)
    {
        _selectedIndices = indices;
        if (_selectedIndices.Count > 0)
            UpdateLastSelectedIndex(_selectedIndices.Min());
    }

    /// <summary>Text to copy for the Original column from the currently selected rows —
    /// a single selected row copies just that cell; multiple rows are joined as separate
    /// entries (blank-line separated), same convention as the Markdown tab.</summary>
    public string GetSelectedOriginalText() => GetSelectedColumnText(e => e.OriginalText);

    /// <summary>Same as <see cref="GetSelectedOriginalText"/> but for the Translation column.</summary>
    public string GetSelectedTranslatedText() => GetSelectedColumnText(e => e.TranslatedText);

    private string GetSelectedColumnText(Func<SrtEntry, string> selector)
    {
        var indices = _selectedIndices
            .Distinct()
            .Where(i => i >= 0 && i < Entries.Count)
            .OrderBy(i => i)
            .ToList();

        return string.Join("\n\n", indices.Select(i => selector(Entries[i])));
    }

    /// <summary>Inserts a new empty row right below the last selected row (or at the end,
    /// if nothing is selected/there are no rows yet).</summary>
    [RelayCommand]
    private void InsertRowBelow()
    {
        if (IsMapTextsMode)
        {
            StatusText = "Във файл с текстове от карта не се добавят редове: ключовете трябва да съвпадат с картата.";
            return;
        }

        var insertAfter = _selectedIndices.Count > 0
            ? Math.Clamp(_selectedIndices.Max(), -1, Entries.Count - 1)
            : Entries.Count - 1;

        var insertAt = insertAfter + 1;
        var timeCode = insertAfter >= 0 && insertAfter < Entries.Count ? Entries[insertAfter].EndTime : "00:00:00,000";
        Entries.Insert(insertAt, new SrtEntry { StartTime = timeCode, EndTime = timeCode });

        ReindexEntries();
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(CanCloseFile));

        PerformSearch();

        StatusText = "Inserted new row.";
        ScrollToRow = insertAt;
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (IsMapTextsMode)
        {
            StatusText = "Във файл с текстове от карта не се трият редове: ключовете трябва да съвпадат с картата.";
            return;
        }

        if (Entries.Count == 0 || _selectedIndices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }

        var indices = _selectedIndices
            .Distinct()
            .Where(i => i >= 0 && i < Entries.Count)
            .OrderByDescending(i => i)
            .ToList();

        if (indices.Count == 0)
        {
            StatusText = "No rows selected.";
            return;
        }

        var firstRemoved = indices.Min();
        foreach (var idx in indices)
            Entries.RemoveAt(idx);

        _selectedIndices.Clear();
        _lastSelectedIndex = -1;

        ReindexEntries();
        OnPropertyChanged(nameof(HasEntries));
        PerformSearch();

        StatusText = $"Deleted {indices.Count} row(s).";
        if (Entries.Count > 0)
            ScrollToRow = Math.Min(firstRemoved, Entries.Count - 1);
    }

    public void LoadFile(string path)
    {
        try
        {
            var content = System.IO.File.ReadAllText(path, Encoding.UTF8);
            LoadFileCore(Parse(content, path), path, System.IO.Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or System.IO.IOException)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    /// <summary>Loads from a picked <see cref="IStorageFile"/> via its stream (works on Browser/Android).</summary>
    public async Task LoadFileAsync(IStorageFile file)
    {
        try
        {
            var content = await file.ReadAllTextAsync();
            LoadFileCore(Parse(content, file.Name), file.GetDisplayPath(), file.Name);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or System.IO.IOException)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    /// <summary>SRT subtitles, or HoMM3 map texts for a .json file.</summary>
    private static List<SrtEntry> Parse(string content, string fileName) =>
        HommMapTexts.IsMapTextsFile(fileName) ? HommMapTexts.ParseContent(content) : SrtParser.ParseContent(content);

    /// <summary>File content to save in the format of the loaded file.</summary>
    private string BuildSaveContent()
    {
        if (!IsMapTextsMode)
            return SrtParser.BuildContent([.. Entries]);

        // The game shows map texts in Windows-1251: fix what the translator produced outside it.
        var unknown = new HashSet<string>();
        var changed = 0;
        foreach (var e in Entries)
        {
            if (string.IsNullOrEmpty(e.TranslatedText)) continue;
            var clean = HommMapTexts.SanitizeForCp1251(e.TranslatedText, unknown);
            if (clean == e.TranslatedText) continue;
            e.TranslatedText = clean;
            changed++;
        }
        _saveNote = changed == 0 ? ""
            : unknown.Count == 0 ? $" Поправени знаци извън Windows-1251 в {changed} реда (напр. ѝ → й)."
            : $" Знаци извън Windows-1251 в {changed} реда; заменени с '?': {string.Join(" ", unknown)}";
        return HommMapTexts.BuildContent(Entries);
    }

    private string _saveNote = "";

    /// <summary>Suggested name for the saved file: "map-texts-bg.json" for map texts, the SRT name otherwise.</summary>
    public string SuggestedSaveFileName()
    {
        var baseName = System.IO.Path.GetFileNameWithoutExtension(LoadedFilePath ?? "translation");
        if (!IsMapTextsMode) return baseName + ".srt";
        var code = SelectedLanguage switch { "Bulgarian" => "bg", "Russian" => "ru", "English" => "en", _ => "tr" };
        return $"{baseName}-{code}.json";
    }

    private void LoadFileCore(List<SrtEntry> parsed, string displayPath, string fileName)
    {
        Entries = new ObservableCollection<SrtEntry>(parsed);
        LoadedFilePath = displayPath;
        StatusText = $"Loaded {parsed.Count} entries from {fileName}";
        OnPropertyChanged(nameof(HasEntries));
        UpdateCacheInfo(displayPath);
        RequestRestoreScroll();
        PerformSearch();
    }

    /// <summary>Closes the original and its translation and empties the tab. Files on disk and
    /// cached sessions are not touched.</summary>
    public void CloseFile()
    {
        if (!CanCloseFile) return;
        PersistSessionState(); // the last row is remembered for the next time the file is opened

        Entries = [];
        LoadedFilePath = null;
        _selectedIndices = [];
        _lastSelectedIndex = -1;
        _lastTranslatedIndex = -1;
        CurrentRowNumber = 1;
        GoToRowNumber = 1;
        Progress = 0;
        PerformSearch();
        OnPropertyChanged(nameof(HasEntries));
        UpdateCacheInfo(null);
        StatusText = "Файлът е затворен.";
    }

    /// <summary>Loads a previously saved translation into the Translation column, next to the
    /// original that is already loaded. The original and its file path stay as they are.</summary>
    public async Task LoadTranslationAsync(IStorageFile file)
    {
        try
        {
            var content = await file.ReadAllTextAsync();
            LoadTranslationCore(Parse(content, file.Name), file.Name);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException
                                       or System.IO.IOException or UnauthorizedAccessException)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    /// <summary>False (with an explanation in the status bar) when a translation can't be loaded right now.</summary>
    public bool CanLoadTranslation()
    {
        if (IsTranslating)
            StatusText = "Изчакайте или прекратете текущия превод, преди да заредите друг.";
        else if (Entries.Count == 0)
            StatusText = "Първо заредете оригинала от меню Файл, после превода към него.";
        else
            return true;
        return false;
    }

    private void LoadTranslationCore(List<SrtEntry> saved, string fileName)
    {
        if (!CanLoadTranslation()) return;
        if (saved.Count == 0)
        {
            StatusText = $"В {fileName} няма разпознати редове.";
            return;
        }
        if (saved[0].IsMapText != IsMapTextsMode)
        {
            StatusText = $"{fileName} е в друг формат от заредения оригинал.";
            return;
        }

        var texts = TranslationMatcher.MatchEntries([.. Entries], saved);
        var matched = texts.Count(t => t != null);
        if (matched == 0)
        {
            StatusText = $"Нито един ред от {fileName} не съответства на оригинала. Преводът не е променен.";
            return;
        }

        var untranslated = 0;
        for (int i = 0; i < Entries.Count; i++)
        {
            var text = texts[i] ?? "";
            if (text.Length > 0 && TranslationMatcher.SameText(text, Entries[i].OriginalText))
            {
                text = "";
                untranslated++;
            }
            Entries[i].TranslatedText = text;
        }

        RecomputeSearchMatches(keepPosition: true);

        var status = $"Зареден превод от {fileName}: {matched} от {Entries.Count} реда съпоставени.";
        if (untranslated > 0) status += $" {untranslated} съвпадат с оригинала и са оставени празни.";
        if (saved.Count > matched) status += $" {saved.Count - matched} реда от файла нямат съответствие и са пропуснати.";
        StatusText = status;
    }

    public void SaveFile(string path)
    {
        System.IO.File.WriteAllText(path, BuildSaveContent(), new UTF8Encoding(false));
        StatusText = $"Saved to {System.IO.Path.GetFileName(path)}.{_saveNote}";
        // Cache is preserved so translation progress isn't lost
        UpdateCacheInfo(LoadedFilePath);
    }

    public async Task SaveFileAsync(IStorageFile file)
    {
        await file.WriteAllTextAsync(BuildSaveContent());
        StatusText = $"Saved to {file.Name}.{_saveNote}";
        UpdateCacheInfo(LoadedFilePath);
    }

    [RelayCommand]
    private void SaveCache()
    {
        if (Entries.Count == 0) { StatusText = "Nothing to cache."; return; }
        var filePath = LoadedFilePath ?? "unsaved";
        _cacheService.SaveSubtitleSession(filePath, SelectedLanguage, Entries);
        UpdateCacheInfo(filePath);
        StatusText = $"Session cached ({Entries.Count} entries).";
    }

    [RelayCommand]
    private void LoadCache()
    {
        string? keyToLoad = null;
        if (LoadedFilePath != null && _cacheService.GetSubtitleCacheInfo(LoadedFilePath) != null)
            keyToLoad = LoadedFilePath;
        else
            keyToLoad = _cacheService.GetLatestSubtitleSession()?.FilePath;

        if (keyToLoad == null) { StatusText = "No cached session found."; return; }
        LoadCacheFromKey(keyToLoad);
    }

    public void LoadCacheFromKey(string key)
    {
        var entries = _cacheService.LoadSubtitleEntries(key);
        if (entries == null || entries.Count == 0) { StatusText = "Cached session is empty."; return; }

        if (LoadedFilePath == null) LoadedFilePath = key;
        Entries = new ObservableCollection<SrtEntry>(entries);
        OnPropertyChanged(nameof(HasEntries));
        var info = _cacheService.GetSubtitleCacheInfo(key);
        StatusText = $"Restored {entries.Count} entries from cache ({info?.TranslatedEntries}/{info?.TotalEntries} translated).";
        UpdateCacheInfo(key);
        RequestRestoreScroll();
        PerformSearch();
    }

    public void RefreshCacheInfo() => UpdateCacheInfo(LoadedFilePath);

    public void RequestRestoreScroll()
    {
        if (Entries.Count == 0) return;
        var idx = GetRestoreRowIndex();
        CurrentRowNumber = idx + 1;
        GoToRowNumber = idx + 1;
        ScrollToRow = idx;
    }

    private void UpdateCacheInfo(string? filePath)
    {
        var all = _cacheService.GetAllSubtitleSessions();
        if (all.Count == 0)
        {
            HasCache = false;
            CacheInfo = "";
            return;
        }
        HasCache = true;
        var info = (filePath != null ? all.Find(s => s.FilePath == filePath) : null) ?? all[0];
        var name = System.IO.Path.GetFileName(info.FilePath);
        if (string.IsNullOrEmpty(name)) name = info.FilePath;
        CacheInfo = all.Count == 1
            ? $"Cached: {name} — {info.TranslatedEntries}/{info.TotalEntries} translated — {info.SavedAt.ToLocalTime():HH:mm}"
            : $"Cached: {all.Count} sessions (latest: {name} — {info.SavedAt.ToLocalTime():HH:mm})";
    }

    private void ReindexEntries()
    {
        for (int i = 0; i < Entries.Count; i++)
            Entries[i].Index = i + 1;
    }

    [RelayCommand]
    private async Task TranslateAsync()
    {
        await TranslateRangeAsync(0, Entries.Count - 1);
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
        await TranslateRangeAsync(fromIndex, Entries.Count - 1);
    }

    [RelayCommand]
    private void CancelTranslation()
    {
        _cts?.Cancel();
    }

    private async Task TranslateRangeAsync(int from, int to)
    {
        var indices = Enumerable.Range(from, to - from + 1).ToList();
        await TranslateIndicesAsync(indices);
    }

    private async Task TranslateIndicesAsync(List<int> indices)
    {
        if (Entries.Count == 0 || indices.Count == 0) return;

        IsTranslating = true;
        Progress = 0;
        _cts = new CancellationTokenSource();

        var indexMap = indices.Where(i => i >= 0 && i < Entries.Count).Distinct().ToList();
        var counter = new TranslationCounter(indexMap.Count);
        StatusText = $"Translating {counter.Total} entries...";

        try
        {
            if (IsMapTextsMode)
                await TranslateMapTextsAsync(indexMap, counter, _cts.Token);
            else
                await TranslateSubtitlesAsync(indexMap, counter, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = $"Cancelled. {counter.Done} of {counter.Total} entries translated.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error after {counter.Done}/{counter.Total}: {ex.Message}";
        }
        finally
        {
            IsTranslating = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private sealed class TranslationCounter(int total)
    {
        public int Total { get; } = total;
        public int Done { get; set; }
    }

    private async Task TranslateSubtitlesAsync(List<int> indexMap, TranslationCounter counter, CancellationToken ct)
    {
        var texts = indexMap.Select(i => Entries[i].OriginalText).ToList();

        void OnEntryTranslated(int batchIdx, string text)
        {
            if (batchIdx < 0 || batchIdx >= indexMap.Count) return;
            var realIdx = indexMap[batchIdx];
            Entries[realIdx].TranslatedText = text;
            SetLastTranslatedIndex(realIdx);
            counter.Done++;
            StatusText = $"Translated {counter.Done}/{counter.Total}...";
        }

        var translations = await TranslateWithProviderAsync(texts, OnEntryTranslated, null, ct);
        if (translations == null) return; // configuration error, already reported

        for (int i = 0; i < indexMap.Count && i < translations.Count; i++)
        {
            var realIdx = indexMap[i];
            if (!string.IsNullOrEmpty(translations[i]) && string.IsNullOrEmpty(Entries[realIdx].TranslatedText))
                Entries[realIdx].TranslatedText = translations[i];
        }

        StatusText = $"Done. {counter.Done} of {counter.Total} entries translated.";
    }

    /// <summary>
    /// HoMM3 map texts: names come from the hero glossary (or are transliterated) without any request;
    /// other texts go to the translator once per distinct text, with highlight tags protected.
    /// </summary>
    private async Task TranslateMapTextsAsync(List<int> indexMap, TranslationCounter counter, CancellationToken ct)
    {
        var glossary = HommHeroGlossary.Load();
        var toBulgarian = SelectedLanguage == "Bulgarian";
        var toCyrillic = toBulgarian || SelectedLanguage == "Russian";

        // 1) Names: glossary / transliteration, no translator involved.
        var transliterated = new List<int>();
        var textRows = new List<int>();
        foreach (var idx in indexMap)
        {
            var e = Entries[idx];
            if (string.IsNullOrWhiteSpace(e.OriginalText))
                continue;
            if (!HommMapTexts.IsNameKey(e.MapKey))
            {
                textRows.Add(idx);
                continue;
            }

            if (toBulgarian)
            {
                e.TranslatedText = glossary.Translate(e.OriginalText, out var fromGlossary);
                if (!fromGlossary) transliterated.Add(idx + 1);
            }
            else if (toCyrillic)
            {
                // The glossary is Bulgarian (ъ, ДЖ…); Russian gets plain rule-based transliteration.
                e.TranslatedText = string.Join(' ', e.OriginalText.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(HommHeroGlossary.Transliterate));
                transliterated.Add(idx + 1);
            }
            else
            {
                e.TranslatedText = e.OriginalText; // Latin-script target: names stay as they are
            }
            SetLastTranslatedIndex(idx);
            counter.Done++;
        }

        // 2) Texts: one request item per distinct text, tags replaced by ⟦n⟧ markers.
        var uniqueTexts = new List<string>();
        var uniqueTags = new List<List<string>>();
        var rowsByUnique = new List<List<int>>();
        var uniqueIndexByText = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var idx in textRows)
        {
            var protectedText = HommMapTexts.ProtectTags(Entries[idx].OriginalText, out var tags);
            if (!uniqueIndexByText.TryGetValue(protectedText, out var u))
            {
                u = uniqueTexts.Count;
                uniqueIndexByText[protectedText] = u;
                uniqueTexts.Add(protectedText);
                uniqueTags.Add(tags);
                rowsByUnique.Add([]);
            }
            rowsByUnique[u].Add(idx);
        }

        var countedRows = new HashSet<int>();
        void Apply(int u, string text)
        {
            if (u < 0 || u >= uniqueTexts.Count || string.IsNullOrEmpty(text)) return;
            var restored = HommMapTexts.RestoreTags(text, uniqueTags[u]);
            foreach (var idx in rowsByUnique[u])
            {
                Entries[idx].TranslatedText = restored;
                SetLastTranslatedIndex(idx);
                if (countedRows.Add(idx)) counter.Done++;
            }
            StatusText = $"Translated {counter.Done}/{counter.Total}...";
        }

        if (uniqueTexts.Count > 0)
        {
            var prompt = BuildMapTextsPrompt(glossary, textRows.Select(i => Entries[i].OriginalText), toBulgarian);
            var translations = await TranslateWithProviderAsync(uniqueTexts, Apply, prompt, ct);
            if (translations == null) return; // configuration error, already reported
            // Items the progress callback did not deliver.
            for (int u = 0; u < translations.Count && u < uniqueTexts.Count; u++)
                if (rowsByUnique[u].Any(i => !countedRows.Contains(i)))
                    Apply(u, translations[u]);
        }

        // 3) Report what needs a human look.
        var badFormatting = textRows
            .Where(i => !string.IsNullOrEmpty(Entries[i].TranslatedText)
                        && !HommMapTexts.FormattingMatches(Entries[i].OriginalText, Entries[i].TranslatedText))
            .Select(i => i + 1)
            .ToList();
        var sb = new StringBuilder($"Done. {counter.Done} of {counter.Total} entries translated");
        if (uniqueTexts.Count < textRows.Count)
            sb.Append($" ({textRows.Count - uniqueTexts.Count} repeated texts reused)");
        sb.Append('.');
        if (transliterated.Count > 0)
            sb.Append($" Имена извън речника, транслитерирани автоматично (редове {string.Join(", ", transliterated)}): проверете ги или ги добавете в {HommHeroGlossary.FileName}.");
        if (badFormatting.Count > 0)
            sb.Append($" ВНИМАНИЕ: тагове {{…}} или нови редове се различават от оригинала на редове {string.Join(", ", badFormatting)}.");
        StatusText = sb.ToString();
    }

    private static string BuildMapTextsPrompt(HommHeroGlossary glossary, IEnumerable<string> texts, bool toBulgarian)
    {
        var sb = new StringBuilder(
            "The lines are texts from a Heroes of Might and Magic III map: the map name and description, " +
            "signs, event and quest messages. Use the established fantasy game terminology of the target language " +
            "(e.g. Sawmill, Seer Hut, Ore, Gems, Mercury). Markers such as ⟦0⟧ are formatting tags: copy each one " +
            "unchanged to the matching place in the translation. Transliterate personal and place names into the " +
            "target script. Silently fix obvious spelling mistakes of the original. Keep the map name short.");

        if (toBulgarian)
        {
            var names = texts.SelectMany(glossary.FindIn).DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count > 0)
                sb.Append(" Use exactly these names: ").Append(string.Join(", ", names.Select(p => $"{p.Key} = {p.Value}"))).Append('.');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Translates <paramref name="texts"/> with the provider selected for this tab. <paramref name="onEntryTranslated"/>
    /// is called per item as results arrive. Returns null (after setting StatusText) when the provider is not configured.
    /// <paramref name="extraInstructions"/> reaches only AI providers.
    /// </summary>
    private async Task<List<string>?> TranslateWithProviderAsync(
        List<string> texts, Action<int, string> onEntryTranslated, string? extraInstructions, CancellationToken ct)
    {
        var settings = _settingsService.Settings;
        var progress = new Progress<int>(p => Progress = p);

        if (settings.UseAzureTranslatorForSubtitles)
        {
            if (string.IsNullOrWhiteSpace(settings.AzureTranslatorApiKey))
            {
                StatusText = "Error: Azure Translator API key not set. Go to Settings tab.";
                return null;
            }
            return await _translationService.TranslateAzureTranslatorBatchAsync(
                texts, SelectedLanguage,
                settings.AzureTranslatorApiKey, settings.AzureTranslatorEndpoint, settings.AzureTranslatorRegion,
                progress, onEntryTranslated, ct, settings.DelayBetweenRequestsMs);
        }

        if (settings.UseDeepLForSubtitles)
        {
            if (string.IsNullOrWhiteSpace(settings.DeepLApiKey))
            {
                StatusText = "Error: DeepL API key not set. Go to Settings tab.";
                return null;
            }
            return await _translationService.TranslateDeepLBatchAsync(
                texts, SelectedLanguage, settings.DeepLApiKey, settings.DeepLFreeApi,
                progress, onEntryTranslated, ct, settings.DelayBetweenRequestsMs);
        }

        if (settings.UseDeepLXForSubtitles)
            return await _translationService.TranslateDeepLXBatchAsync(
                texts, SelectedLanguage, settings.DeepLXEndpoint, settings.DeepLXToken,
                progress, onEntryTranslated, ct, settings.DelayBetweenRequestsMs);

        if (settings.UseGoogleTranslateForSubtitles)
            return await _translationService.TranslateGoogleFreeBatchAsync(
                texts, SelectedLanguage,
                progress, onEntryTranslated, ct, settings.DelayBetweenRequestsMs);

        var apiKey = settings.ActiveApiKey;
        if (string.IsNullOrWhiteSpace(apiKey) && settings.ActiveProviderRequiresApiKey)
        {
            StatusText = "Error: API key not set. Go to Settings tab.";
            return null;
        }
        return await _translationService.TranslateSubtitleBatchAsync(
            texts, SelectedLanguage, apiKey, settings.ActiveModel, settings.ActiveEndpoint,
            settings.BatchSize, settings.DelayBetweenRequestsMs,
            progress, onEntryTranslated, settings, ct, LocalBatchSize, extraInstructions);
    }

    public void PersistSessionState()
    {
        if (Entries.Count == 0) return;
        var key = GetSessionKey();
        var lastIdx = GetLastTranslatedIndexFromEntries();
        if (!string.IsNullOrWhiteSpace(key) && lastIdx >= 0)
            _settingsService.Settings.SubtitlesLastTranslatedIndexByFile[key] = lastIdx;
        if (!string.IsNullOrWhiteSpace(key) && _lastSelectedIndex >= 0)
            _settingsService.Settings.SubtitlesLastSelectedIndexByFile[key] = _lastSelectedIndex;
        _settingsService.Save();
    }

    private string GetSessionKey() => LoadedFilePath ?? "unsaved";

    private int GetLastTranslatedIndexFromEntries()
    {
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            if (!string.IsNullOrEmpty(Entries[i].TranslatedText))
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
            _settingsService.Settings.SubtitlesLastTranslatedIndexByFile[key] = _lastTranslatedIndex;
    }

    private void UpdateLastSelectedIndex(int idx)
    {
        if (idx < 0) return;
        _lastSelectedIndex = idx;
        CurrentRowNumber = idx + 1;
        var key = GetSessionKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.SubtitlesLastSelectedIndexByFile[key] = _lastSelectedIndex;
    }

    private int GetRestoreRowIndex()
    {
        if (Entries.Count == 0) return -1;
        var key = GetSessionKey();
        if (_settingsService.Settings.SubtitlesLastSelectedIndexByFile.TryGetValue(key, out var selectedIdx)
            && selectedIdx >= 0)
        {
            _lastSelectedIndex = selectedIdx;
            return Math.Clamp(selectedIdx, 0, Entries.Count - 1);
        }
        if (!_settingsService.Settings.SubtitlesLastTranslatedIndexByFile.TryGetValue(key, out var lastIdx))
            lastIdx = GetLastTranslatedIndexFromEntries();
        _lastTranslatedIndex = lastIdx;
        if (lastIdx >= 0 && !string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.SubtitlesLastTranslatedIndexByFile[key] = lastIdx;
        if (lastIdx < 0) return 0;
        return Math.Min(lastIdx + 1, Entries.Count - 1);
    }
}
