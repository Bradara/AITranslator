using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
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

/// <summary>Signals the view to scroll the rendered preview to a specific heading. A new
/// instance (distinct Nonce) is created on every click so re-selecting the same heading
/// still raises PropertyChanged.</summary>
public record HeadingNavRequest(int Level, string Title, int ParagraphIndex, int Nonce);

/// <summary>Signals the view to bring a clicked reader mark into view (same Nonce trick as
/// <see cref="HeadingNavRequest"/>).</summary>
public record MarkNavRequest(MarkItem Mark, int Nonce);

/// <summary>The three ways the left panel can show the document.</summary>
public enum PreviewDisplayMode
{
    /// <summary>Read-only formatted preview (Markdown.Avalonia).</summary>
    Rendered,
    /// <summary>Plain-text raw markdown editor.</summary>
    RawEditor,
    /// <summary>WYSIWYG editor (Desktop only — see <see cref="WysiwygEditorProvider"/>).</summary>
    Wysiwyg
}

public partial class MarkdownPreviewViewModel : ViewModelBase
{
    private readonly SpeechService _speechService;
    private readonly SettingsService _settingsService;
    private readonly CacheService _cacheService;
    private readonly EpubExportService _epubExportService;
    private readonly TranslationService _translationService;
    private readonly FlashcardService _flashcardService;
    private CancellationTokenSource? _speechCts;
    private CancellationTokenSource? _readTimerCts;
    // Live remaining time for the running countdown; null when no read timer is active.
    // Shared with IncreaseReadTimer/DecreaseReadTimer so the arrows can adjust it mid-read.
    private TimeSpan? _readTimerRemaining;
    private CancellationTokenSource? _chatCts;
    private readonly Stack<string> _navHistory = new();
    private bool _loadingFile;

    /// <summary>Raw YAML front matter block (including the --- delimiters) extracted from the
    /// loaded file, or null if it has none — re-prepended on save so it isn't lost.</summary>
    private string? _yamlFrontMatter;
    private int _headingNavNonce;

    internal CacheService CacheService => _cacheService;

    // List of (charStart in PlainText, plain paragraph text)
    private List<(int charStart, string text)> _paragraphSpans = [];
    // Raw markdown paragraphs (unsplit, for pagination rendering)
    private List<string> _rawParagraphs = [];
    private int _selectionStart;
    private double _lastScrollRatio;

    // ──────────────────────────────────────────────────────
    //  Observable properties — document
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string _markdownText = "";

    [ObservableProperty]
    private string _currentPageMarkdown = "";

    [ObservableProperty]
    private string _plainText = "";

    [ObservableProperty]
    private int _scrollToParagraph = -1;

    [ObservableProperty]
    private bool _isSpeaking;

    [ObservableProperty]
    private bool _isSpeechPaused;

    /// <summary>Reading time limit as "M:SS" (or plain seconds). Doubles as the live
    /// countdown display while reading — restored to the original value once reading stops.</summary>
    [ObservableProperty]
    private string _readTimerInput = "5:00";

    [ObservableProperty]
    private bool _isExporting;

    [ObservableProperty]
    private string _statusText = "Ready — open a markdown file or paste text below";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private string? _loadedFilePath;

    [ObservableProperty]
    private string _readLanguage = "Bulgarian";

    [ObservableProperty]
    private double _previewFontSize = 18;

    [ObservableProperty]
    private bool _hasUnsavedChanges;

    // ──────────────────────────────────────────────────────
    //  Observable properties — pagination
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private int _currentPage;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private int _paragraphsPerPage = 25;

    [ObservableProperty]
    private List<int> _pageNumbers = [1];

    [ObservableProperty]
    private int _selectedPageNumber = 1;

    public string PageIndicatorText => TotalPages == 0 ? "0 / 0" : $"{CurrentPage + 1} / {TotalPages}";

    // ──────────────────────────────────────────────────────
    //  Observable properties — table of contents
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private ObservableCollection<TocItem> _tocItems = [];

    public bool HasToc => TocItems.Count > 0;

    [ObservableProperty]
    private bool _showToc;

    /// <summary>Set by NavigateToHeadingCommand; the view consumes it to scroll the rendered
    /// preview to the matching heading once the target page has rendered.</summary>
    [ObservableProperty]
    private HeadingNavRequest? _headingNavRequest;

    partial void OnShowTocChanged(bool value) => OnPropertyChanged(nameof(ShowSidePanel));

    // ──────────────────────────────────────────────────────
    //  Observable properties — reader marks (==text==^[note])
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private ObservableCollection<MarkItem> _marks = [];

    public bool HasMarks => Marks.Count > 0;

    [ObservableProperty]
    private bool _showMarks;

    partial void OnShowMarksChanged(bool value) => OnPropertyChanged(nameof(ShowSidePanel));

    /// <summary>The left side panel hosts both the TOC and the marks list.</summary>
    public bool ShowSidePanel => ShowToc || ShowMarks;

    [ObservableProperty]
    private MarkNavRequest? _markNavRequest;

    // ──────────────────────────────────────────────────────
    //  Observable properties — word list
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private ObservableCollection<WordListEntry> _wordList = [];

    public int WordListCount => WordList.Count;

    // ──────────────────────────────────────────────────────
    //  Observable properties — preview/edit toggle
    // ──────────────────────────────────────────────────────

    /// <summary>WYSIWYG where the platform has it (Desktop), the read-only preview elsewhere.</summary>
    private static PreviewDisplayMode DefaultReadingMode =>
        WysiwygEditorProvider.IsAvailable ? PreviewDisplayMode.Wysiwyg : PreviewDisplayMode.Rendered;

    [ObservableProperty]
    private PreviewDisplayMode _displayMode = DefaultReadingMode;

    public bool IsRenderedMode => DisplayMode == PreviewDisplayMode.Rendered;
    public bool IsRawEditorMode => DisplayMode == PreviewDisplayMode.RawEditor;
    public bool IsWysiwygMode => DisplayMode == PreviewDisplayMode.Wysiwyg;

    /// <summary>True for the two modes that render one page of <see cref="_rawParagraphs"/> at a
    /// time (Rendered and WYSIWYG) — drives whether the shared page-navigation bar is shown.</summary>
    public bool IsPaginatedMode => IsRenderedMode || IsWysiwygMode;

    /// <summary>True only when the Desktop head has registered a WYSIWYG editor factory —
    /// drives whether the WYSIWYG button appears at all.</summary>
    public bool IsWysiwygAvailable => WysiwygEditorProvider.IsAvailable;

    partial void OnDisplayModeChanged(PreviewDisplayMode value)
    {
        OnPropertyChanged(nameof(IsRenderedMode));
        OnPropertyChanged(nameof(IsRawEditorMode));
        OnPropertyChanged(nameof(IsWysiwygMode));
        OnPropertyChanged(nameof(IsPaginatedMode));
    }

    // ──────────────────────────────────────────────────────
    //  Observable properties — in-document search
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private string _searchQuery = "";

