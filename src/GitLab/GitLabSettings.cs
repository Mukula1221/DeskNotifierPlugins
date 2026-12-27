using DeskKit.Forms;
using DeskNotifier.Plugins.GitLab.Rules;

namespace DeskNotifier.Plugins.GitLab;

/// <summary>使用者在設定畫面選的，已經轉成程式看得懂的樣子。</summary>
internal sealed record GitLabSettings(Scope Scope, IReadOnlySet<GitLabTopic> Topics, ProjectFilter Projects)
{
    // 這幾種只看待辦就知道，全部只勾這幾種時不用查動態
    private static readonly HashSet<GitLabTopic> OnlyInTodos = [GitLabTopic.Review, GitLabTopic.Assigned, GitLabTopic.Blocked, GitLabTopic.Other];

    public bool WantsActivities => !Topics.IsSubsetOf(OnlyInTodos);

    public bool WantsPipelines => Topics.Contains(GitLabTopic.PipelineFailed) || Topics.Contains(GitLabTopic.PipelineSucceeded);

    public static GitLabSettings From(FieldValues values) => new(
        values.Text("scope") switch
        {
            "mine" => Scope.Mine,
            "all" => Scope.All,
            _ => Scope.Server,
        },
        GitLabTopics.All.Read(values), ProjectFilter.From(values));
}
