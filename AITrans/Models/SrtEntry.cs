using CommunityToolkit.Mvvm.ComponentModel;

namespace AITrans.Models;

public partial class SrtEntry : ObservableObject, ITranslationRow
{
    // Zero-width space appended to display text to work around Avalonia TextWrapping crash:
    // "Cannot split: requested length N consumes entire run."
    private const string Zwsp = "​";

    private int _index;
    public int Index
    {
        get => _index;
        set => SetProperty(ref _index, value);
    }
    public string StartTime { get; set; } = "";
    public string EndTime { get; set; } = "";

    private string _originalText = "";
    public string OriginalText
    {
        get => _originalText;
        set
        {
            if (SetProperty(ref _originalText, value))
                OnPropertyChanged(nameof(DisplayOriginalText));
        }
    }

    [ObservableProperty]
    private string _translatedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowHighlight))]
    private bool _isSearchMatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowHighlight))]
    private bool _isCurrentSearchMatch;

    /// <summary>Row background reflecting search-match state, bound by the DataGrid row style.</summary>
    public string RowHighlight => IsCurrentSearchMatch ? "#803DDC97" : IsSearchMatch ? "#40FFD54F" : "Transparent";

    public string TimeCode => IsMapText ? StartTime : $"{StartTime} --> {EndTime}";

    // HoMM3 map texts (homm-hub.com JSON) reuse this row type: the JSON key is kept in StartTime and
    // EndTime carries a marker. The subtitle cache and its CSV export store both columns as they are,
    // so map-text sessions round-trip through them without a schema change.
    public const string MapTextMarker = "#homm3-key";

    /// <summary>True for a row of a HoMM3 map-texts JSON file rather than an SRT subtitle.</summary>
    public bool IsMapText => EndTime == MapTextMarker;

    /// <summary>The JSON key of a map-text row ("object_data[50].hero_data.name").</summary>
    public string MapKey => StartTime;

    public static SrtEntry ForMapText(int index, string key, string text) => new()
    {
        Index = index,
        StartTime = key,
        EndTime = MapTextMarker,
        OriginalText = text,
    };

    /// <summary>Safe-for-display version of OriginalText (appends zero-width space).</summary>
    public string DisplayOriginalText => string.IsNullOrEmpty(OriginalText) ? "" : OriginalText + Zwsp;

    /// <summary>Safe-for-display version of TranslatedText (appends zero-width space).</summary>
    public string DisplayTranslatedText => string.IsNullOrEmpty(TranslatedText) ? "" : TranslatedText + Zwsp;

    partial void OnTranslatedTextChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayTranslatedText));
    }
}
