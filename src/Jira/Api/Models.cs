namespace DeskNotifier.Plugins.Jira.Api;

/// <param name="Id">不會變的編號。自架版是 key（6.3 沒有給，用帳號名稱），雲端版是 accountId。</param>
/// <param name="Name">登入用的帳號名稱。雲端版沒有，是空字串。</param>
internal sealed record JiraUser(string Id, string Name, string DisplayName);

internal sealed record JiraProject(string Key, string Name);

/// <summary>搜尋結果的一張單，還沒查內容。</summary>
internal sealed record IssueStamp(string Id, string Key, DateTimeOffset UpdatedAt);

/// <param name="Description">Jira 原本的語法，用來找有沒有提到自己。</param>
/// <param name="DescriptionHtml">Jira 轉好的 HTML，用來顯示。</param>
/// <param name="Comments">舊的在前。</param>
/// <param name="Changes">舊的在前。</param>
internal sealed record Issue(
    string Id, string Key, string Summary, string ProjectKey, JiraUser? Creator, JiraUser? Reporter, JiraUser? Assignee, bool IsWatching,
    DateTimeOffset CreatedAt, string Description, string DescriptionHtml, IReadOnlyList<Comment> Comments, IReadOnlyList<Change> Changes)
{
    public IReadOnlyList<Attachment> Attachments { get; init; } = [];
}

/// <param name="Address">Jira 給的下載網址，主機可能和使用者填的不一樣。</param>
internal sealed record Attachment(string Id, string Name, string MimeType, string Address)
{
    public long? Size { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>交給主程式存著的代號，下載時用 <see cref="Parse"/> 讀回來。</summary>
    public string Reference => $"{Id}|{Address}";

    /// <returns>不是這個插件寫的代號是 null。</returns>
    public static Attachment? Parse(string reference) => reference.Split('|', 2) is [{ Length: > 0 } id, var address] && id.All(char.IsAsciiDigit) ? new Attachment(id, "", "", address) : null;

    /// <summary>閱讀畫面顯示得出來的圖片。</summary>
    public bool IsImage => MimeType is "image/png" or "image/jpeg" or "image/pjpeg" or "image/gif" or "image/webp";
}

/// <param name="Author">帳號被刪掉時是 null。</param>
internal sealed record Comment(string Id, JiraUser? Author, DateTimeOffset At, string Body, string Html);

/// <summary>異動紀錄的一筆：某個人一次改了哪些欄位。</summary>
internal sealed record Change(string Id, JiraUser? Author, DateTimeOffset At, IReadOnlyList<FieldChange> Fields);

/// <param name="Field">Jira 的欄位名稱。內建的欄位固定是英文，例如 <c>status</c>、<c>Fix Version</c>。</param>
/// <param name="From">原本的編號，沒有是空字串。</param>
/// <param name="FromText">原本的文字，沒有是空字串。</param>
internal sealed record FieldChange(string Field, string From, string FromText, string To, string ToText);
