using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost.Rules;

/// <summary>
/// 組通知的標題、內文和網址。標題不加「Mattermost：」，主程式會加。
/// </summary>
internal static class NotificationFactory
{
    // 讓使用者有時間在網頁打開頻道，打開就不跳
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(3);

    // 整合程式一則訊息可以帶很多張卡片，太多張閱讀畫面也看不完
    private const int MaxCards = 20;

    // 主程式一則最多顯示幾個，後面的列在附件，才看得到檔名
    private const int MaxMedia = 10;

    private const string NoText = "傳了一則訊息";

    private static readonly NotificationKind DirectKind = new("則", "私訊");
    private static readonly NotificationKind MentionKind = new("則", "提到你");
    private static readonly NotificationKind ThreadReplyKind = new("則", "討論串回覆");
    private static readonly NotificationKind WatchedChannelKind = new("則", "頻道訊息");

    /// <param name="addressOf">訊息帶的圖片和影片的網址。null 是不顯示，和其他檔案一樣列在附件。</param>
    public static NotificationItem Create(
        Post post, Channel channel, MessageCategory category, string senderName, Uri openUri, bool isCatchUp, Func<PostFile, Uri>? addressOf = null) =>
        WithoutContent(post, channel, category, senderName, openUri, isCatchUp) with { Body = BodyOf(post), Content = ContentOf(post, addressOf) };

    /// <summary>只有標題、時間和網址，內文寫「傳了一則訊息」。訊息的內容轉換不了時用。</summary>
    public static NotificationItem WithoutContent(Post post, Channel channel, MessageCategory category, string senderName, Uri openUri, bool isCatchUp)
    {
        var (title, kind) = category switch
        {
            MessageCategory.Direct => ($"{senderName} 私訊你", DirectKind),
            MessageCategory.Group => ($"{senderName} 在群組私訊", DirectKind),
            MessageCategory.Mention => ($"{senderName} 在 {channel.DisplayName} 提到你", MentionKind),
            MessageCategory.ThreadReply => ($"{senderName} 在 {channel.DisplayName} 回覆討論串", ThreadReplyKind),
            MessageCategory.WatchedChannel => ($"{senderName} 在 {channel.DisplayName}", WatchedChannelKind),
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };

        return new NotificationItem(post.Id, title, NoText, DateTimeOffset.FromUnixTimeMilliseconds(post.CreateAt), openUri, kind, isCatchUp)
        {
            HoldFor = isCatchUp ? TimeSpan.Zero : Hold,
        };
    }

    /// <summary>閱讀畫面看的整篇：訊息、卡片、圖片、影片和其他檔案。都沒有的話是 null，閱讀畫面顯示預覽那一行。</summary>
    private static MessageContent? ContentOf(Post post, Func<PostFile, Uri>? addressOf)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(post.Message)) parts.Add(post.Message);
        foreach (var card in post.Attachments.Take(MaxCards))
        {
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(card.Pretext)) lines.Add(card.Pretext);
            if (!string.IsNullOrWhiteSpace(card.Title)) lines.Add($"**{card.Title.Trim()}**");
            if (!string.IsNullOrWhiteSpace(card.Text)) lines.Add(card.Text);
            var fields = card.Fields.Select(f => string.IsNullOrWhiteSpace(f.Title) ? f.Value : $"**{f.Title.Trim()}**：{f.Value}").ToList();
            if (fields.Count > 0) lines.Add(string.Join('\n', fields));
            if (lines.Count > 0) parts.Add(string.Join("\n\n", lines));
        }

        // 和網頁版一樣放在文字下面
        var shown = addressOf is null ? [] : post.Files.Where(f => f.IsImage || f.IsVideo).Take(MaxMedia).ToList();
        parts.AddRange(shown.Select(f => $"![{TextTools.EscapeMarkdown(f.Name)}]({addressOf!(f).AbsoluteUri})"));

        if (parts.Count == 0 && post.Files.Count == 0) return null;
        return new MessageContent(string.Join("\n\n", parts), ContentFormat.Markdown)
        {
            // 代號就是 Mattermost 的檔案編號
            Attachments = [.. post.Files.Except(shown).Select(f => new ContentAttachment(f.Name, f.Size) { Reference = f.Id.Length > 0 ? f.Id : null })],
            Media = [.. shown.Select(f => new ContentMedia(addressOf!(f).AbsoluteUri, f.Id, f.Name, f.IsVideo ? ContentMediaKind.Video : ContentMediaKind.Image))],
        };
    }

    // 姓名 → 暱稱 → 帳號名稱 → fallback → 「有人」。姓名是名和姓用空白接起來，和網頁版預設的顯示一樣
    public static string SenderName(User? user, string? fallback)
    {
        if (user is not null)
        {
            var fullName = string.Join(' ', new[] { user.FirstName, user.LastName }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()));
            foreach (var name in new[] { fullName, user.Nickname, user.Username })
            {
                if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
            }
        }
        return string.IsNullOrWhiteSpace(fallback) ? "有人" : fallback.Trim();
    }

    // 私訊和群組私訊沒有團隊，由呼叫端傳使用者的第一個團隊名稱進來（筆記第 7 題）
    public static Uri OpenUri(Uri server, string teamName, string postId)
    {
        // 只留協定、主機、埠號和路徑：伺服器網址如果帶了 query 或帳密，不能跟著進通知清單
        var root = server.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
        return new Uri($"{root}/{Uri.EscapeDataString(teamName)}/pl/{Uri.EscapeDataString(postId)}");
    }

    // 先看檔案、再看附件是設計文件第 5 節定的順序（使用者的決定），不是照網頁版，不要照網頁版改
    // 附件照網頁版依序取「第一個」附件的 fallback、pretext、text。第一個附件沒有文字時不往後找
    // 系統通知和清單那一行顯示不了 Markdown，所以轉成純文字。只有符號、轉完是空的，當成沒有文字
    private static string BodyOf(Post post)
    {
        var message = PlainText.FromMarkdown(post.Message);
        if (message.Length > 0) return message;
        if (post.HasFiles) return "傳了檔案";

        var first = post.Attachments.FirstOrDefault();
        if (first is not null)
        {
            foreach (var text in new[] { first.Fallback, first.Pretext, first.Text })
            {
                var plain = PlainText.FromMarkdown(text ?? "");
                if (plain.Length > 0) return plain;
            }
        }
        return NoText;
    }
}
