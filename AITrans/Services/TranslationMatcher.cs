using System;
using System.Collections.Generic;
using System.Linq;
using AITrans.Models;

namespace AITrans.Services;

/// <summary>
/// Puts a previously saved translation back into the Translation column next to an already loaded
/// original. A saved file holds the original text wherever there was no translation, so a text
/// equal to its original counts as "not translated" and the cell is left empty.
/// </summary>
public static class TranslationMatcher
{
    /// <summary>
    /// Pairs subtitle rows by time code and map-text rows by JSON key. Subtitle rows left without a pair
    /// are matched by position, but only when both files have the same number of rows (re-timed subtitles).
    /// Returns the translated text per original row, or null where nothing matched.
    /// </summary>
    public static string?[] MatchEntries(IReadOnlyList<SrtEntry> originals, IReadOnlyList<SrtEntry> saved)
    {
        // A queue per time code: several rows may share one (e.g. manually inserted rows).
        var byTime = new Dictionary<string, Queue<int>>();
        for (int i = 0; i < saved.Count; i++)
        {
            if (!byTime.TryGetValue(saved[i].TimeCode, out var queue))
                byTime[saved[i].TimeCode] = queue = new Queue<int>();
            queue.Enqueue(i);
        }

        var result = new string?[originals.Count];
        var used = new bool[saved.Count];
        for (int i = 0; i < originals.Count; i++)
        {
            if (!byTime.TryGetValue(originals[i].TimeCode, out var queue) || !queue.TryDequeue(out var j)) continue;
            result[i] = saved[j].OriginalText;
            used[j] = true;
        }

        if (originals.Count == saved.Count && originals.Count > 0 && !originals[0].IsMapText)
        {
            for (int i = 0; i < originals.Count; i++)
            {
                if (result[i] == null && !used[i])
                    result[i] = saved[i].OriginalText;
            }
        }
        return result;
    }

    /// <summary>
    /// Markdown paragraphs carry no key, so they are paired by position. <paramref name="candidates"/> are
    /// alternative ways to split the saved file; the first one whose paragraph count fits wins. Rows with an
    /// empty original may be missing from the file, so the count may also fit without them.
    /// Returns the target row indices and the paragraphs; their counts differ when nothing fits exactly.
    /// </summary>
    public static (List<int> Rows, List<string> Parts) MatchParagraphs(
        IReadOnlyList<string> originals, IReadOnlyList<List<string>> candidates)
    {
        var allRows = Enumerable.Range(0, originals.Count).ToList();
        var nonEmptyRows = allRows.Where(i => !string.IsNullOrWhiteSpace(originals[i])).ToList();

        foreach (var parts in candidates)
        {
            if (parts.Count == allRows.Count) return (allRows, parts);
            if (parts.Count == nonEmptyRows.Count) return (nonEmptyRows, parts);
        }
        return (allRows, candidates[0]);
    }

    public static bool SameText(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string s) => s.Replace("\r", "").Trim();
}
