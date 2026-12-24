using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AITrans.Models;

namespace AITrans.Services;

/// <summary>The models returned by the Gemini API, marked as free or paid.</summary>
/// <param name="PricingLoaded">False when the pricing page could not be read and the
/// free/paid marks come from previously known data.</param>
public sealed record GeminiFetchResult(List<GeminiModelInfo> Models, bool PricingLoaded);

/// <summary>
/// Parsing for the Gemini model list. The models.list API has no pricing or free-tier field, so
/// the free/paid mark is read from the markdown version of the official pricing page.
/// </summary>
public static partial class GeminiModelCatalog
{
    public const string PricingUrl = "https://ai.google.dev/gemini-api/docs/pricing.md.txt";

    /// <summary>Offered until the live list is fetched. State of the pricing page on 2026-12-24.</summary>
    public static List<GeminiModelInfo> Defaults =>
    [
        new("gemini-3.8-flash", true),
        new("gemini-3.6-flash", true),
        new("gemini-3.5-flash-lite", true),
        new("gemini-3.1-flash-lite", true),
        new("gemini-4-hydrogen", true),
        new("gemini-helium", true),
        new("gemini-4-carbon", false),
        new("gemini-4-neon", false),
        new("gemini-3.1-pro-preview", false),
    ];

    // generateContent is also reported by models that don't return plain text
    // or that need a special request (speech, images, robotics, agents...).
    private static readonly string[] _nonTextMarkers =
    [
        "tts", "image", "banana", "live", "audio", "transcribe", "embedding", "robotics",
        "computer-use", "customtools", "omni", "veo", "lyria", "genie", "decision", "deep-research",
    ];

    /// <summary>Reads one page of models.list; adds the text models to <paramref name="target"/>.</summary>
    /// <returns>The token of the next page, or null when this is the last one.</returns>
    public static string? ParseModelsPage(string json, ISet<string> target)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("models", out var models))
        {
            foreach (var item in models.EnumerateArray())
            {
                var id = item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "";
                if (id.StartsWith("models/", StringComparison.Ordinal))
                    id = id["models/".Length..];

                var generatesContent = item.TryGetProperty("supportedGenerationMethods", out var methods)
                    && methods.EnumerateArray().Any(m => m.GetString() == "generateContent");

                if (id.Length > 0 && generatesContent
                    && !_nonTextMarkers.Any(m => id.Contains(m, StringComparison.OrdinalIgnoreCase)))
                    target.Add(id);
            }
        }

        return doc.RootElement.TryGetProperty("nextPageToken", out var token)
            && token.GetString() is { Length: > 0 } next ? next : null;
    }

    /// <summary>
    /// Reads the pricing page into "model id → free tier". A model is free when both its input and
    /// its output are free of charge in the first (Standard) table of its section.
    /// Keys ending in '*' are prefixes: the Gemma section names a family, not model ids.
    /// </summary>
    public static Dictionary<string, bool> ParsePricing(string markdown)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var section in SectionStart().Split(markdown).Skip(1))
        {
            var input = InputPrice().Match(section);
            var output = OutputPrice().Match(section);
            if (!input.Success || !output.Success) continue;

            var free = IsFreeOfCharge(input) && IsFreeOfCharge(output);

            var tableStart = section.IndexOf("<table", StringComparison.Ordinal);
            var intro = tableStart >= 0 ? section[..tableStart] : section;
            foreach (Match id in ModelId().Matches(intro))
                result.TryAdd(id.Groups[1].Value, free);

            var gemma = GemmaAnchor().Match(intro);
            if (gemma.Success)
                result.TryAdd(gemma.Groups[1].Value + "-*", free);
        }

        return result;
    }

    /// <summary>Marks each model and sorts the list: free, then unknown, then paid;
    /// Gemini before Gemma, higher version numbers first.</summary>
    public static List<GeminiModelInfo> Combine(
        IEnumerable<string> ids, IReadOnlyDictionary<string, bool> pricing) =>
        ids.Select(id => new GeminiModelInfo(id, LookUp(id, pricing)))
            .OrderBy(m => m.IsFree switch { true => 0, null => 1, false => 2 })
            .ThenBy(m => m.Id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool? LookUp(string id, IReadOnlyDictionary<string, bool> pricing)
    {
        if (pricing.TryGetValue(id, out var free)) return free;

        // "gemini-x-001" is a pinned version of "gemini-x"
        var stable = PinnedVersion().Replace(id, "");
        if (stable != id && pricing.TryGetValue(stable, out free)) return free;

        foreach (var (key, value) in pricing)
            if (key.EndsWith('*') && id.StartsWith(key[..^1], StringComparison.OrdinalIgnoreCase))
                return value;

        return null;
    }

    private static bool IsFreeOfCharge(Match price) =>
        price.Groups[1].Value.Trim().StartsWith("Free of charge", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^## ", RegexOptions.Multiline)]
    private static partial Regex SectionStart();

    // The cell right after the row title is the "Free Tier" column.
    [GeneratedRegex(@"Input price[^<]*</t[hd]>\s*<t[hd][^>]*>([^<]*)")]
    private static partial Regex InputPrice();

    [GeneratedRegex(@"Output price[^<]*</t[hd]>\s*<t[hd][^>]*>([^<]*)")]
    private static partial Regex OutputPrice();

    [GeneratedRegex(@"\[`([A-Za-z0-9.\-]+)`\]")]
    private static partial Regex ModelId();

    [GeneratedRegex(@"\{#(gemma-[0-9a-z.]+)\}")]
    private static partial Regex GemmaAnchor();

    [GeneratedRegex(@"-\d{3}$")]
    private static partial Regex PinnedVersion();
}
