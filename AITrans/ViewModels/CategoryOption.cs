using System.Collections.Generic;
using System.Linq;
using AITrans.Models;
using AITrans.Services;

namespace AITrans.ViewModels;

/// <summary>An entry in the category filter: null = all cards, "" = cards without a category.</summary>
public record CategoryOption(string? Value, string DisplayName)
{
    public static readonly CategoryOption All = new(null, "Всички категории");
    public static readonly CategoryOption None = new("", "Без категория");

    /// <summary>The filter entries for these cards; "Без категория" only when it would tell cards apart.</summary>
    public static List<CategoryOption> Build(IReadOnlyCollection<FlashCard> cards)
    {
        var names = CardCategories.Names(cards);
        List<CategoryOption> options = [All, .. names.Select(n => new CategoryOption(n, n))];
        if (names.Count > 0 && cards.Any(c => c.Category.Length == 0))
            options.Add(None);
        return options;
    }

    /// <summary>The entry with the given value, or <see cref="All"/> when it no longer exists.</summary>
    public static CategoryOption Find(IEnumerable<CategoryOption> options, string? value) =>
        value == null ? All : options.FirstOrDefault(o => o.Value != null && CardCategories.Same(o.Value, value)) ?? All;

    public IEnumerable<FlashCard> Filter(IEnumerable<FlashCard> cards) =>
        Value == null ? cards : cards.Where(c => CardCategories.Same(c.Category, Value));

    public override string ToString() => DisplayName;
}
