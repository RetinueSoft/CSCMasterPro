using System.Text.Json;
using CSCMasterPro.Domain.Common;
using Microsoft.Extensions.Logging;

namespace CSCMasterPro.Infrastructure.Typing;

/// English-to-Tamil typing (like Google Input Tools): the word the operator is typing in a
/// Tamil box goes to Google's input tools service, which returns Tamil spellings to pick from.
/// Only that one typed word is sent: nothing read from ID cards, no Aadhaar number, no images
/// (the shop decided this on 2026-12-08). Without internet the word comes back as typed.
public class TamilTypingService(HttpClient http, ILogger<TamilTypingService> logger)
{
    public const string BaseUrl = "https://inputtools.google.com/request";
    public const int MaxLength = 40;

    public async Task<OperationResult<IReadOnlyList<string>>> SuggestAsync(string? word, CancellationToken ct)
    {
        var text = (word ?? "").Trim();
        if (text.Length == 0) return OperationResult<IReadOnlyList<string>>.Success([]);
        // A word in English letters only: never digits (an Aadhaar or phone number) or long text.
        if (text.Length > MaxLength || !text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))
            return OperationResult<IReadOnlyList<string>>.Success([text]);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var url = $"{BaseUrl}?text={Uri.EscapeDataString(text)}&itc=ta-t-i0-und&num=6&cp=0&cs=1&ie=utf-8&oe=utf-8";
            using var response = await http.GetAsync(url, timeout.Token);
            if (!response.IsSuccessStatusCode) return OperationResult<IReadOnlyList<string>>.Success([text]);
            return OperationResult<IReadOnlyList<string>>.Success([.. Parse(await response.Content.ReadAsStringAsync(timeout.Token)), text]);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogInformation("Tamil suggestions not available: {Message}", ex.Message);
            return OperationResult<IReadOnlyList<string>>.Success([text]);   // offline: type on in English
        }
    }

    /// ["SUCCESS",[["amma",["அம்மா","அம்மை",...],[],{...}]]] → the Tamil choices.
    public static List<string> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 || root[0].GetString() != "SUCCESS") return [];
        var result = new List<string>();
        foreach (var entry in root[1].EnumerateArray())
            if (entry.ValueKind == JsonValueKind.Array && entry.GetArrayLength() > 1 && entry[1].ValueKind == JsonValueKind.Array)
                foreach (var c in entry[1].EnumerateArray())
                    if (c.GetString() is { Length: > 0 } s && !result.Contains(s)) result.Add(s);
        return result;
    }
}
