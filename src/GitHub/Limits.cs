namespace DeskNotifier.Plugins.GitHub;

/// <summary>GitHub 插件自己的上限和時間，三家共用的在 <see cref="CommonLimits"/>。</summary>
internal static class Limits
{
    /// <summary>還沒讀的通知最多看幾頁，每頁 50 筆。</summary>
    public const int ThreadPages = 5;

    /// <summary>一次 GraphQL 查幾個 issue 或 PR。</summary>
    public const int ThreadsPerQuery = 20;

    /// <summary>一個 issue 或 PR 看最近的幾件事。</summary>
    public const int EventsPerThread = 20;

    /// <summary>設定畫面「載入清單」最多列幾個 repo。一頁 100 個大約要 1 秒，主程式最多等 30 秒。</summary>
    public const int ListedRepos = 1000;

    /// <summary>收件匣的時間和事情發生的時間會差一點，往前多看這麼久。</summary>
    public static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    /// <summary>同一個人的兩件事差多久以內，算同一次動作。</summary>
    public static readonly TimeSpan SameAction = TimeSpan.FromMinutes(2);
}
