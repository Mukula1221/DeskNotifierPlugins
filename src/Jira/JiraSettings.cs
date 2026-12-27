using DeskKit.Forms;
using DeskNotifier.Plugins.Jira.Rules;

namespace DeskNotifier.Plugins.Jira;

/// <summary>使用者在設定畫面選的，已經轉成程式看得懂的樣子。</summary>
internal sealed record JiraSettings(IReadOnlySet<JiraRole> Roles, IReadOnlySet<JiraTopic> Topics, ProjectFilter Projects)
{
    public static JiraSettings From(FieldValues values) => new(JiraTopics.Roles.Read(values), JiraTopics.All.Read(values), ProjectFilter.From(values));
}
