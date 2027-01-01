using System.Security.Cryptography;
using System.Text;
using DeskNotifier.Plugins.Mail.Imap;

namespace DeskNotifier.Plugins.Mail.Rules;

internal enum SkipReason { Seen, Deleted, Own, TooOld, MovedOld, AlreadyNotified }

internal sealed record RuleContext(
    string Account, DateTimeOffset Now, DateTimeOffset? LastPollAt, IReadOnlySet<string> RecentMessageIdHashes)
{
    /// <summary>垃圾郵件的寄件人和寄出時間常是假的，不能拿來跳過。</summary>
    public bool IsJunk { get; init; }
}

internal static class MailRules
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    // 伺服器端時鐘和本機有落差，ReceivedAt 只差不到一小時不能算搬過來的
    private static readonly TimeSpan ReceivedTolerance = TimeSpan.FromHours(1);

    // 搬信會把 ReceivedAt 重設成搬的當下，所以另外用寄出時間抓；寄出時間是寄件人的時鐘，容許一天
    private static readonly TimeSpan SentTolerance = TimeSpan.FromDays(1);

    /// <summary>null 代表要跳。</summary>
    public static SkipReason? Check(MailSummary mail, RuleContext context)
    {
        if (mail.IsSeen) return SkipReason.Seen;
        if (mail.IsDeleted) return SkipReason.Deleted;
        if (!context.IsJunk && IsOwn(mail.FromAddress, context.Account)) return SkipReason.Own;
        if (mail.ReceivedAt < context.Now - MaxAge) return SkipReason.TooOld;

        if (context.LastPollAt is { } last
            && (mail.ReceivedAt < last - ReceivedTolerance || (!context.IsJunk && mail.SentAt < last - SentTolerance)))
        {
            return SkipReason.MovedOld;
        }

        var hash = HashMessageId(mail.MessageId);
        return hash is not null && context.RecentMessageIdHashes.Contains(hash) ? SkipReason.AlreadyNotified : null;
    }

    /// <summary>Message-ID 去掉前後空白後的 SHA-256，小寫十六進位。沒有 Message-ID 回傳 null。</summary>
    public static string? HashMessageId(string? messageId)
    {
        var trimmed = messageId?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? null
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(trimmed)));
    }

    private static bool IsOwn(string? fromAddress, string account)
    {
        var from = fromAddress?.Trim();
        var mine = account.Trim();
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(mine)) return false;

        // 帳號沒有 @ 時，主機的收信地址會帶網域，所以只比 @ 前面
        if (!mine.Contains('@'))
        {
            var at = from.IndexOf('@');
            from = at >= 0 ? from[..at] : from;
        }

        return string.Equals(from, mine, StringComparison.OrdinalIgnoreCase);
    }
}
