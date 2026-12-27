using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.GitLab.Rules;

namespace DeskNotifier.Plugins.GitLab.Tests;

/// <summary>設計「通知範圍」的對照表，一格一格對。</summary>
public class NotificationLevelsTests
{
    private static EffectiveLevel Level(string name, params (string Key, bool On)[] events) =>
        EffectiveLevel.From(new NotificationLevel(name, events.ToDictionary(e => e.Key, e => e.On)));

    // 順序：watch、participating、mention、custom（什麼都沒勾）、disabled
    [Theory]
    [InlineData("Mentioned", "new_note", true, "1111-")]
    [InlineData("Assigned", "", true, "1111-")]
    [InlineData("Review", "", true, "1111-")]
    [InlineData("Other", "", true, "1111-")]
    [InlineData("Comments", "new_note", true, "11-1-")]
    [InlineData("Reviewed", "", true, "11-1-")]
    [InlineData("Blocked", "", true, "11-1-")]
    [InlineData("IssueState", "close_issue", true, "11-1-")]
    [InlineData("MergeRequestState", "merge_merge_request", true, "11-1-")]
    [InlineData("Comments", "new_note", false, "1----")]
    [InlineData("Reviewed", "", false, "1----")]
    [InlineData("NewIssue", "new_issue", false, "1----")]
    [InlineData("NewMergeRequest", "new_merge_request", false, "1----")]
    [InlineData("IssueState", "close_issue", false, "1----")]
    [InlineData("MergeRequestState", "merge_merge_request", false, "1----")]
    [InlineData("PipelineFailed", "failed_pipeline", false, "11-1-")]
    [InlineData("PipelineSucceeded", "success_pipeline", false, "11-1-")]
    [InlineData("MergeRequestPushed", "", true, "11-1-")]
    [InlineData("MergeRequestPushed", "", false, "-----")]
    public void Table(string topic, string gitLabEvent, bool participates, string expected)
    {
        var levels = new[] { "watch", "participating", "mention", "custom", "disabled" };

        Assert.Equal(expected, string.Concat(levels.Select(l => Level(l).Allows(Enum.Parse<GitLabTopic>(topic), gitLabEvent, participates) ? '1' : '-')));
    }

    [Fact]
    public void Custom_FollowsWhatIsCheckedOnGitLab()
    {
        var custom = Level("custom", ("new_note", true), ("new_issue", false), ("failed_pipeline", false));

        Assert.True(custom.Allows(GitLabTopic.Comments, "new_note", participates: false));
        Assert.False(custom.Allows(GitLabTopic.NewIssue, "new_issue", participates: false));
        Assert.False(custom.Allows(GitLabTopic.PipelineFailed, "failed_pipeline", participates: false));

        // 沒動過「修好了」，GitLab 預設會通知
        Assert.True(custom.Allows(GitLabTopic.PipelineFailed, "fixed_pipeline", participates: false));
    }

    // GitLab 帳號的預設等級是 participating，看不懂的也當成它
    [Theory, InlineData("以後才有的等級"), InlineData("")]
    public void UnknownLevel_IsParticipate(string name)
    {
        Assert.True(Level(name).Allows(GitLabTopic.Comments, "new_note", participates: true));
        Assert.False(Level(name).Allows(GitLabTopic.Comments, "new_note", participates: false));
    }
}
