using System.Text.Json;
using DeskNotifier.Plugins.Mattermost.Api;

namespace DeskNotifier.Plugins.Mattermost.Events;

internal static class ServerEventParser
{
    /// <summary>不認得、不處理的事件回傳 null。JSON 壞掉丟 <see cref="InvalidDataException"/>。</summary>
    public static ServerEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("事件不是 JSON 物件");
            }

            if (!root.TryGetProperty("event", out var name) || name.ValueKind != JsonValueKind.String)
            {
                return ParseReply(root);
            }

            var data = root.TryGetProperty("data", out var d) ? d : default;
            var broadcast = root.TryGetProperty("broadcast", out var b) ? b : default;
            return name.GetString() switch
            {
                "hello" => new Hello(),
                "posted" => ParsePosted(data),
                "multiple_channels_viewed" => new ChannelsViewed(ParseChannelTimes(data)),
                "thread_read_changed" => ParseThreadRead(data, broadcast),
                "post_deleted" => ParsePostDeleted(data),
                "user_updated" => new SettingsChanged(Str(Obj(data, "user"), "id")),
                "channel_member_updated" or "preferences_changed" or "preferences_deleted" or "config_changed" => new SettingsChanged(null),
                _ => null,
            };
        }
        catch (JsonException ex)
        {
            // 不帶 ex.Message：訊息裡可能有 JSON 片段，內含訊息內容
            throw new InvalidDataException("事件不是正確的 JSON", ex);
        }
    }

    // 沒有 event 欄位的是對我們送出的請求（目前只有認證）的回應，成功時 status 是 OK，失敗是 FAIL
    private static ServerEvent? ParseReply(JsonElement root) =>
        Str(root, "status") == "FAIL" ? new Unauthorized() : null;

    private static Posted ParsePosted(JsonElement data)
    {
        // post、mentions、followers 的值是字串，裡面才是 JSON，所以要再解一次
        using var post = JsonDocument.Parse(RequiredStr(data, "post"));
        return new Posted(
            MattermostApi.ParsePost(post.RootElement), Str(data, "channel_type"), Str(data, "team_id"),
            Str(data, "channel_display_name"), ParseIdList(data, "mentions"), ParseIdList(data, "followers"), Str(data, "sender_name"));
    }

    private static PostDeleted ParsePostDeleted(JsonElement data)
    {
        using var post = JsonDocument.Parse(RequiredStr(data, "post"));
        return new PostDeleted(Str(post.RootElement, "id"), Str(post.RootElement, "root_id"));
    }

    private static ServerEvent ParseThreadRead(JsonElement data, JsonElement broadcast)
    {
        var timestamp = Long(data, "timestamp");
        var threadId = Str(data, "thread_id");
        return threadId.Length > 0
            ? new ThreadViewed(threadId, timestamp ?? 0)
            : new AllThreadsViewed(Str(broadcast, "team_id"), Str(broadcast, "channel_id"), timestamp);
    }

    private static Dictionary<string, long> ParseChannelTimes(JsonElement data)
    {
        var result = new Dictionary<string, long>();
        var times = Obj(data, "channel_times");
        if (times.ValueKind == JsonValueKind.Object)
        {
            foreach (var time in times.EnumerateObject())
            {
                if (time.Value.ValueKind == JsonValueKind.Number && time.Value.TryGetInt64(out var ms))
                {
                    result[time.Name] = ms;
                }
            }
        }
        return result;
    }

    private static List<string> ParseIdList(JsonElement data, string name)
    {
        var text = Str(data, name);
        if (text.Length == 0) return [];

        using var list = JsonDocument.Parse(text);
        return list.RootElement.ValueKind == JsonValueKind.Array
            ? [.. list.RootElement.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!)]
            : [];
    }

    private static string RequiredStr(JsonElement element, string name) =>
        Str(element, name) is { Length: > 0 } text ? text : throw new InvalidDataException($"事件缺少 {name}");

    private static JsonElement Obj(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : "";

    private static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n)
            ? n
            : null;
}
