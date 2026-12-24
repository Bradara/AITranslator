using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AITrans.Models;

namespace AITrans.Services;

public class FlashcardService
{
    private readonly CacheService _cacheService;

    public FlashcardService(CacheService cacheService)
    {
        _cacheService = cacheService;
    }

    public Task<List<FlashCard>> GetAllCardsAsync() =>
        Task.FromResult(_cacheService.GetAllFlashCards());

    public Task<int> SaveCardAsync(FlashCard card) =>
        Task.FromResult(_cacheService.SaveFlashCard(card));

    public Task DeleteCardAsync(int id)
    {
        _cacheService.DeleteFlashCard(id);
        return Task.CompletedTask;
    }

    public Task UpdateStatsAsync(int id, bool correct)
    {
        _cacheService.UpdateFlashCardStats(id, correct);
        return Task.CompletedTask;
    }

    public Task UpdateCardAsync(FlashCard card)
    {
        _cacheService.UpdateFlashCard(card);
        return Task.CompletedTask;
    }

    public Task UpdateRatingAsync(int id, CardRating rating)
    {
        _cacheService.UpdateFlashCardRating(id, rating);
        return Task.CompletedTask;
    }

    /// <summary>Assigns one category to several cards.</summary>
    public Task SetCategoryAsync(IEnumerable<FlashCard> cards, string category)
    {
        var list = cards.ToList();
        _cacheService.UpdateFlashCardsCategory(list.Select(c => c.Id), category);
        foreach (var card in list)
            card.Category = category;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Imports a semicolon-delimited CSV file with the columns front;back;usage;category
    /// (the last ones may be missing). Quoted fields (RFC 4180) may span several lines.
    /// Skips the header row if the first cell equals "front" (case-insensitive).
    /// The file is parsed completely before the first card is saved.
    /// </summary>
    public async Task<List<FlashCard>> ImportFromCsvAsync(string filePath)
    {
        var records = CsvParser.Parse(await File.ReadAllTextAsync(filePath, Encoding.UTF8), ';');
        var known = _cacheService.GetAllFlashCards();
        var result = new List<FlashCard>();
        bool firstRecord = true;

        foreach (var parts in records)
        {
            string Cell(int i) => i < parts.Length ? parts[i].Trim() : "";

            var front = Cell(0);
            if (parts.Length == 1 && front.Length == 0) continue; // blank line

            if (firstRecord)
            {
                firstRecord = false;
                if (string.Equals(front, "front", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            if (string.IsNullOrEmpty(front)) continue;

            var card = new FlashCard
            {
                FrontText = front,
                BackText  = Cell(1),
                UsageText = Cell(2),
                Category  = CardCategories.Normalize(Cell(3), known),
                CreatedAt = DateTime.UtcNow
            };

            card.Id = _cacheService.SaveFlashCard(card);
            known.Add(card);
            result.Add(card);
        }

        return result;
    }

    /// <summary>
    /// Uses the configured AI provider to fill in the back (translation) and
    /// usage (examples / thesaurus) sides for a given front-side word/phrase.
    /// Returns (backText, usageText).
    /// </summary>
    public async Task<(string Back, string Usage)> GenerateAiSidesAsync(
        string frontText,
        TranslationService translationService,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var systemPrompt =
            "You are a language learning assistant. " +
            "Given a foreign word or phrase, respond ONLY with a JSON object (no markdown, no extra text) " +
            "in this exact format: {\"translation\": \"...\", \"usage\": \"...\"}\n" +
            "- 'translation': the top 3 most common Bulgarian meanings/translations of the word, " +
            "numbered and separated by newlines, e.g. '1. значение едно\\n2. значение две\\n3. значение три'. " +

            "- 'usage': 2-3 example sentences IN THE ORIGINAL FOREIGN LANGUAGE showing how the word is used, " +
            "plus 2-3 synonyms / thesaurus entries IN THE ORIGINAL FOREIGN LANGUAGE. " +
            "Do NOT translate the usage text to Bulgarian.";

        var response = await translationService.CallChatAiAsync(
            systemPrompt, frontText, settings, ct);

        return ParseAiResponse(response);
    }

    // ─── Word List ────────────────────────────────────────────────────────────

    public Task<List<WordListEntry>> GetWordListAsync() =>
        Task.FromResult(_cacheService.GetAllWordListEntries());

    public Task<int> SaveWordEntryAsync(WordListEntry entry) =>
        Task.FromResult(_cacheService.SaveWordListEntry(entry));

    public Task UpdateWordEntryAsync(int id, string word)
    {
        _cacheService.UpdateWordListEntry(id, word);
        return Task.CompletedTask;
    }

    public Task DeleteWordEntryAsync(int id)
    {
        _cacheService.DeleteWordListEntry(id);
        return Task.CompletedTask;
    }

    public Task ClearWordListAsync()
    {
        _cacheService.ClearWordList();
        return Task.CompletedTask;
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static (string Back, string Usage) ParseAiResponse(string json)
    {
        // Strip markdown code fences if the model wrapped the JSON
        var cleaned = json.Trim();
        if (cleaned.StartsWith("```"))
        {
            var start = cleaned.IndexOf('\n');
            var end   = cleaned.LastIndexOf("```");
            if (start >= 0 && end > start)
                cleaned = cleaned[(start + 1)..end].Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            var root  = doc.RootElement;
            var back  = root.TryGetProperty("translation", out var t) ? t.GetString() ?? "" : "";
            var usage = root.TryGetProperty("usage",       out var u) ? u.GetString() ?? "" : "";
            return (back, usage);
        }
        catch
        {
            // Fallback: return the raw text as the back side
            return (cleaned, "");
        }
    }

    /// <summary>
    /// Exports all provided cards to a semicolon-delimited CSV file with a header row.
    /// Fields that contain semicolons, double-quotes, or newlines are RFC-4180 quoted.
    /// </summary>
    public async Task ExportToCsvAsync(string filePath, IEnumerable<FlashCard> cards)
    {
        var sb = new StringBuilder();
        sb.AppendLine("front;back;usage;category");

        foreach (var card in cards)
        {
            sb.Append(QuoteCsvField(card.FrontText, ';'));
            sb.Append(';');
            sb.Append(QuoteCsvField(card.BackText, ';'));
            sb.Append(';');
            sb.Append(QuoteCsvField(card.UsageText, ';'));
            sb.Append(';');
            sb.AppendLine(QuoteCsvField(card.Category, ';'));
        }

        await File.WriteAllTextAsync(filePath, sb.ToString(), Encoding.UTF8);
    }

    /// <summary>Wraps a field in double-quotes if it contains the delimiter, quotes, or newlines.</summary>
    private static string QuoteCsvField(string field, char delimiter)
    {
        if (field.Contains(delimiter) || field.Contains('"') || field.Contains('\n') || field.Contains('\r'))
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        return field;
    }
}
