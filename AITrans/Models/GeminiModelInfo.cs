using System.Text.Json.Serialization;

namespace AITrans.Models;

/// <summary>A Gemini text model and whether the Gemini API free tier covers it.</summary>
/// <param name="Id">Model id as used in the API URL, e.g. "gemini-3.6-flash".</param>
/// <param name="IsFree">True = free tier, false = paid only, null = not listed on the pricing page.</param>
public sealed record GeminiModelInfo(string Id, bool? IsFree)
{
    [JsonIgnore]
    public string Badge => IsFree switch
    {
        true => "безплатен",
        false => "платен",
        null => "няма данни"
    };

    [JsonIgnore]
    public bool IsFreeTier => IsFree == true;

    // Used for keyboard search in the ComboBox.
    public override string ToString() => Id;
}
