using System.Globalization;
using System.Text.Json;

namespace DeskNotifier.Plugins;

/// <summary>
/// 寬鬆地讀 JSON：沒有這個欄位、是 null 或型別不對，都當成空的。
/// 服務的每一版給的欄位不一樣，少了一個不能讓整輪查詢失敗。
/// </summary>
internal static class JsonRead
{
    public static JsonElement Child(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static string Text(this JsonElement element, string name) => element.Child(name).Text();

    public static string Text(this JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return "";
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // 只有一半的 surrogate（例如 \ud800），JsonDocument.Parse 不會擋，讀的時候才丟
            return "";
        }
    }

    public static long Number(this JsonElement element, string name)
    {
        var value = element.Child(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        return long.TryParse(value.Text(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var written) ? written : 0;
    }

    public static bool Flag(this JsonElement element, string name) => element.Child(name).ValueKind == JsonValueKind.True;

    public static DateTimeOffset? Time(this JsonElement element, string name)
    {
        // Jira 的時區寫成 +0800，沒有冒號
        var text = element.Text(name);
        if (text.Length > 5 && text[^5] is '+' or '-' && !text.EndsWith('Z')) text = text.Insert(text.Length - 2, ":");
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;
    }

    public static IEnumerable<JsonElement> List(this JsonElement element, string name) => element.Child(name).Items();

    public static IEnumerable<JsonElement> Items(this JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
