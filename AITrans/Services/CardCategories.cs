using System;
using System.Collections.Generic;
using System.Linq;
using AITrans.Models;

namespace AITrans.Services;

/// <summary>Helpers for the free-text flashcard categories. Names are compared case-insensitively.</summary>
public static class CardCategories
{
    /// <summary>All categories in use, sorted, without the empty one.</summary>
    public static List<string> Names(IEnumerable<FlashCard> cards) =>
        cards.Select(c => c.Category)
             .Where(n => n.Length > 0)
             .Distinct(StringComparer.OrdinalIgnoreCase)
             .Order(StringComparer.CurrentCultureIgnoreCase)
             .ToList();

    /// <summary>
    /// Trims a typed category and reuses the spelling already in use by other cards, so "глаголи"
    /// doesn't become a second category next to "Глаголи".
    /// </summary>
    public static string Normalize(string? category, IEnumerable<FlashCard> cards, FlashCard? except = null)
    {
        var name = (category ?? "").Trim();
        if (name.Length == 0) return "";
        return cards.FirstOrDefault(c => !ReferenceEquals(c, except) && Same(c.Category, name))?.Category ?? name;
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
