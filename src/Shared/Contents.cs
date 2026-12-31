using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins;

internal static class Contents
{
    // 主程式只留前 20,000 字。先截短，幾百萬字的留言才不會整份送過去
    private const int MaxLength = 20_000;

    /// <summary>轉換別人寫的內容。長什麼樣子由寫的人決定，轉換不了時那一則改用 <paramref name="fallback"/>。</summary>
    public static T Convert<T>(Func<T> convert, Func<T> fallback, Action<string> log)
    {
        try
        {
            return convert();
        }
        catch (Exception e)
        {
            // 往外丟的話整輪查詢都失敗，重試又碰到同一則，連續幾次後主程式就停止插件。
            // 例外的訊息可能有留言的內容，log 只寫型別
            log($"一則內容轉換不了：{e.GetType().Name}");
            return fallback();
        }
    }

    /// <summary>閱讀畫面看的整篇內容。空白的是 null，閱讀畫面會改顯示通知的內文。</summary>
    /// <param name="media">內文裡抓得到的圖片和影片。</param>
    public static MessageContent? Markdown(string text, IReadOnlyList<ContentMedia>? media = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length <= MaxLength) return new MessageContent(text, ContentFormat.Markdown) { Media = media ?? [] };

        // emoji 是兩個 char，不能只留一半
        var length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return new MessageContent(text[..length], ContentFormat.Markdown) { IsTruncated = true, Media = media ?? [] };
    }

    /// <summary>系統通知和清單上的內文：第一行是單的標題，第二行是內容的開頭。</summary>
    public static string Body(string subject, string preview) => preview.Length == 0 ? subject : subject.Length == 0 ? preview : $"{subject}\n{preview}";
}
