using System;
using System.Collections.Generic;
using System.Text;

namespace AITrans.Services;

/// <summary>
/// Carries edits made to single paragraphs back into the text they were split from. Everything around
/// them (rulers, short lines and spacing that the split drops) stays as it was.
/// </summary>
public static class ParagraphEditMerger
{
    /// <summary>
    /// <paramref name="chunks"/> are all pieces of <paramref name="text"/> in order: Raw is the exact
    /// source, Clean is how it is shown as a paragraph ("" when it is not shown). <paramref name="rows"/>
    /// give each paragraph's text as it stands in <paramref name="text"/> and as it is now. A row that is
    /// not in the text yet (empty Before) is added after the row above it. Lines must end in \n.
    /// <paramref name="missed"/> counts edits whose old text is no longer there to be replaced.
    /// </summary>
    public static string Merge(string text, IReadOnlyList<(string Raw, string Clean)> chunks,
        IReadOnlyList<(string Before, string After)> rows, out int missed)
    {
        var starts = new int[chunks.Count];
        for (int i = 0, from = 0; i < chunks.Count; i++)
        {
            starts[i] = text.IndexOf(chunks[i].Raw, from, StringComparison.Ordinal);
            from = starts[i] + chunks[i].Raw.Length;
        }

        missed = 0;
        var result = new StringBuilder();
        var copied = 0;  // text up to here is already in the result
        var rowEnd = 0;  // where the last located row ends in the text
        var next = 0;    // first chunk not passed yet

        foreach (var (before, after) in rows)
        {
            if (before.Length == 0)
            {
                if (after.Length == 0) continue;
                result.Append(text, copied, rowEnd - copied);
                copied = rowEnd;
                result.Append(result.Length == 0 ? after + "\n\n" : "\n\n" + after);
                continue;
            }

            int start = -1, length = 0;
            for (int i = next; i < chunks.Count; i++)
            {
                if (chunks[i].Clean != before && chunks[i].Raw != before) continue;
                (start, length, next) = (starts[i], chunks[i].Raw.Length, i + 1);
                break;
            }
            // An earlier edit may have put a blank line into the row, so it is several chunks by now.
            if (start < 0 && before.Contains("\n\n"))
            {
                start = text.IndexOf(before, rowEnd, StringComparison.Ordinal);
                length = before.Length;
                while (start >= 0 && next < chunks.Count && starts[next] < start + length) next++;
            }

            if (start < 0)
            {
                if (before != after) missed++;
                continue;
            }

            rowEnd = start + length;
            if (before == after) continue;
            result.Append(text, copied, start - copied).Append(after);
            copied = rowEnd;
        }

        return result.Append(text, copied, text.Length - copied).ToString();
    }
}
