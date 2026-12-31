namespace DeskNotifier.Plugins.GitHub.Rules;

/// <summary>一件可能要通知的事。</summary>
/// <param name="Id">通知的識別碼，同一件事每次都一樣。</param>
/// <param name="Title">通知的標題。不加「GitHub：」，主程式會加。</param>
/// <param name="Path">在 GitHub 網頁上的路徑，開頭有斜線。</param>
internal sealed record Happening(string Id, GitHubTopic Topic, string Title, DateTimeOffset At, string Path)
{
    /// <summary>issue 或 PR 的標題，內文的第一行。</summary>
    public string Subject { get; init; } = "";

    /// <summary>留言或說明，Markdown。</summary>
    public string Text { get; init; } = "";

    /// <summary>Text 是哪一則的 GraphQL 編號，查裡面的圖片用。沒有的話圖片維持連結。</summary>
    public string TextId { get; init; } = "";
}
