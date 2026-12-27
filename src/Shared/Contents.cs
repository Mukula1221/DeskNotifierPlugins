using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins;

internal static class Contents
{
    // 主程式只留前 20,000 字。先截短，幾百萬字的留言才不會整份送過去
    private const int MaxLength = 20_000;

    /// <summary>閱讀畫面看的整篇內容。空白的是 null，閱讀畫面會改顯示通知的內文。</summary>
    public static MessageContent? Markdown(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length <= MaxLength) return new MessageContent(text, ContentFormat.Markdown);

        // emoji 是兩個 char，不能只留一半
        var length = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return new MessageContent(text[..length], ContentFormat.Markdown) { IsTruncated = true };
    }

    /// <summary>系統通知和清單上的內文：第一行是單的標題，第二行是內容的開頭。</summary>
    public static string Body(string subject, string preview) => preview.Length == 0 ? subject : subject.Length == 0 ? preview : $"{subject}\n{preview}";
}
