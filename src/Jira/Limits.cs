namespace DeskNotifier.Plugins.Jira;

/// <summary>Jira 插件自己的上限和時間，三家共用的在 <see cref="CommonLimits"/>。</summary>
internal static class Limits
{
    /// <summary>一輪最多看幾張單，超過的留最近更新的。</summary>
    public const int MaxIssuesPerRound = 200;

    /// <summary>設定畫面「載入清單」最多列幾個專案。</summary>
    public const int ListedProjects = 3000;

    /// <summary>同一個人的改動和留言，差多久以內算同一次。改狀態的視窗可以順便留言。</summary>
    public static readonly TimeSpan SameAction = TimeSpan.FromSeconds(5);
}
