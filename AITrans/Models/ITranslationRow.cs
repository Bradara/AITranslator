namespace AITrans.Models;

/// <summary>A grid row with an original and its translation, as the shared search works on it.</summary>
public interface ITranslationRow
{
    string OriginalText { get; }
    string TranslatedText { get; set; }
    bool IsSearchMatch { get; set; }
    bool IsCurrentSearchMatch { get; set; }
}
