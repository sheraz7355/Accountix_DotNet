using System.Text.Json;

namespace Accountix.Fbr.Services;

public enum FbrOutcome { Accepted, Rejected, Unreachable, Unknown }

/// <summary>
/// FBR's answer, read by its content: a refused invoice also comes back as HTTP 200 (DI API v1.12, 4.1.3–4.1.6).
/// Unknown means FBR may have the invoice: never sent again until someone looked on IRIS.
/// </summary>
public sealed record FbrVerdict(FbrOutcome Outcome, string? InvoiceNumber, string? Dated, string Error)
{
    public static FbrVerdict Of(FbrAnswer a, bool posting)
    {
        if (a.Status == 0)
            return new(a.NotSent ? FbrOutcome.Unreachable : FbrOutcome.Unknown, null, null, a.Error ?? "No answer from FBR.");
        JsonElement root = default;
        bool json = false;
        try
        {
            using var doc = JsonDocument.Parse(a.Body);
            root = doc.RootElement.Clone();
            json = root.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { }

        string number = json ? Text(root, "invoiceNumber") : "";
        string dated = json ? Text(root, "dated") : "";
        if (json && Find(root, "validationResponse") is { ValueKind: JsonValueKind.Object } v)
        {
            var errors = new List<string>();
            AddError(errors, "", v);
            bool items = true;
            if (Find(v, "invoiceStatuses") is { ValueKind: JsonValueKind.Array } list)
                foreach (var it in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                    if (Text(it, "statusCode") != "00")
                    {
                        items = false;
                        AddError(errors, "Item " + Text(it, "itemSNo") + ": ", it);
                    }
            bool valid = items && Text(v, "statusCode") == "00" && Text(v, "status").Equals("valid", StringComparison.OrdinalIgnoreCase);
            if (valid && (!posting || number.Length > 0))
                return new(FbrOutcome.Accepted, number, dated, "");
            if (valid || posting && number.Length > 0)
                return new(FbrOutcome.Unknown, number.Length > 0 ? number : null, dated,
                    number.Length > 0 ? $"FBR gave number {number} but did not call the invoice valid: {string.Join("; ", errors)}"
                                      : "FBR called the invoice valid but gave no invoice number.");
            return new(FbrOutcome.Rejected, null, dated, errors.Count > 0 ? string.Join("; ", errors) : "FBR refused the invoice without a reason.");
        }
        if (a.Status == 401)
            return new(FbrOutcome.Rejected, null, null, "FBR refused the access token (401). Check the token and the environment in settings.");
        string text = json && FirstText(root, "error", "message", "fault", "description") is { Length: > 0 } m ? m
            : a.Body.Length == 0 ? "empty answer" : a.Body.Length > 300 ? a.Body[..300] : a.Body;
        string error = $"FBR answered {a.Status}: {text}";
        bool refused = a.Status is >= 400 and < 500 && a.Status != 408;
        return new(refused || !posting ? FbrOutcome.Rejected : FbrOutcome.Unknown, number.Length > 0 ? number : null, dated, error);
    }

    private static void AddError(List<string> errors, string prefix, JsonElement e)
    {
        string code = Text(e, "errorCode"), text = Text(e, "error");
        if (code.Length > 0 || text.Length > 0)
            errors.Add(prefix + (code.Length > 0 ? $"[{code}] " : "") + text);
    }

    private static string FirstText(JsonElement e, params string[] names) =>
        names.Select(n => Text(e, n)).FirstOrDefault(s => s.Length > 0) ?? "";

    private static JsonElement? Find(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return p.Value;
        return null;
    }

    private static string Text(JsonElement e, string name) => Find(e, name) is { } v
        ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            _ => v.GetRawText(),
        }
        : "";
}
