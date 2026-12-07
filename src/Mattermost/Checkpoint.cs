using System.Text.Json;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>送過、使用者還沒看過的一則通知。</summary>
/// <param name="RootId">討論串第一則的識別碼，不是回覆時是空字串。開了收合回覆時要靠這個查討論串有沒有看過。</param>
internal sealed record UnreadEntry(string PostId, string ChannelId, string RootId, long CreateAt);

/// <summary>
/// 存在主程式的「看到哪裡」。會存成沒有加密的檔案，所以只放識別碼和時間，不放訊息內容。
/// </summary>
/// <param name="LastPostAt">處理過的最新一則訊息的建立時間（毫秒）。</param>
/// <param name="Unread">送過、還沒看過的通知，舊的在前。</param>
internal sealed record Checkpoint(long LastPostAt, IReadOnlyList<UnreadEntry> Unread)
{
    // 同時超過 1000 則未讀的情況很少；記太多的話，重新連線時要問主機的也跟著變多
    public const int MaxUnread = 1000;

    private const int Version = 1;

    /// <summary>null、空字串、看不懂、版本不對都回傳 null，不丟例外。</summary>
    public static Checkpoint? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetLong(root, "v", out var version) || version != Version
                || !TryGetLong(root, "last", out var last))
            {
                return null;
            }

            var unread = new List<UnreadEntry>();
            if (root.TryGetProperty("unread", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                // 壞掉的那幾筆跳過就好，其他的還是收得回來
                unread.AddRange(list.EnumerateArray().Select(ParseEntry).OfType<UnreadEntry>());
            }

            return new Checkpoint(last, unread);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(new
    {
        v = Version,
        last = LastPostAt,
        unread = Unread.Select(u => new { post = u.PostId, channel = u.ChannelId, root = u.RootId, at = u.CreateAt }),
    });

    /// <summary>加在最後，超過 <see cref="MaxUnread"/> 則丟掉最舊的。</summary>
    public Checkpoint WithUnread(UnreadEntry entry)
    {
        var unread = Unread.Where(u => u.PostId != entry.PostId).Append(entry).ToList();
        return this with { Unread = unread.Count > MaxUnread ? unread[^MaxUnread..] : unread };
    }

    public Checkpoint WithoutUnread(string postId) => this with { Unread = [.. Unread.Where(u => u.PostId != postId)] };

    private static UnreadEntry? ParseEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object) return null;

        var post = Str(entry, "post");
        var channel = Str(entry, "channel");
        var root = Str(entry, "root");
        return post is { Length: > 0 } && channel is { Length: > 0 } && root is not null && TryGetLong(entry, "at", out var at)
            ? new UnreadEntry(post, channel, root, at)
            : null;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryGetLong(JsonElement element, string name, out long result)
    {
        result = 0;
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result);
    }
}
