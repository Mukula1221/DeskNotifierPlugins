using DeskNotifier.Plugins.Jira.Rules;

namespace DeskNotifier.Plugins.Jira.Tests;

public class JiraQueryTests
{
    private static readonly HashSet<JiraRole> AllRoles = [JiraRole.Assignee, JiraRole.Reporter, JiraRole.Watcher];

    private static string? Build(IReadOnlySet<JiraRole> roles, HashSet<JiraTopic> topics, string word = "ming.lee", bool canUseWatchers = true, double minutes = 6) =>
        JiraQuery.Build(TimeSpan.FromMinutes(minutes), roles, topics, word, canUseWatchers);

    [Fact]
    public void Default_FindsWhatIsRelatedToMe() => Assert.Equal(
        """updated >= -6m AND (assignee = currentUser() OR reporter = currentUser() OR watcher = currentUser() OR comment ~ "\"ming.lee\"" OR description ~ "\"ming.lee\"") ORDER BY updated DESC""",
        Build(AllRoles, [JiraTopic.Assigned, JiraTopic.Mentioned, JiraTopic.Comments]));

    [Fact]
    public void OnlyAssigned_AsksForNothingElse() => Assert.Equal(
        "updated >= -6m AND (assignee = currentUser()) ORDER BY updated DESC", Build(AllRoles, [JiraTopic.Assigned]));

    [Fact]
    public void Roles_LimitTheRest() => Assert.Equal(
        "updated >= -6m AND (reporter = currentUser()) ORDER BY updated DESC", Build(new HashSet<JiraRole> { JiraRole.Reporter }, [JiraTopic.Comments]));

    [Fact]
    public void WatchersTurnedOff_LeavesThemOut() => Assert.DoesNotContain("watcher", Build(AllRoles, [JiraTopic.Comments], canUseWatchers: false));

    [Fact]
    public void NothingChosen_IsNull()
    {
        Assert.Null(Build(AllRoles, []));
        Assert.Null(Build(new HashSet<JiraRole>(), [JiraTopic.Comments]));
    }

    [Fact]
    public void Minutes_AreRoundedUp() => Assert.StartsWith("updated >= -607m ", Build(AllRoles, [JiraTopic.Assigned], minutes: 606.2));

    [Fact]
    public void StrangeAccounts_AreEscaped() => Assert.Contains("""comment ~ "\"a\\\"b\\\\c\"" """.Trim(), Build(AllRoles, [JiraTopic.Mentioned], word: """a"b\c"""));
}
