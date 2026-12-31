using System.Text.Json;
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

    [Fact] public void Moves_RoundTrip()
    {
        var mail = new TrackedMail("專案", 7, 3);
        MailMove[] moves =
        [
            new(mail, new TrackedMail("回收筒", 2, 40), true) { WasUnread = true },
            new(mail with { Uid = 4 }, mail with { Uid = 4 }, true) { Since = new FolderPosition(2, 41), Tries = 2 },
            new(mail with { Uid = 5 }, new TrackedMail("回收筒", 2, 42), true) { Leftover = mail with { Uid = 5 } },
        ];
        var original = new Checkpoint(At, new Dictionary<string, FolderPosition>(), [], []) { Moves = moves, Cleared = new ClearedMarks("專案", 7, [8, 9]) { Tries = 1 } };

        var parsed = Checkpoint.Parse(original.Serialize())!;

        Assert.Equal(moves, parsed.Moves);
        Assert.Equal(("專案", 7u, 1), (parsed.Cleared!.Folder, parsed.Cleared.UidValidity, parsed.Cleared.Tries));
        Assert.Equal([8u, 9u], parsed.Cleared.Uids);
        Assert.Equal([true, false, false], parsed.Moves.Select(m => m.IsDone));
        Assert.Equal(new TrackedMail("回收筒", 2, 40), parsed.LocationOf(mail));
        Assert.Equal(mail with { Uid = 99 }, parsed.LocationOf(mail with { Uid = 99 }));
    }

    // 1.2.2 以前存的
    [Fact] public void WithoutMoves_IsStillReadable()
    {
        var parsed = Checkpoint.Parse("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{"INBOX":{"validity":7,"next":100}},"unread":[{"folder":"INBOX","validity":7,"uid":99}],"recent":["aa"]}""");

        Assert.Equal(new TrackedMail("INBOX", 7, 99), Assert.Single(parsed!.Unread));
        Assert.Empty(parsed.Moves);
        Assert.Null(parsed.Cleared);
    }

    [Fact] public void KeepsOnlyTheNewestMoves_ButNeverDropsUnfinishedOnes()
    {
        static MailMove Done(int uid) => new(new TrackedMail("INBOX", 1, (uint)uid), new TrackedMail("回收筒", 1, (uint)uid), true);
        var unfinished = new TrackedMail("INBOX", 1, 9999);
        var cp = new Checkpoint(At, new Dictionary<string, FolderPosition>(), [], [])
        {
            Moves = [new MailMove(unfinished, unfinished, true), .. Enumerable.Range(1, 350).Select(Done)],
        };

        var parsed = Checkpoint.Parse(cp.Serialize())!;

        Assert.Equal(Checkpoint.MaxMoved, parsed.Moves.Count);
        Assert.Equal(unfinished, parsed.Moves[0].Mail);
        Assert.Equal(350u, parsed.Moves[^1].Mail.Uid);
    }

    // 移回來還沒看的信，忘了搬到哪裡就會在原本的編號找不到，被當成來源刪掉了，通知跟著永久刪除
    [Fact] public void KeepsMovesOfUnreadMails_NoMatterHowOld()
    {
        static TrackedMail Mail(int uid) => new("INBOX", 1, (uint)uid);
        var cp = new Checkpoint(At, new Dictionary<string, FolderPosition>(), [Mail(1)], [])
        {
            Moves = [.. Enumerable.Range(1, 350).Select(uid => new MailMove(Mail(uid), Mail(uid + 1000), false))],
        };

        var parsed = Checkpoint.Parse(cp.Serialize())!;

        Assert.Equal(Mail(1001), parsed.LocationOf(Mail(1)));
        Assert.Equal(Checkpoint.MaxMoved, parsed.Moves.Count);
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
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[{"folder":"\ud800","validity":1,"uid":2}],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":["\ud800"]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{"\ud800":{"validity":1,"next":2}},"unread":[],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"\ud800","folders":{},"unread":[],"recent":[]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[],"moves":{}}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[],"moves":[{}]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[],"moves":[1]}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[],"cleared":{"folder":"INBOX"}}""")]
    [InlineData("""{"v":1,"last":"2026-12-07T10:00:00+08:00","folders":{},"unread":[],"recent":[],"cleared":{"folder":"INBOX","validity":1,"tries":0,"uids":[-1]}}""")]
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
        // 序列化會把中文轉成 \uXXXX，原文檢查抓不到，所以同時放 ASCII 的值，並逐一檢查解開跳脫後的字串
        var secrets = new[] { "測試環境好了", "王小明", "Quarterly Report Subject", "Wang Xiaoming", "wang@example.com", "m@example.com" };
        var cp = new Checkpoint(
            At, new Dictionary<string, FolderPosition> { ["INBOX"] = new(1, 6) }, [new TrackedMail("INBOX", 1, 5)],
            [MailRules.HashMessageId("m@example.com")!]);

        var text = cp.Serialize();

        using var doc = JsonDocument.Parse(text);
        var strings = new List<string>();
        Collect(doc.RootElement, strings);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text);
            Assert.DoesNotContain(strings, s => s.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void Collect(JsonElement element, List<string> strings)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                strings.Add(element.GetString()!);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) Collect(item, strings);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    strings.Add(property.Name);
                    Collect(property.Value, strings);
                }
                break;
        }
    }
}
