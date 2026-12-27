using DeskNotifier.Plugins.GitLab.Api;

namespace DeskNotifier.Plugins.GitLab.Rules;

/// <summary>設定欄位「通知範圍」。</summary>
internal enum Scope
{
    /// <summary>照 GitLab 每個專案的通知設定。</summary>
    Server,
    /// <summary>只通知我參與的，每個專案都當成 Participate。</summary>
    Mine,
    /// <summary>所有動態都通知，每個專案都當成 Watch。</summary>
    All,
}

internal enum Level
{
    Watch,
    Participate,
    Mention,
    Custom,
    Disabled,
}

/// <summary>
/// 一個專案實際用的通知等級。規則照 GitLab 寄信時的判斷（<c>notification_recipient.rb</c>），對照表在設計文件「通知範圍」。
/// </summary>
/// <param name="Events">等級是 Custom 時，使用者在 GitLab 勾了或取消了哪些。</param>
internal sealed record EffectiveLevel(Level Level, IReadOnlyDictionary<string, bool> Events)
{
    public static readonly EffectiveLevel Participate = new(Level.Participate, new Dictionary<string, bool>());
    public static readonly EffectiveLevel Watch = new(Level.Watch, new Dictionary<string, bool>());

    /// <param name="level">已經不是 global 的那一層。看不懂的當成 participating，GitLab 帳號的預設就是它。</param>
    public static EffectiveLevel From(NotificationLevel level) => new(
        level.Name switch
        {
            "watch" => Level.Watch,
            "mention" => Level.Mention,
            "custom" => Level.Custom,
            "disabled" => Level.Disabled,
            _ => Level.Participate,
        },
        level.Events);

    /// <param name="gitLabEvent">GitLab 的 Custom 裡對應的那一項，沒有對應的是空字串。</param>
    /// <param name="participates">使用者有沒有參與那張 issue 或 MR。</param>
    public bool Allows(GitLabTopic topic, string gitLabEvent, bool participates) => (Level, topic) switch
    {
        (Level.Disabled, _) => false,
        (_, GitLabTopic.Review or GitLabTopic.Assigned or GitLabTopic.Mentioned or GitLabTopic.Other) => true,
        (Level.Mention, _) => false,

        // GitLab 自己幾乎不寄這兩種信，要不要通知只看插件的開關
        (_, GitLabTopic.PipelineSucceeded) => true,
        (_, GitLabTopic.MergeRequestPushed) => participates,

        // 沒動過的話，GitLab 預設會通知 pipeline 失敗和修好
        (Level.Custom, GitLabTopic.PipelineFailed) => Events.GetValueOrDefault(gitLabEvent, true),
        (_, GitLabTopic.PipelineFailed) => true,
        (Level.Watch, _) => true,
        (Level.Custom, _) => participates || Events.GetValueOrDefault(gitLabEvent),
        _ => participates,
    };
}
