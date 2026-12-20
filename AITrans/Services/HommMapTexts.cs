using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using AITrans.Models;

namespace AITrans.Services;

/// <summary>
/// Heroes of Might and Magic III map texts exported by https://homm-hub.com/translate: a flat JSON
/// object "key" → "text" (e.g. "general.description", "object_data[50].hero_data.name"). The keys must
/// come back unchanged, highlight tags such as {c} / {~c} / {red} and line breaks must be preserved,
/// and the game shows the text in Windows-1251.
/// </summary>
public static partial class HommMapTexts
{
    public static bool IsMapTextsFile(string pathOrName) =>
        pathOrName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    public static List<SrtEntry> ParseContent(string rawContent)
    {
        using var doc = JsonDocument.Parse(rawContent.TrimStart('\uFEFF'), new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new FormatException("Очаква се JSON обект \"ключ\": \"текст\" (файл от homm-hub.com/translate).");

        var entries = new List<SrtEntry>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                throw new FormatException($"Стойността на \"{prop.Name}\" не е текст. Поддържат се само плоски файлове от homm-hub.com/translate.");
            entries.Add(SrtEntry.ForMapText(entries.Count + 1, prop.Name, prop.Value.GetString() ?? ""));
        }
        return entries;
    }

    /// <summary>Same keys in the same order; the translation where there is one, else the original.</summary>
    public static string BuildContent(IEnumerable<SrtEntry> entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            // Keep Cyrillic readable instead of \uXXXX escapes.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            foreach (var e in entries)
                writer.WriteString(e.MapKey, string.IsNullOrEmpty(e.TranslatedText) ? e.OriginalText : e.TranslatedText);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>Hero, town and other proper names: transliterated from the glossary, never sent to AI.</summary>
    public static bool IsNameKey(string key) =>
        key.EndsWith(".name", StringComparison.Ordinal);

    // {c}, {~c}, {red}, {Iron Bank}… The game colors the enclosed text.
    [GeneratedRegex(@"\{[^{}\r\n]*\}")]
    private static partial Regex TagRegex();

    // Translators sometimes put spaces inside the marker: "⟦ 0 ⟧".
    [GeneratedRegex(@"⟦\s*(\d+)\s*⟧")]
    private static partial Regex PlaceholderRegex();

    /// <summary>Replaces highlight tags with ⟦n⟧ markers so a translator can't translate or drop them.</summary>
    public static string ProtectTags(string text, out List<string> tags)
    {
        var found = new List<string>();
        var result = TagRegex().Replace(text, m =>
        {
            found.Add(m.Value);
            return $"⟦{found.Count - 1}⟧";
        });
        tags = found;
        return result;
    }

    public static string RestoreTags(string text, IReadOnlyList<string> tags) =>
        PlaceholderRegex().Replace(text, m =>
            int.TryParse(m.Groups[1].Value, out var i) && i < tags.Count ? tags[i] : m.Value);

    /// <summary>True when the translation keeps the same highlight tags and line breaks as the original.</summary>
    public static bool FormattingMatches(string original, string translation)
    {
        static IEnumerable<string> Tags(string s) => TagRegex().Matches(s).Select(m => m.Value).Order(StringComparer.Ordinal);
        static int Breaks(string s) => s.Count(c => c == '\n');
        return Tags(original).SequenceEqual(Tags(translation)) && Breaks(original) == Breaks(translation);
    }

    // Characters outside Windows-1251 that translators produce, with what the game can show instead.
    private static readonly Dictionary<char, string> Cp1251Replacements = new()
    {
        ['ѝ'] = "й", ['Ѝ'] = "Й",           // Bulgarian "ѝ" has no cp1251 code
        ['\u00A0'] = " ", ['\u2009'] = " ", ['\u202F'] = " ", // the game font may lack special spaces
        ['‐'] = "-", ['‑'] = "-", ['−'] = "-",
        ['‚'] = ",", ['′'] = "'", ['″'] = "\"",
        ['⟦'] = "[", ['⟧'] = "]",
    };

    /// <summary>
    /// Makes the text representable in Windows-1251 (the game's codepage): known look-alikes are
    /// replaced, anything else unrepresentable becomes '?' and is reported in <paramref name="unknown"/>.
    /// </summary>
    public static string SanitizeForCp1251(string text, ISet<string> unknown)
    {
        var sb = new StringBuilder(text.Length);
        // By Unicode scalar, so an emoji (a surrogate pair) becomes one '?', not two.
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.IsBmp && Cp1251Replacements.TryGetValue((char)rune.Value, out var r)) sb.Append(r);
            else if (rune.IsBmp && IsCp1251((char)rune.Value)) sb.Append((char)rune.Value);
            else { sb.Append('?'); unknown.Add(rune.ToString()); }
        }
        return sb.ToString();
    }

    // Windows-1251 printable repertoire: ASCII, Cyrillic А–я, Ё/ё and the other Cyrillic letters of the
    // codepage, plus its punctuation (no CodePagesEncodingProvider needed, so this works on every platform).
    private const string Cp1251Extras =
        "ЂЃѓЉЊЌЋЏђљњќћџЎўЈҐЁЄЇІіґёєјЅѕї" +
        "‚„…†‡€‰‹›‘’“”•–—™«»©®°±µ¶·§¤¦¬№\u00A0\u00AD";

    private static bool IsCp1251(char c) =>
        c is '\n' or '\r' or '\t'
        || (c >= ' ' && c <= '~')
        || (c >= 'А' && c <= 'я')
        || Cp1251Extras.IndexOf(c) >= 0;
}
