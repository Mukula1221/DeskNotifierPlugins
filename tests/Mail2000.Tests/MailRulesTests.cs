using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class MailRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    private static MailSummary Mail(
        bool seen = false, bool deleted = false, string? from = "wang@example.com", string? messageId = "m1@example.com",
        DateTimeOffset? received = null, DateTimeOffset? sent = null) =>
        new(1, messageId, "王小明", from, "測試環境好了", sent, received ?? Now, seen, deleted);

    private static RuleContext Context(
        string account = "amy@example.com", DateTimeOffset? lastPoll = null, params string[] recent) =>
        new(account, Now, lastPoll, new HashSet<string>(recent));

    [Fact] public void NewUnreadMail_Notifies() => Assert.Null(MailRules.Check(Mail(), Context(lastPoll: Now.AddMinutes(-1))));

    [Fact] public void SeenMail_IsSkipped() => Assert.Equal(SkipReason.Seen, MailRules.Check(Mail(seen: true), Context()));

    [Fact] public void DeletedMail_IsSkipped() => Assert.Equal(SkipReason.Deleted, MailRules.Check(Mail(deleted: true), Context()));

    [Fact] public void OwnMail_IsSkipped() =>
        Assert.Equal(SkipReason.Own, MailRules.Check(Mail(from: "Amy@Example.com"), Context()));

    [Fact] public void AccountWithoutAt_MatchesTheLocalPart() =>
        Assert.Equal(SkipReason.Own, MailRules.Check(Mail(from: "AMY@example.com"), Context(account: "amy")));

    [Fact] public void AccountWithoutAt_DoesNotMatchOtherLocalPart() =>
        Assert.Null(MailRules.Check(Mail(from: "amyy@example.com"), Context(account: "amy")));

    [Fact] public void MailOlderThan30Days_IsTooOld() =>
        Assert.Equal(SkipReason.TooOld, MailRules.Check(Mail(received: Now.AddDays(-31)), Context()));

    [Fact] public void MailWithin30Days_WithoutLastPoll_Notifies() =>
        Assert.Null(MailRules.Check(Mail(received: Now.AddDays(-29)), Context()));

    [Fact] public void MailMovedFromLastWeek_IsMovedOld() =>
        Assert.Equal(SkipReason.MovedOld,
            MailRules.Check(Mail(received: Now.AddDays(-7)), Context(lastPoll: Now.AddMinutes(-1))));

    [Fact] public void MailWhoseReceivedTimeWasReset_IsCaughtBySentAt() =>
        Assert.Equal(SkipReason.MovedOld,
            MailRules.Check(Mail(received: Now, sent: Now.AddDays(-3)), Context(lastPoll: Now.AddMinutes(-1))));

    [Fact] public void ClockSkewUnderAnHour_StillNotifies()
    {
        var lastPoll = Now.AddMinutes(-5);
        Assert.Null(MailRules.Check(Mail(received: lastPoll.AddMinutes(-50)), Context(lastPoll: lastPoll)));
    }

    [Fact] public void NullSentAt_OnlyChecksReceivedAt() =>
        Assert.Null(MailRules.Check(Mail(received: Now, sent: null), Context(lastPoll: Now.AddMinutes(-1))));

    [Fact] public void FirstPollAfterSetup_HasNoMovedOldCheck() =>
        Assert.Null(MailRules.Check(Mail(received: Now.AddDays(-7), sent: Now.AddDays(-7)), Context(lastPoll: null)));

    [Fact] public void SameMessageId_InRecent_IsAlreadyNotified()
    {
        var hash = MailRules.HashMessageId("m1@example.com")!;
        Assert.Equal(SkipReason.AlreadyNotified, MailRules.Check(Mail(), Context(recent: hash)));
    }

    [Fact] public void MailWithoutMessageId_IsNotAlreadyNotified() =>
        Assert.Null(MailRules.Check(Mail(messageId: null), Context(recent: "x")));

    [Fact] public void SeenWinsOverTooOld() =>
        Assert.Equal(SkipReason.Seen, MailRules.Check(Mail(seen: true, received: Now.AddDays(-90)), Context()));

    [Fact] public void HashMessageId_TrimsAndHashes_AndNullForMissing()
    {
        var hash = MailRules.HashMessageId("  abc@example.com \r\n");
        Assert.Equal(MailRules.HashMessageId("abc@example.com"), hash);
        Assert.Equal(64, hash!.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Null(MailRules.HashMessageId(null));
        Assert.Null(MailRules.HashMessageId("   "));
    }
}
