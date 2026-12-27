using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeskNotifier.Plugins;

/// <summary>通知過、還沒讀的一則。</summary>
/// <param name="Id">通知的識別碼。</param>
/// <param name="Target">在服務上是哪一張單，例如 <c>7/mr/12</c>。自己在那張單做了事，就靠它找出要標成已讀的。</param>
/// <param name="At">那件事發生的時間。</param>
/// <param name="Detail">各插件自己要記的，例如 GitLab 待辦的編號。</param>
internal sealed record Tracked(string Id, string Target, DateTimeOffset At, string Detail = "");

/// <summary>
/// 插件看到哪裡，存在主程式的 checkpoint。會存成沒有加密的檔案，所以只放編號和時間，不放標題、內容和人名。
/// </summary>
/// <param name="User"><see cref="StampOf"/> 的結果。換成別人的 token 時，舊的進度不能用。</param>
/// <param name="LastAt">看到什麼時候，用主機的時間。</param>
/// <param name="Recent">處理過的編號，舊的在前。兩輪的時間範圍會重疊，靠它擋掉重複的。</param>
/// <param name="Unread">通知過、還沒讀的，舊的在前。</param>
/// <param name="Numbers">各插件自己要記的數字。</param>
internal sealed record Progress(
    string User, DateTimeOffset LastAt, IReadOnlyList<string> Recent, IReadOnlyList<Tracked> Unread, IReadOnlyDictionary<string, long> Numbers)
{
    private const int Version = 1;

    /// <summary>使用者編號的雜湊。有的服務用帳號名稱當編號，不能直接寫進沒有加密的檔案。</summary>
    public static string StampOf(string userId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..16];

    /// <summary>沒有存過、看不懂、版本不對或是別人的，都回傳 null，不丟例外。</summary>
    /// <param name="userId">現在登入的使用者編號。</param>
    public static Progress? Parse(string? text, string userId)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var user = root.Text("user");
            if (root.Number("v") != Version || user != StampOf(userId) || root.Time("last") is not { } last) return null;

            var numbers = new Dictionary<string, long>();
            if (root.Child("n") is { ValueKind: JsonValueKind.Object } saved)
            {
                foreach (var number in saved.EnumerateObject())
                {
                    if (number.Value.ValueKind == JsonValueKind.Number && number.Value.TryGetInt64(out var value)) numbers[number.Name] = value;
                }
            }

            return new Progress(
                user, last,
                [.. root.List("recent").Select(r => r.Text()).Where(r => r.Length > 0)],
                [.. root.List("unread").Select(ReadTracked).OfType<Tracked>()],
                numbers);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(new
    {
        v = Version,
        user = User,
        last = LastAt.ToString("O", CultureInfo.InvariantCulture),
        recent = Recent.TakeLast(CommonLimits.MaxRecent),
        unread = Unread.TakeLast(CommonLimits.MaxTracked).Select(u => new { id = u.Id, on = u.Target, at = u.At.ToString("O", CultureInfo.InvariantCulture), d = u.Detail }),
        n = Numbers,
    });

    private static Tracked? ReadTracked(JsonElement entry) =>
        entry.Text("id") is { Length: > 0 } id && entry.Time("at") is { } at ? new Tracked(id, entry.Text("on"), at, entry.Text("d")) : null;
}
