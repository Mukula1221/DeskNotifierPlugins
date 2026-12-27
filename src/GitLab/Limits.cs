namespace DeskNotifier.Plugins.GitLab;

/// <summary>GitLab 插件自己的上限和時間，三家共用的在 <see cref="CommonLimits"/>。</summary>
internal static class Limits
{
    /// <summary>通知等級和專案資料記多久。在 GitLab 改了等級，最晚這麼久之後生效。</summary>
    public static readonly TimeSpan SettingsCache = TimeSpan.FromMinutes(10);

    /// <summary>還沒完成的待辦最多看幾頁，每頁 100 筆。</summary>
    public const int TodoPages = 5;

    /// <summary>逐個專案補動態時，最多補幾個專案。</summary>
    public const int CatchUpProjects = 50;

    /// <summary>每個專案的動態最多補幾頁，每頁 100 筆。</summary>
    public const int CatchUpPages = 3;

    /// <summary>設定畫面「載入清單」最多列幾個專案。</summary>
    public const int ListedProjects = 3000;

    /// <summary>多久內推過或合併過的專案，才查我觸發的 pipeline。</summary>
    public static readonly TimeSpan PipelineLookback = TimeSpan.FromHours(24);

    /// <summary>同一個分支的 pipeline 失敗，多久內只通知一次。MR 的待辦和 pipeline 清單會各出現一次。</summary>
    public static readonly TimeSpan SamePipeline = TimeSpan.FromMinutes(5);

    /// <summary>同一個人的待辦和動態差多久以內，算同一件事。</summary>
    public static readonly TimeSpan SameAction = TimeSpan.FromMinutes(2);
}
