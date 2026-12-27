using DeskKit.Forms;
using DeskNotifier.Plugins.GitHub.Rules;

namespace DeskNotifier.Plugins.GitHub;

/// <summary>使用者在設定畫面選的，已經轉成程式看得懂的樣子。</summary>
/// <param name="OnlyMine">「通知範圍」選了「只通知我參與的」，因為 Watch 整個 repo 才收到的不通知。</param>
internal sealed record GitHubSettings(bool OnlyMine, IReadOnlySet<GitHubTopic> Topics, ProjectFilter Repos)
{
    public static GitHubSettings From(FieldValues values) => new(values.Text("scope") == "mine", GitHubTopics.All.Read(values), ProjectFilter.From(values));
}