    [ObservableProperty]
    private string _searchStatusText = "";

    partial void OnSearchQueryChanged(string value) => SearchStatusText = "";

    [RelayCommand]
    private void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    private void ToggleSearch()
    {
        IsSearchOpen = !IsSearchOpen;
        if (!IsSearchOpen) SearchStatusText = "";
    }

    [RelayCommand]
    private void CloseSearch()
    {
        IsSearchOpen = false;
        SearchStatusText = "";
    }

    // ──────────────────────────────────────────────────────
    //  Observable properties — AI chat
    // ──────────────────────────────────────────────────────

    [ObservableProperty]
    private string _chatInput = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseFile))]
    private bool _isChatBusy;

    [ObservableProperty]
    private string _chatLanguage = "Bulgarian";

    [ObservableProperty]
    private string _translationProviderMode = "С ИИ";

    /// <summary>Incremented each time a new message is appended — view scrolls to bottom.</summary>
    [ObservableProperty]
    private int _chatScrollRequest;

    public ObservableCollection<ChatMessage> ChatMessages { get; } = [];

    public string[] AvailableLanguages { get; } = ["Bulgarian", "Russian", "English", "German", "French", "Spanish", "Japanese"];

    public string[] AvailableTranslationProviders { get; } = ["С ИИ", "DeepL", "DeepLX", "Azure", "Google"];

    /// <summary>Shows which chat provider/model is active (read from settings at access time).</summary>
    public string ChatProviderModelDisplay
    {
        get
        {
            var s = _settingsService.Settings;
            var label = s.EffectiveChatProvider switch
            {
                AiProvider.GitHubCopilot => "GitHub Copilot",
                AiProvider.OpenRouter => "OpenRouter",
                AiProvider.Gemini => "Gemini",
                AiProvider.DeepSeek => "DeepSeek",
                AiProvider.Groq => "xAI",
                _ => "OpenAI"
            };
            return $"{label} / {s.ChatActiveModel}";
        }
}

    // ──────────────────────────────────────────────────────
    //  Constructor
    // ──────────────────────────────────────────────────────

    public MarkdownPreviewViewModel(
        SpeechService speechService,
        SettingsService settingsService,
        CacheService cacheService,
        EpubExportService epubExportService,
        TranslationService translationService,
        FlashcardService flashcardService,
        ObservableCollection<WordListEntry> sharedWordList)
    {
        _speechService = speechService;
        _settingsService = settingsService;
        _cacheService = cacheService;
        _epubExportService = epubExportService;
        _translationService = translationService;
        _flashcardService = flashcardService;

        WordList = sharedWordList;
        WordList.CollectionChanged += (_, _) => OnPropertyChanged(nameof(WordListCount));

        // Pre-populate language from settings if set
        var src = settingsService.Settings.SpeechSourceLanguage;
        if (!string.IsNullOrWhiteSpace(src) && AvailableLanguages.Contains(src))
            ReadLanguage = src;

        var defaultLang = settingsService.Settings.DefaultLanguage;
        if (!string.IsNullOrWhiteSpace(defaultLang) && AvailableLanguages.Contains(defaultLang))
            ChatLanguage = defaultLang;

        TranslationProviderMode = ResolveTranslationProviderMode(settingsService.Settings);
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

    // ──────────────────────────────────────────────────────
    //  EPUB Export
    // ──────────────────────────────────────────────────────

    public async Task<EpubExportResult?> ExportToEpubAsync(
        string outputPath,
        IReadOnlyList<string>? extraBaseDirs = null)
    {
        if (string.IsNullOrWhiteSpace(MarkdownText))
        {
            StatusText = "Nothing to export.";
            return null;
        }

        try
        {
            IsExporting = true;
            StatusText = "Exporting EPUB...";
            var fallbackDirs = new List<string>();
            var workingFolder = _settingsService.Settings.EbookWorkingFolder;
            if (!string.IsNullOrWhiteSpace(workingFolder))
                fallbackDirs.Add(workingFolder);
            if (extraBaseDirs != null)
                fallbackDirs.AddRange(extraBaseDirs.Where(d => !string.IsNullOrWhiteSpace(d)));

            var result = await _epubExportService.ExportAsync(
                MarkdownText,
                LoadedFilePath,
                outputPath,
                ReadLanguage,
                CancellationToken.None,
                fallbackBaseDirs: fallbackDirs);

            if (result.SkippedImages > 0)
            {
                StatusText = $"EPUB exported with {result.SkippedImages} skipped images: {Path.GetFileName(outputPath)}.";
            }
            else
            {
                StatusText = $"EPUB exported: {Path.GetFileName(outputPath)}.";
            }

            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"Export failed: {ex.Message}";
            return null;
        }
        finally
        {
            IsExporting = false;
        }
    }

    /// <summary>Called from code-behind when InputTextBox text changes (paste).</summary>
    public void SetMarkdown(string markdown)
    {
        var (frontMatter, body, tocFlag) = ExtractFrontMatter(markdown);
        _yamlFrontMatter = frontMatter;
        MarkdownText = body;
        ShowToc = tocFlag && TocItems.Count > 0;
        ShowMarks = Marks.Count > 0;
        StatusText = $"Loaded {_paragraphSpans.Count} paragraphs.";
    }

    partial void OnMarkdownTextChanged(string value)
    {
        if (!_loadingFile)
            HasUnsavedChanges = true;
        BuildPlainText();
        RebuildPages();
    }

    partial void OnCurrentPageChanged(int value)
    {
        RebuildCurrentPage();
        SaveCurrentPageToSettings();
        SelectedPageNumber = value + 1;
        OnPropertyChanged(nameof(PageIndicatorText));
    }

    partial void OnSelectedPageNumberChanged(int value)
    {
        var pageIndex = value - 1;
        if (pageIndex >= 0 && pageIndex < TotalPages && pageIndex != CurrentPage)
            CurrentPage = pageIndex;
    }

    partial void OnParagraphsPerPageChanged(int value)
    {
        RebuildPages();
    }

    public void LoadFile(string path)
    {
        PushCurrentToHistory();
        LoadFileCore(File.ReadAllText(path), path, Path.GetFileName(path));
        RegisterRecentFile(path);
        GoBackCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads from a picked <see cref="IStorageFile"/> via its stream (works on Browser/Android).</summary>
    public async Task LoadFileAsync(IStorageFile file)
    {
        PushCurrentToHistory();
        var content = await file.ReadAllTextAsync();
        var displayPath = file.GetDisplayPath();
        LoadFileCore(content, displayPath, file.Name);
        RegisterRecentFile(displayPath);
        GoBackCommand.NotifyCanExecuteChanged();
    }

    private void PushCurrentToHistory()
    {
        if (!string.IsNullOrEmpty(LoadedFilePath))
        {
            SaveChatHistory();
            _navHistory.Push(LoadedFilePath);
        }
    }

    private void LoadFileCore(string content, string displayPath, string fileName)
    {
        _loadingFile = true;
        // Set the path before the content so GetPreviewKey() resolves to the new file
        // when MarkdownText's setter synchronously triggers RebuildPages() below.
        LoadedFilePath = displayPath;
        var (frontMatter, body, tocFlag) = ExtractFrontMatter(content);
        _yamlFrontMatter = frontMatter;
        MarkdownText = body;  // triggers OnMarkdownTextChanged → BuildPlainText()/RebuildToc()
        _loadingFile = false;
        HasUnsavedChanges = false;
        ShowToc = tocFlag && TocItems.Count > 0;
        ShowMarks = Marks.Count > 0;
        StatusText = $"Loaded {_paragraphSpans.Count} paragraphs from {fileName}.";
        RestoreLastReadParagraph();
        LoadChatHistory(displayPath);
        ChatInput = "";
        DocumentLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised at the end of a file load, once path, content and pagination are all
    /// final. The WYSIWYG view repopulates from this rather than from LoadedFilePath's change
    /// notification, which fires before the new content is in place (and not at all when the
    /// same file is reopened).</summary>
    public event EventHandler? DocumentLoaded;

    /// <summary>There is something to close, and no AI reply is on its way to its chat.</summary>
    public bool CanCloseFile => !IsChatBusy && (LoadedFilePath != null || MarkdownText.Length > 0);

    /// <summary>Closes the document and empties the tab. The file on disk, its reading position and
    /// its chat history are kept, and "Back" can reopen it.</summary>
    public void CloseFile()
    {
        if (!CanCloseFile) return;
        if (IsSpeaking) StopSpeech();
        PushCurrentToHistory();
        PersistSessionState();

        _loadingFile = true; // emptying the text is not an edit
        // Path first, as in LoadFileCore: page 0 of the empty text must not be saved for the closed file.
        LoadedFilePath = null;
        _yamlFrontMatter = null;
        MarkdownText = "";
        _loadingFile = false;
        HasUnsavedChanges = false;
        _selectionStart = 0;
        _wysiwygRangeStart = -1;
        ChatMessages.Clear();
        ChatInput = "";
        SearchStatusText = "";
        StatusText = "Файлът е затворен.";
        GoBackCommand.NotifyCanExecuteChanged();
        DocumentLoaded?.Invoke(this, EventArgs.Empty); // empties the WYSIWYG editor
    }

    public void PersistSessionState()
    {
        _settingsService.Settings.LastPreviewFilePath = LoadedFilePath ?? "";
        SaveChatHistory();
        _settingsService.Save();
    }

    public void RequestRestoreScroll()
    {
        RestoreLastReadParagraph();
    }

    public bool TryGetSavedScrollY(out double y)
    {
        y = 0;
        var key = GetPreviewKey();
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (_settingsService.Settings.PreviewLastScrollOffsetByFile.TryGetValue(key, out var saved) && saved > 0)
        {
            y = saved;
            return true;
        }
        return false;
    }

    public void UpdatePreviewScrollY(double y)
    {
        if (double.IsNaN(y) || double.IsInfinity(y) || y < 0) return;
        _lastScrollRatio = y; // reuse field for in-session dirty tracking
        var key = GetPreviewKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.PreviewLastScrollOffsetByFile[key] = y;
    }

    public void UpdateLastReadParagraphFromScrollRatio(double ratio)
    {
        if (_paragraphSpans.Count == 0) return;
        var clamped = Math.Clamp(ratio, 0, 1);
        var idx = (int)Math.Round(clamped * (_paragraphSpans.Count - 1));
        SaveLastReadParagraph(idx);
    }

    private void RegisterRecentFile(string path)
    {
        _cacheService.UpsertPreviewFileHistory(Path.GetFullPath(path));
    }

    /// <summary>Navigates to a URL — local .md files are loaded in the viewer, web URLs open in the browser.</summary>
    public void NavigateTo(string url)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* ignore */ }
            return;
        }

        string resolved;
        if (Path.IsPathRooted(url))
        {
            resolved = url;
        }
        else if (!string.IsNullOrEmpty(LoadedFilePath))
        {
            var dir = Path.GetDirectoryName(LoadedFilePath)!;
            resolved = Path.GetFullPath(Path.Combine(dir, url));
        }
        else
        {
            resolved = Path.GetFullPath(url);
        }

        if (!File.Exists(resolved))
        {
            StatusText = $"File not found: {resolved}";
            return;
        }

        LoadFile(resolved);
    }

    private bool CanGoBack() => _navHistory.Count > 0;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        SaveChatHistory();
        var prevPath = _navHistory.Pop();
        // prevPath is only reusable when it's a real OS path (Desktop, and often Android). On
        // Browser (and unresolvable Android content URIs) it's just a display name we can't reopen.
        if (Path.IsPathRooted(prevPath) && File.Exists(prevPath))
        {
            LoadFileCore(File.ReadAllText(prevPath), prevPath, Path.GetFileName(prevPath));
            RegisterRecentFile(prevPath);
        }
        else
        {
            StatusText = $"Could not reopen {prevPath} on this platform.";
        }
        GoBackCommand.NotifyCanExecuteChanged();
    }

    private string GetSaveText() => string.IsNullOrWhiteSpace(_yamlFrontMatter)
        ? MarkdownText
        : _yamlFrontMatter.TrimEnd() + "\n\n" + MarkdownText;

    public void SaveToFile(string path)
    {
        File.WriteAllText(path, GetSaveText());
        LoadedFilePath = path;
        RegisterRecentFile(path);
        HasUnsavedChanges = false;
        StatusText = $"Saved {Path.GetFileName(path)}.";
    }

    public async Task SaveToFileAsync(IStorageFile file)
    {
        await file.WriteAllTextAsync(GetSaveText());
        var displayPath = file.GetDisplayPath();
        LoadedFilePath = displayPath;
        RegisterRecentFile(displayPath);
        HasUnsavedChanges = false;
        StatusText = $"Saved {file.Name}.";
    }

    /// <summary>Called from code-behind when the user moves the caret in the raw editor.</summary>
    public void SetSelectionStart(int charPos)
    {
        _selectionStart = charPos;
        SaveLastReadParagraph(GetParagraphIndexFromChar(charPos));
    }

    // ──────────────────────────────────────────────────────
    //  Commands
    // ──────────────────────────────────────────────────────

    [RelayCommand]
    private async Task ReadAllAsync()
    {
        // Read from the start of the current page
        var pageOffset = CurrentPage * Math.Max(1, ParagraphsPerPage);
        await SpeakFromIndexAsync(pageOffset);
    }

    [RelayCommand]
    private async Task ReadFromSelectionAsync()
    {
        // GetParagraphIndexFromChar already resolves an absolute paragraph
        // index against the full document, so no extra page offset is needed.
        var idx = GetParagraphIndexFromChar(_selectionStart);
        await SpeakFromIndexAsync(idx);
    }

    /// <summary>Starts reading from the paragraph containing the given text (matched by content,
    /// so it works with a selection made in the rendered preview, not just the raw editor).</summary>
    public async Task ReadFromTextAsync(string? selectedText)
    {
        var idx = FindParagraphIndexForText(selectedText) ?? GetParagraphIndexFromChar(_selectionStart);
        await SpeakFromIndexAsync(idx);
    }

    /// <summary>Reads a single chat message aloud (bound to the bubble's mini 🔊 button and
    /// its context menu). Uses ChatLanguage rather than ReadLanguage since chat replies aren't
    /// necessarily in the document's language.</summary>
    [RelayCommand]
    private async Task ReadChatMessageAsync(ChatMessage? message)
    {
        if (message is null) return;
        var text = StripMarkdown(message.Content);
        if (string.IsNullOrWhiteSpace(text)) return;

        var settings = _settingsService.Settings;
        if (SpeechService.GetConfigurationError(settings) is { } speechError)
        {
            StatusText = speechError;
            return;
        }

        IsSpeaking = true;
        IsSpeechPaused = false;
        _speechCts = new CancellationTokenSource();
        StatusText = "Reading message...";

        try
        {
            await _speechService.SpeakParagraphsAsync(
                [text], ChatLanguage,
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
    private void StopSpeech()
    {
        _speechCts?.Cancel();
        _speechService.Stop();
        IsSpeechPaused = false;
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

    private static readonly TimeSpan ReadTimerStep = TimeSpan.FromSeconds(10);

    [RelayCommand]
    private void IncreaseReadTimer() => AdjustReadTimer(ReadTimerStep);

    [RelayCommand]
    private void DecreaseReadTimer() => AdjustReadTimer(-ReadTimerStep);

    /// <summary>Adjusts the timer by <paramref name="delta"/>. While reading (including
    /// paused), this live-edits the running countdown; otherwise it edits the starting value.</summary>
    private void AdjustReadTimer(TimeSpan delta)
    {
        if (IsSpeaking)
        {
            var current = _readTimerRemaining ?? TimeSpan.Zero;
            var updated = current + delta;
            if (updated < TimeSpan.Zero) updated = TimeSpan.Zero;
            ReadTimerInput = FormatTimer(updated);

            if (updated <= TimeSpan.Zero)
            {
                _readTimerRemaining = updated;
                StopSpeech();
            }
            else if (_readTimerRemaining is null && _readTimerCts is not null)
            {
                // No countdown was running yet (e.g. reading started with no/invalid time
                // limit) — start one now so the new value actually takes effect.
                _ = RunReadTimerAsync(updated, _readTimerCts.Token);
            }
            else
            {
                _readTimerRemaining = updated;
            }
            return;
        }

        var baseTime = TryParseTimer(ReadTimerInput, out var parsed) ? parsed : TimeSpan.Zero;
        var next = baseTime + delta;
        if (next < TimeSpan.Zero) next = TimeSpan.Zero;
        ReadTimerInput = FormatTimer(next);
    }

    [RelayCommand]
    private void IncreaseFontSize()
    {
        if (PreviewFontSize < 40) PreviewFontSize += 2;
    }

    [RelayCommand]
    private void DecreaseFontSize()
    {
        if (PreviewFontSize > 8) PreviewFontSize -= 2;
    }

    [RelayCommand]
    private void SetDisplayMode(PreviewDisplayMode mode)
    {
        DisplayMode = mode;
    }

    // ──────────────────────────────────────────────────────
    //  Pagination commands
    // ──────────────────────────────────────────────────────

    [RelayCommand]
    private void NextPage()
    {
        if (CurrentPage < TotalPages - 1) CurrentPage++;
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (CurrentPage > 0) CurrentPage--;
    }

    [RelayCommand]
    private void FirstPage()
    {
        CurrentPage = 0;
    }

    [RelayCommand]
    private void LastPage()
    {
        if (TotalPages > 0) CurrentPage = TotalPages - 1;
    }

    // ──────────────────────────────────────────────────────
    //  Table of contents commands
    // ──────────────────────────────────────────────────────

    [RelayCommand]
    private void NavigateToHeading(TocItem? item)
    {
        if (item is null) return;

        if (IsRawEditorMode)
            DisplayMode = DefaultReadingMode;

        GoToParagraphPage(item.ParagraphIndex);
        HeadingNavRequest = new HeadingNavRequest(item.Level, item.Title, item.ParagraphIndex, ++_headingNavNonce);
    }

    /// <summary>Unlike TOC navigation this stays in the raw editor too — the view selects the
    /// mark's source text there.</summary>
    [RelayCommand]
    private void NavigateToMark(MarkItem? item)
    {
        if (item is null) return;
        if (!IsRawEditorMode)
            GoToParagraphPage(item.ParagraphIndex);
        MarkNavRequest = new MarkNavRequest(item, ++_headingNavNonce);
    }

    private void GoToParagraphPage(int paragraphIndex)
    {
        var perPage = Math.Max(1, ParagraphsPerPage);
        var targetPage = Math.Clamp(paragraphIndex / perPage, 0, Math.Max(0, TotalPages - 1));
        if (targetPage != CurrentPage)
            CurrentPage = targetPage;
    }

    // ──────────────────────────────────────────────────────
    //  Word list commands
    // ──────────────────────────────────────────────────────

    public async Task AddToWordListAsync(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        var trimmed = word.Trim();
        if (WordList.Any(w => string.Equals(w.Word, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = $"'{trimmed}' вече е в списъка.";
            return;
        }

        var entry = new WordListEntry
        {
            Word = trimmed,
            SourceFile = LoadedFilePath ?? "",
            AddedAt = DateTime.UtcNow
        };
        entry.Id = await _flashcardService.SaveWordEntryAsync(entry);
        WordList.Insert(0, entry);
        StatusText = $"'{trimmed}' добавено в списъка с думи.";
    }

    [RelayCommand]
    private async Task RemoveFromWordList(WordListEntry entry)
    {
        await _flashcardService.DeleteWordEntryAsync(entry.Id);
        WordList.Remove(entry);
    }


    [RelayCommand]
    private void ClearContext()
    {
        ChatInput = "";
    }

    [RelayCommand]
    private void ClearChat()
    {
        ChatMessages.Clear();
        SaveChatHistory();
    }

    [RelayCommand(CanExecute = nameof(CanSendChat))]
    private async Task SendChatAsync()
    {
        var userMessage = ChatInput.Trim();
        if (string.IsNullOrWhiteSpace(userMessage)) return;

        // Validate before clearing — preserves the user's text if not configured
        var settings = _settingsService.Settings;
        if (string.IsNullOrWhiteSpace(settings.ChatActiveApiKey) && settings.ChatProviderRequiresApiKey)
        {
            StatusText = "AI ключът не е конфигуриран. Отиди в Settings.";
            return;
        }

        ChatInput = "";
        await ExecuteChatActionAsync(userMessage);
    }

    private bool CanSendChat() => !IsChatBusy;

    // ──────────────────────────────────────────────────────
    //  AI Chat helpers
    // ──────────────────────────────────────────────────────

    /// <summary>
    /// Translates the given selected text using the currently chosen provider (AI chat, DeepL,
    /// Azure Translator, or Google Translate). Non-AI providers post the result into
    /// the chat panel as a user/assistant exchange, matching the AI translate flow's UX.
    /// </summary>
    internal async Task TranslateSelectionAsync(string text)
    {
        if (TranslationProviderMode == "С ИИ")
        {
            var extra = ChatInput.Trim();
            var prompt = string.IsNullOrEmpty(extra)
                ? $"Преведи на {ChatLanguage}:\n\n{text}"
                : $"Преведи на {ChatLanguage}:\n\n{text}\n\nДопълнителни инструкции: {extra}";
            await ExecuteChatActionAsync(prompt);
            return;
        }

        var settings = _settingsService.Settings;
        var provider = TranslationProviderMode;

        if (provider == "DeepL" && string.IsNullOrWhiteSpace(settings.DeepLApiKey))
        {
            StatusText = "DeepL API ключ не е зададен. Отиди в Settings.";
            return;
        }
        if (provider == "Azure" && string.IsNullOrWhiteSpace(settings.AzureTranslatorApiKey))
        {
            StatusText = "Azure Translator API ключ не е зададен. Отиди в Settings.";
            return;
        }

        ChatMessages.Add(new ChatMessage
        {
            Role = ChatRole.User,
            Content = $"Преведи ({provider}) на {ChatLanguage}:\n\n{text}"
        });
        ChatScrollRequest++;

        IsChatBusy = true;
        SendChatCommand.NotifyCanExecuteChanged();

        _chatCts?.Dispose();
        _chatCts = new CancellationTokenSource();

        try
        {
            var texts = new List<string> { text };
            var translations = provider switch
            {
                "DeepL" => await _translationService.TranslateDeepLBatchAsync(
                    texts, ChatLanguage, settings.DeepLApiKey, settings.DeepLFreeApi, ct: _chatCts.Token),
                "Azure" => await _translationService.TranslateAzureTranslatorBatchAsync(
                    texts, ChatLanguage, settings.AzureTranslatorApiKey, settings.AzureTranslatorEndpoint,
                    settings.AzureTranslatorRegion, ct: _chatCts.Token),
                "DeepLX" => await _translationService.TranslateDeepLXBatchAsync(
                    texts, ChatLanguage, settings.DeepLXEndpoint, settings.DeepLXToken, ct: _chatCts.Token),
                "Google" => await _translationService.TranslateGoogleFreeBatchAsync(
                    texts, ChatLanguage, ct: _chatCts.Token),
                _ => texts
            };

            var reply = translations.Count > 0 ? translations[0] : "";
            ChatMessages.Add(new ChatMessage { Role = ChatRole.Assistant, Content = reply });
            ChatScrollRequest++;
            SaveChatHistory();
        }
        catch (OperationCanceledException)
        {
            // Translation cancelled — do nothing
        }
        catch (Exception ex)
        {
            ChatMessages.Add(new ChatMessage
            {
                Role = ChatRole.Assistant,
                Content = $"⚠️ Грешка: {ex.Message}"
            });
            ChatScrollRequest++;
        }
        finally
        {
            IsChatBusy = false;
            SendChatCommand.NotifyCanExecuteChanged();
        }
    }

    internal async Task ExecuteChatActionAsync(string userMessage)
    {
        var settings = _settingsService.Settings;
        if (string.IsNullOrWhiteSpace(settings.ChatActiveApiKey) && settings.ChatProviderRequiresApiKey)
        {
            StatusText = "AI ключът за чат не е конфигуриран. Отиди в Settings → Chat AI.";
            return;
        }

        var userMsg = new ChatMessage { Role = ChatRole.User, Content = userMessage };
        ChatMessages.Add(userMsg);
        ChatScrollRequest++;

        IsChatBusy = true;
        SendChatCommand.NotifyCanExecuteChanged();

        _chatCts?.Dispose();
        _chatCts = new CancellationTokenSource();

        try
        {
            var systemPrompt = BuildSystemPrompt();
            // Pass history excluding the message we just added (it's the new userMessage)
            var history = ChatMessages.Take(ChatMessages.Count - 1).ToList();

            var reply = await _translationService.ChatWithHistoryAsync(
                systemPrompt, history, userMessage, settings, _chatCts.Token);

            ChatMessages.Add(new ChatMessage { Role = ChatRole.Assistant, Content = reply });
            ChatScrollRequest++;
            SaveChatHistory();
        }
        catch (OperationCanceledException)
        {
            // Chat cancelled — do nothing
        }
        catch (Exception ex)
        {
            ChatMessages.Add(new ChatMessage
            {
                Role = ChatRole.Assistant,
                Content = $"⚠️ Грешка: {ex.Message}"
            });
            ChatScrollRequest++;
        }
        finally
        {
            IsChatBusy = false;
            SendChatCommand.NotifyCanExecuteChanged();
        }
    }

    private string BuildSystemPrompt()
    {
        return "You are a helpful document assistant. " +
               "You assist with translation, explanation, summarization, and analysis of text. " +
               "Be concise and clear. Respond in the same language the user uses, unless explicitly asked to translate.";
    }

    private void SaveChatHistory()
    {
        var key = GetPreviewKey();
        _settingsService.SaveChatHistory(key, [.. ChatMessages]);
    }

    private void LoadChatHistory(string path)
    {
        ChatMessages.Clear();
        var key = string.IsNullOrEmpty(path) ? "unsaved" : path;
        var all = _settingsService.LoadAllChatHistory();
        if (all.TryGetValue(key, out var messages) && messages.Count > 0)
        {
            foreach (var msg in messages)
                ChatMessages.Add(msg);
            ChatScrollRequest++;
        }
    }

    // ──────────────────────────────────────────────────────
    //  Private helpers
    // ──────────────────────────────────────────────────────

    private void BuildPlainText()
    {
        var raw = MarkdownText.Replace("\r\n", "\n");

        // Split on blank lines (paragraph boundaries) — keep raw chunks for pagination
        var rawChunks = raw.Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();
        _rawParagraphs = rawChunks;

        // Build plain text spans (stripped markdown for TTS)
        var parts = rawChunks.Select(StripMarkdown)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        _paragraphSpans = [];
        var sb = new StringBuilder();
        foreach (var p in parts)
        {
            _paragraphSpans.Add((sb.Length, p));
            sb.AppendLine(p);
            sb.AppendLine();
        }
        PlainText = sb.ToString();

        RebuildToc();
        RebuildMarks();
    }

    private static readonly Regex HeadingLineRegex = new(@"^(#{1,6})\s+(.+?)\s*#*$");

    /// <summary>Scans the raw paragraphs for standalone heading lines (standard markdown: a
    /// heading is its own blank-line-separated paragraph) and builds the clickable TOC list.</summary>
    private void RebuildToc()
    {
        var items = new List<TocItem>();
        for (int i = 0; i < _rawParagraphs.Count; i++)
        {
            var firstLine = _rawParagraphs[i].Split('\n')[0].TrimEnd();
            var match = HeadingLineRegex.Match(firstLine);
            if (!match.Success) continue;

            var title = StripInlineMarkdown(match.Groups[2].Value.Trim());
            if (title.Length == 0) continue;

            items.Add(new TocItem(match.Groups[1].Value.Length, title, i));
        }

        TocItems = new ObservableCollection<TocItem>(items);
        OnPropertyChanged(nameof(HasToc));
        if (TocItems.Count == 0)
            ShowToc = false;
    }

    // Same pattern the WYSIWYG editor highlights (see WysiwygMarkdownEditorControl): a single-line
    // ==mark== followed by either a footnote reference [^label] (definition `[^label]: note`
    // under the paragraph) or an inline note ^[note].
    private static readonly Regex MarkRegex =
        new(@"==(?<text>[^=\n]+?)==(?:\^\[(?<note>[^\]\n]*)\]|\[\^(?<label>[^\]\s]+)\])?");

    private static readonly Regex FootnoteDefinitionRegex =
        new(@"^\[\^(?<label>[^\]\s]+)\]:[ \t]*(?<note>.*)$", RegexOptions.Multiline);

    private static readonly Regex NumericFootnoteLabelRegex = new(@"\[\^(\d+)\]");

    /// <summary>The next free numeric footnote label in the document, for a new mark's note.</summary>
    public string NextFootnoteLabel()
    {
        var max = NumericFootnoteLabelRegex.Matches(MarkdownText)
            .Select(m => int.TryParse(m.Groups[1].Value, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        return (max + 1).ToString();
    }

    private void RebuildMarks()
    {
        var hadMarks = Marks.Count > 0;
        var definitions = new Dictionary<string, string>();
        foreach (var para in _rawParagraphs)
            foreach (Match d in FootnoteDefinitionRegex.Matches(para))
                definitions.TryAdd(d.Groups["label"].Value, d.Groups["note"].Value.Trim());

        var items = new List<MarkItem>();
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < _rawParagraphs.Count; i++)
        {
            var para = _rawParagraphs[i];
            if (para.StartsWith("```") || para.StartsWith("~~~") || para.StartsWith("    ") || para.StartsWith('\t'))
                continue;

            foreach (Match m in MarkRegex.Matches(para))
            {
                var text = StripInlineMarkdown(m.Groups["text"].Value);
                if (text.Length == 0) continue;

                var source = $"=={m.Groups["text"].Value}==";
                var occurrence = seen.TryGetValue(source, out var n) ? n : 0;
                seen[source] = occurrence + 1;

                var note = m.Groups["note"].Success ? m.Groups["note"].Value.Trim()
                    : m.Groups["label"].Success ? definitions.GetValueOrDefault(m.Groups["label"].Value)
                    : null;
                items.Add(new MarkItem(text, source, note, i, occurrence));
            }
        }

        Marks = new ObservableCollection<MarkItem>(items);
        OnPropertyChanged(nameof(HasMarks));
        if (Marks.Count == 0)
            ShowMarks = false;
        else if (!hadMarks && !_loadingFile)
            ShowMarks = true; // the first mark just made — show the list it went into
    }

    private static string StripInlineMarkdown(string text)
    {
        text = Regex.Replace(text, @"\*{1,3}(.+?)\*{1,3}", "$1");
        text = Regex.Replace(text, @"_{1,3}(.+?)_{1,3}", "$1");
        text = Regex.Replace(text, @"`(.+?)`", "$1");
        text = Regex.Replace(text, @"\[(.+?)\]\([^)]*\)", "$1");
        return text.Trim();
    }

    private static readonly Regex FrontMatterRegex = new(@"\A---\s*\r?\n.*?\r?\n---[ \t]*\r?\n?", RegexOptions.Singleline);

    /// <summary>Pulls a leading YAML front matter block off the content, returning the body
    /// without it and whether its "toc" field is truthy (controls whether the TOC panel
    /// auto-opens for this file).</summary>
    private static (string? FrontMatter, string Body, bool Toc) ExtractFrontMatter(string content)
    {
        var match = FrontMatterRegex.Match(content);
        if (!match.Success) return (null, content, false);

        var frontMatter = match.Value.Trim();
        var body = content[match.Length..].TrimStart('\n', '\r');

        var toc = false;
        foreach (var line in frontMatter.Split('\n'))
        {
            var trimmed = line.Trim();
            var idx = trimmed.IndexOf(':');
            if (idx <= 0) continue;
            if (!trimmed[..idx].Trim().Equals("toc", StringComparison.OrdinalIgnoreCase)) continue;

            var value = trimmed[(idx + 1)..].Trim().Trim('"').ToLowerInvariant();
            toc = value is "true" or "1" or "yes";
        }
        return (frontMatter, body, toc);
    }

    private void RebuildPages()
    {
        if (_rawParagraphs.Count == 0)
        {
            TotalPages = 1;
            PageNumbers = [1];
            CurrentPage = 0;
            CurrentPageMarkdown = MarkdownText;
            OnPropertyChanged(nameof(PageIndicatorText));
            return;
        }

        var perPage = Math.Max(1, ParagraphsPerPage);
        TotalPages = (int)Math.Ceiling((double)_rawParagraphs.Count / perPage);
        PageNumbers = Enumerable.Range(1, TotalPages).ToList();

        // Restore saved page or clamp
        if (_loadingFile)
        {
            var key = GetPreviewKey();
            if (_settingsService.Settings.PreviewLastPageByFile.TryGetValue(key, out var savedPage))
                CurrentPage = Math.Clamp(savedPage, 0, TotalPages - 1);
            else
                CurrentPage = 0;
        }
        else
        {
            CurrentPage = Math.Clamp(CurrentPage, 0, TotalPages - 1);
        }

        RebuildCurrentPage();
        SelectedPageNumber = CurrentPage + 1;
        OnPropertyChanged(nameof(PageIndicatorText));
    }

    private void RebuildCurrentPage()
    {
        if (_rawParagraphs.Count == 0)
        {
            CurrentPageMarkdown = MarkdownText;
            return;
        }

        var perPage = Math.Max(1, ParagraphsPerPage);
        var startIdx = CurrentPage * perPage;
        var count = Math.Min(perPage, _rawParagraphs.Count - startIdx);
        if (startIdx >= _rawParagraphs.Count)
        {
            CurrentPageMarkdown = "";
            return;
        }

        CurrentPageMarkdown = string.Join("\n\n", _rawParagraphs.GetRange(startIdx, count));
    }

    private void SaveCurrentPageToSettings()
    {
        var key = GetPreviewKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.PreviewLastPageByFile[key] = CurrentPage;
    }

    /// <summary>Merges an edited page's markdown (as produced by the WYSIWYG editor, which only
    /// ever holds the current page's paragraphs — see <see cref="CurrentPageMarkdown"/>) back
    /// into the full document, replacing just the paragraph range <see cref="CurrentPage"/>
    /// covers. Setting <see cref="MarkdownText"/> re-derives <c>_rawParagraphs</c>/pagination
    /// from the merged result, so an edit that adds or removes paragraphs on the page correctly
    /// shifts later pages.</summary>
    public void ApplyWysiwygPageEdit(string editedPageMarkdown)
    {
        var editedParagraphs = editedPageMarkdown.Replace("\r\n", "\n")
            .Split(["\n\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (_rawParagraphs.Count == 0)
        {
            _wysiwygRangeStart = 0;
            _wysiwygRangeCount = editedParagraphs.Count;
            MarkdownText = editedPageMarkdown;
            return;
        }

        // Replace exactly the paragraphs the editor holds — NOT a fixed ParagraphsPerPage-sized
        // slice of the current page. Once an edit changes the page's paragraph count (e.g.
        // "Маркирай с бележка" adds a `[^n]: note` definition paragraph), re-pagination pushes the
        // page's last paragraph onto the next page, but the editor still shows it; replacing
        // only perPage paragraphs on the following edit would then leave that paragraph both in
        // the edited range and at the start of the next page — one more copy per edit.
        int startIdx, oldCount;
        if (_wysiwygRangeStart >= 0 && _wysiwygRangeStart + _wysiwygRangeCount <= _rawParagraphs.Count)
        {
            startIdx = _wysiwygRangeStart;
            oldCount = _wysiwygRangeCount;
        }
        else
        {
            var perPage = Math.Max(1, ParagraphsPerPage);
            startIdx = CurrentPage * perPage;
            if (startIdx >= _rawParagraphs.Count) return;
            oldCount = Math.Min(perPage, _rawParagraphs.Count - startIdx);
        }

        var merged = new List<string>(_rawParagraphs.Count - oldCount + editedParagraphs.Count);
        merged.AddRange(_rawParagraphs.Take(startIdx));
        merged.AddRange(editedParagraphs);
        merged.AddRange(_rawParagraphs.Skip(startIdx + oldCount));

        // The editor now holds exactly the edited paragraphs (same splitter as BuildPlainText,
        // so the count matches what _rawParagraphs will contain for this range).
        _wysiwygRangeStart = startIdx;
        _wysiwygRangeCount = editedParagraphs.Count;
        MarkdownText = string.Join("\n\n", merged);
    }

    // The _rawParagraphs range the WYSIWYG editor currently shows — set when a page is pushed
    // to it (GetWysiwygPageMarkdown) and kept in step by ApplyWysiwygPageEdit. Can differ from
    // the CurrentPage slice after edits that add or remove paragraphs; -1 = nothing pushed yet.
    private int _wysiwygRangeStart = -1;
    private int _wysiwygRangeCount;

    /// <summary>The current page's markdown for the WYSIWYG editor; also records which
    /// paragraph range the editor will hold, so later edits replace exactly that range.</summary>
    public string GetWysiwygPageMarkdown()
    {
        if (_rawParagraphs.Count == 0)
        {
            _wysiwygRangeStart = 0;
            _wysiwygRangeCount = 0;
            return MarkdownText;
        }

        var perPage = Math.Max(1, ParagraphsPerPage);
        var startIdx = CurrentPage * perPage;
        if (startIdx >= _rawParagraphs.Count)
        {
            _wysiwygRangeStart = -1;
            return "";
        }
        _wysiwygRangeStart = startIdx;
        _wysiwygRangeCount = Math.Min(perPage, _rawParagraphs.Count - startIdx);
        return string.Join("\n\n", _rawParagraphs.GetRange(startIdx, _wysiwygRangeCount));
    }

    /// <summary>The WYSIWYG content area's last known scroll position for the current file (CSS
    /// px, within the current page — see CurrentPage/CurrentPageMarkdown), or 0 if none saved.</summary>
    public double GetWysiwygScrollY()
    {
        var key = GetPreviewKey();
        if (!string.IsNullOrWhiteSpace(key) && _settingsService.Settings.WysiwygLastScrollOffsetByFile.TryGetValue(key, out var y))
            return y;
        return 0;
    }

    public void SaveWysiwygScrollY(double y)
    {
        if (double.IsNaN(y) || double.IsInfinity(y) || y < 0) return;
        var key = GetPreviewKey();
        if (!string.IsNullOrWhiteSpace(key))
            _settingsService.Settings.WysiwygLastScrollOffsetByFile[key] = y;
    }

    /// <summary>Finds the next (or, if <paramref name="backward"/>, previous) case-insensitive
    /// occurrence of <paramref name="query"/> in the full document, starting at
    /// <paramref name="fromIndex"/> and wrapping around. Pure/read-only — the view decides what
    /// to do with the match (select it, switch page, etc.) based on the active display mode.</summary>
    public (int Start, int Length)? FindInDocument(string query, int fromIndex, bool backward)
    {
        if (string.IsNullOrEmpty(query)) return null;
        var text = MarkdownText;
        if (string.IsNullOrEmpty(text)) return null;

        int idx;
        if (!backward)
        {
            var start = Math.Clamp(fromIndex, 0, text.Length);
            idx = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                idx = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var start = Math.Clamp(fromIndex - 1, -1, text.Length - 1);
            idx = start >= 0 ? text.LastIndexOf(query, start, StringComparison.OrdinalIgnoreCase) : -1;
            if (idx < 0)
                idx = text.LastIndexOf(query, text.Length - 1, StringComparison.OrdinalIgnoreCase);
        }
        return idx < 0 ? null : (idx, query.Length);
    }

    /// <summary>Maps a char offset in <see cref="MarkdownText"/> to the paginated page that
    /// contains it (see <see cref="CurrentPage"/>/<see cref="CurrentPageMarkdown"/>).</summary>
    public int GetPageIndexForCharIndex(int charIndex)
    {
        var paraIdx = GetParagraphIndexFromChar(charIndex);
        var perPage = Math.Max(1, ParagraphsPerPage);
        return Math.Clamp(paraIdx / perPage, 0, Math.Max(0, TotalPages - 1));
    }

    private static string StripMarkdown(string text)
    {
        // Remove heading markers (# Header)
        text = Regex.Replace(text, @"^#{1,6}\s+", "", RegexOptions.Multiline);
        // Remove **bold** and *italic* and ***both***
        text = Regex.Replace(text, @"\*{1,3}(.+?)\*{1,3}", "$1", RegexOptions.Singleline);
        // Remove __bold__ and _italic_
        text = Regex.Replace(text, @"_{1,3}(.+?)_{1,3}", "$1", RegexOptions.Singleline);
        // Remove inline code `code`
        text = Regex.Replace(text, @"`(.+?)`", "$1", RegexOptions.Singleline);
        // Remove links [text](url) → text
        text = Regex.Replace(text, @"\[(.+?)\]\([^)]*\)", "$1");
        // Remove images ![alt](url)
        text = Regex.Replace(text, @"!\[.*?\]\([^)]*\)", "");
        // Remove horizontal rules
        text = Regex.Replace(text, @"^[-*_]{3,}\s*$", "", RegexOptions.Multiline);
        // Remove unordered list markers
        text = Regex.Replace(text, @"^\s*[-*+]\s+", "", RegexOptions.Multiline);
        // Remove ordered list markers
        text = Regex.Replace(text, @"^\s*\d+\.\s+", "", RegexOptions.Multiline);
        // Remove blockquote markers
        text = Regex.Replace(text, @"^\s*>\s*", "", RegexOptions.Multiline);
        return text.Trim();
    }

    private int GetParagraphIndexFromChar(int rawCharPos)
    {
        if (_paragraphSpans.Count == 0) return 0;
        rawCharPos = Math.Clamp(rawCharPos, 0, MarkdownText.Length);
        // _paragraphSpans/_rawParagraphs were built from a \r\n-normalized copy of
        // MarkdownText (see BuildPlainText), so a char offset taken from the editor
        // (which is measured against the original, possibly-CRLF text) must be
        // re-measured against that same normalized text before comparing.
        var normalizedPos = MarkdownText[..rawCharPos].Replace("\r\n", "\n").Length;
        var raw = MarkdownText.Replace("\r\n", "\n");
        // Count double-newline paragraph boundaries before the cursor position
        int count = 0;
        int idx = 0;
        while (idx < normalizedPos)
        {
            int next = raw.IndexOf("\n\n", idx, StringComparison.Ordinal);
            if (next < 0 || next >= normalizedPos) break;
            count++;
            idx = next + 2;
        }
        return Math.Min(count, _paragraphSpans.Count - 1);
    }

    /// <summary>Finds the index of the paragraph whose text contains the start of
    /// <paramref name="selectedText"/>, or null if no confident match is found.</summary>
    private int? FindParagraphIndexForText(string? selectedText)
    {
        if (string.IsNullOrWhiteSpace(selectedText) || _paragraphSpans.Count == 0) return null;

        var normalizedSelection = NormalizeForMatch(StripMarkdown(selectedText));
        // Require a few characters so short/common words don't match the wrong paragraph.
        if (normalizedSelection.Length < 4) return null;

        var snippet = normalizedSelection.Length > 60 ? normalizedSelection[..60] : normalizedSelection;

        for (int i = 0; i < _paragraphSpans.Count; i++)
        {
            var normalizedParagraph = NormalizeForMatch(_paragraphSpans[i].text);
            if (normalizedParagraph.Contains(snippet, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return null;
    }

    private static string NormalizeForMatch(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private async Task SpeakFromIndexAsync(int startIdx)
    {
        SaveLastReadParagraph(startIdx);
        var settings = _settingsService.Settings;
        if (SpeechService.GetConfigurationError(settings) is { } speechError)
        {
            StatusText = speechError;
            return;
        }
        if (_paragraphSpans.Count == 0)
        {
            StatusText = "No text loaded. Open a file first.";
            return;
        }

        var texts = _paragraphSpans
            .Skip(startIdx)
            .Select(p => p.text)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

        if (texts.Count == 0) return;

        IsSpeaking = true;
        IsSpeechPaused = false;
        _speechCts = new CancellationTokenSource();
        StatusText = startIdx > 0
            ? $"Reading from paragraph {startIdx + 1} of {_paragraphSpans.Count}..."
            : $"Reading {texts.Count} paragraphs...";

        var originalTimerInput = ReadTimerInput;
        _readTimerCts = new CancellationTokenSource();
        if (TryParseTimer(originalTimerInput, out var timeLimit) && timeLimit > TimeSpan.Zero)
            _ = RunReadTimerAsync(timeLimit, _readTimerCts.Token);

        try
        {
            await _speechService.SpeakParagraphsAsync(
                texts, ReadLanguage,
                settings,
                _speechCts.Token);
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
            _readTimerCts?.Cancel();
            _readTimerCts?.Dispose();
            _readTimerCts = null;
            ReadTimerInput = originalTimerInput;
        }
    }

    /// <summary>Counts down <paramref name="duration"/> in one-second steps (frozen while
    /// paused), updating <see cref="ReadTimerInput"/> live, and stops reading at zero.
    /// The remaining time lives in <see cref="_readTimerRemaining"/> so IncreaseReadTimer/
    /// DecreaseReadTimer can adjust it mid-read (including while paused).</summary>
    private async Task RunReadTimerAsync(TimeSpan duration, CancellationToken token)
    {
        _readTimerRemaining = duration;
        try
        {
            while (_readTimerRemaining is { } remaining && remaining > TimeSpan.Zero)
            {
                await Task.Delay(1000, token);
                if (IsSpeechPaused) continue;
                remaining = (_readTimerRemaining ?? TimeSpan.Zero) - TimeSpan.FromSeconds(1);
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                _readTimerRemaining = remaining;
                ReadTimerInput = FormatTimer(remaining);
            }
            StopSpeech();
        }
        catch (OperationCanceledException)
        {
            // Reading already ended before the timer ran out.
        }
        finally
        {
            _readTimerRemaining = null;
        }
    }

    private static bool TryParseTimer(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var minutes) && minutes >= 0
            && int.TryParse(parts[1], out var seconds) && seconds is >= 0 and < 60)
        {
            duration = new TimeSpan(0, minutes, seconds);
            return true;
        }
        if (parts.Length == 1 && int.TryParse(parts[0], out var secondsOnly) && secondsOnly >= 0)
        {
            duration = TimeSpan.FromSeconds(secondsOnly);
            return true;
        }
        return false;
    }

    private static string FormatTimer(TimeSpan duration) => $"{(int)duration.TotalMinutes}:{duration.Seconds:D2}";

    public int GetRawCharIndexForParagraph(int paragraphIndex)
    {
        var raw = MarkdownText.Replace("\r\n", "\n");
        if (string.IsNullOrEmpty(raw) || paragraphIndex <= 0) return 0;
        int count = 0;
        int idx = 0;
        while (idx < raw.Length)
        {
            int next = raw.IndexOf("\n\n", idx, StringComparison.Ordinal);
            if (next < 0) break;
            count++;
            idx = next + 2;
            if (count >= paragraphIndex) return idx;
        }
        return raw.Length;
    }

    private string GetPreviewKey() => LoadedFilePath ?? "unsaved";

    private void SaveLastReadParagraph(int paragraphIndex)
    {
        if (_paragraphSpans.Count == 0) return;
        var key = GetPreviewKey();
        if (string.IsNullOrWhiteSpace(key)) return;
        var clamped = Math.Clamp(paragraphIndex, 0, _paragraphSpans.Count - 1);
        _settingsService.Settings.PreviewLastReadParagraphByFile[key] = clamped;
    }

    private void RestoreLastReadParagraph()
    {
        if (_paragraphSpans.Count == 0) return;
        var key = GetPreviewKey();
        if (string.IsNullOrWhiteSpace(key)) return;
        if (_settingsService.Settings.PreviewLastReadParagraphByFile.TryGetValue(key, out var idx))
            ScrollToParagraph = Math.Clamp(idx, 0, _paragraphSpans.Count - 1);
    }
}
