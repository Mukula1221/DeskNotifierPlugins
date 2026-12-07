using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class CheckpointTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact] public void RoundTrips()
    {
        var original = new Checkpoint(
            At,
            new Dictionary<string, FolderPosition> { ["INBOX"] = new(7, 100), ["INBOX.專案"] = new(9, 5) },
            [new TrackedMail("INBOX", 7, 99), new TrackedMail("INBOX.專案", 9, 4)],
            ["aa", "bb"]);

        var parsed = Checkpoint.Parse(original.Serialize());

        Assert.NotNull(parsed);
        Assert.Equal(At, parsed.LastPollAt);
        Assert.Equal(original.Folders, parsed.Folders);
        Assert.Equal(original.Unread, parsed.Unread);
        Assert.Equal(original.RecentMessageIdHashes, parsed.RecentMessageIdHashes);
    }

    [Theory, InlineData(null), InlineData(""), InlineData("{"), InlineData("""{"v":999}"""), InlineData("[]")]
    public void Unreadable_IsNull(string? text) => Assert.Null(Checkpoint.Parse(text));

    [Theory]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"last":"not a date","folders":{},"unread":[],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":null,"unread":[],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":null,"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":null}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{"INBOX":{"validity":"x","next":1}},"unread":[],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[{"folder":1}],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[1,2]}""")]
    public void WrongShapes_AreNull(string text) => Assert.Null(Checkpoint.Parse(text));

    [Fact] public void KeepsOnlyTheNewestUnreadAndRecent()
    {
        var unread = Enumerable.Range(1, 150).Select(i => new TrackedMail("INBOX", 1, (uint)i)).ToList();
        var recent = Enumerable.Range(1, 250).Select(i => "h" + i).ToList();
        var cp = new Checkpoint(At, new Dictionary<string, FolderPosition>(), unread, recent);

        var parsed = Checkpoint.Parse(cp.Serialize())!;

        Assert.Equal(Checkpoint.MaxUnread, parsed.Unread.Count);
        Assert.Equal(51u, parsed.Unread[0].Uid);
        Assert.Equal(150u, parsed.Unread[^1].Uid);
        Assert.Equal(Checkpoint.MaxRecent, parsed.RecentMessageIdHashes.Count);
        Assert.Equal("h51", parsed.RecentMessageIdHashes[0]);
        Assert.Equal("h250", parsed.RecentMessageIdHashes[^1]);
    }

    [Fact] public void ContainsNoSubjectOrSender()
    {
        var mail = new MailSummary(5, "m@example.com", "王小明", "wang@example.com", "測試環境好了", null, At, false, false);
        var cp = new Checkpoint(
            At, new Dictionary<string, FolderPosition> { ["INBOX"] = new(1, 6) }, [new TrackedMail("INBOX", 1, mail.Uid)],
            [MailRules.HashMessageId(mail.MessageId)!]);

        var text = cp.Serialize();

        Assert.DoesNotContain("測試環境好了", text);
        Assert.DoesNotContain("王小明", text);
        Assert.DoesNotContain("wang@example.com", text);
        Assert.DoesNotContain("m@example.com", text);
    }
}
