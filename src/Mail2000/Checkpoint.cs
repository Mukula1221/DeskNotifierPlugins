using System.Globalization;
using System.Text.Json;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000;

/// <summary>
/// 存在主程式的「看到哪裡」。會存成沒有加密的檔案，所以只放資料夾位置、UID 和 Message-ID 的雜湊，不放主旨和寄件人。
/// </summary>
internal sealed record Checkpoint(
    DateTimeOffset LastPollAt,
    IReadOnlyDictionary<string, FolderPosition> Folders,
    IReadOnlyList<TrackedMail> Unread,
    IReadOnlyList<string> RecentMessageIdHashes)
{
    public const int MaxUnread = 100;
    public const int MaxRecent = 200;

    private const int Version = 1;

    /// <summary>null、空字串、看不懂、版本不對、欄位缺或型別錯都回傳 null，不丟例外。</summary>
    public static Checkpoint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetUInt(root, "v", out var version) || version != Version
                || Str(root, "last") is not { } lastText
                || !DateTimeOffset.TryParse(lastText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                || !root.TryGetProperty("folders", out var folderObject) || folderObject.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("unread", out var unreadArray) || unreadArray.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("recent", out var recentArray) || recentArray.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var folders = new Dictionary<string, FolderPosition>();
            foreach (var property in folderObject.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object
                    || !TryGetUInt(property.Value, "validity", out var validity)
                    || !TryGetUInt(property.Value, "next", out var next))
                {
                    return null;
                }

                folders[property.Name] = new FolderPosition(validity, next);
            }

            var unread = new List<TrackedMail>();
            foreach (var entry in unreadArray.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || Str(entry, "folder") is not { } folder
                    || !TryGetUInt(entry, "validity", out var validity)
                    || !TryGetUInt(entry, "uid", out var uid))
                {
                    return null;
                }

                unread.Add(new TrackedMail(folder, validity, uid));
            }

            var recent = new List<string>();
            foreach (var hash in recentArray.EnumerateArray())
            {
                if (hash.ValueKind != JsonValueKind.String) return null;
                recent.Add(hash.GetString()!);
            }

            return new Checkpoint(last, folders, unread, recent);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // 字串裡有單獨的 surrogate 跳脫（例如 \ud800）時，JsonDocument.Parse 不會擋，GetString 和 Name 才丟 InvalidOperationException
            return null;
        }
    }

    /// <summary>Unread 和 RecentMessageIdHashes 超過上限時，只留清單最後面（最新）的。</summary>
    public string Serialize() => JsonSerializer.Serialize(new
    {
        v = Version,
        last = LastPollAt.ToString("O", CultureInfo.InvariantCulture),
        folders = Folders.ToDictionary(f => f.Key, f => new { validity = f.Value.UidValidity, next = f.Value.UidNext }),
        unread = TakeLast(Unread, MaxUnread).Select(u => new { folder = u.Folder, validity = u.UidValidity, uid = u.Uid }),
        recent = TakeLast(RecentMessageIdHashes, MaxRecent),
    });

    private static IEnumerable<T> TakeLast<T>(IReadOnlyList<T> list, int max) => list.Count > max ? list.Skip(list.Count - max) : list;

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryGetUInt(JsonElement element, string name, out uint result)
    {
        result = 0;
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out result);
    }
}
