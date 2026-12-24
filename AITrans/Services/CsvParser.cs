using System;
using System.Collections.Generic;
using System.Text;

namespace AITrans.Services;

/// <summary>RFC-4180-style reader that parses a whole document, so quoted fields may span several lines.</summary>
public static class CsvParser
{
    /// <summary>
    /// Splits <paramref name="text"/> into records. A quote opens a quoted field only at the start of the
    /// field; anywhere else it is an ordinary character.
    /// </summary>
    /// <exception cref="FormatException">A quoted field is never closed.</exception>
    public static List<string[]> Parse(string text, char delimiter)
    {
        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool wasQuoted = false;
        int line = 1, quoteLine = 0;

        void EndField()
        {
            fields.Add(field.ToString());
            field.Clear();
            wasQuoted = false;
        }

        void EndRecord()
        {
            EndField();
            records.Add([.. fields]);
            fields.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
                line++;

            if (inQuotes)
            {
                if (c != '"')
                    field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                    inQuotes = false;
            }
            else if (c == '"' && !wasQuoted && string.IsNullOrWhiteSpace(field.ToString()))
            {
                field.Clear();
                inQuotes = wasQuoted = true;
                quoteLine = line;
            }
            else if (c == delimiter)
                EndField();
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                    line++;
                }
                EndRecord();
            }
            else
                field.Append(c);
        }

        if (inQuotes)
            throw new FormatException($"Незатворена кавичка — започва на ред {quoteLine}.");
        if (field.Length > 0 || fields.Count > 0 || wasQuoted)
            EndRecord();

        return records;
    }
}
