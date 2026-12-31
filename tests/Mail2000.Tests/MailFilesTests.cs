using System.Text;
using DeskKit.Forms;
using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class MailFilesTests
{
    private readonly FakeMailbox _mailbox = new FakeMailbox().AddFolder("INBOX", FolderRole.Inbox).AddFolder("專案").AddFolder("回收筒", FolderRole.Trash);

    private static readonly FieldValues Values = new(new Dictionary<string, string> { ["server"] = "https://mail.example.com", ["account"] = "tester" }, _ => "not-a-real-password");

    private async Task<string?> LoadAsync(string reference)
    {
        using var file = new MemoryStream();
        return await new Mail2000Plugin(_mailbox.Connect, TimeProvider.System).LoadFileAsync(reference, Values, file, CancellationToken.None) ? Encoding.UTF8.GetString(file.ToArray()) : null;
    }

    private static readonly MailAttachment Report = new("報表.pdf", 2048) { Section = "2", TransferEncoding = "base64" };

    private MailFile Deliver(string folder, string messageId, MailAttachment? attachment = null)
    {
        var uid = _mailbox.Deliver(folder, DateTimeOffset.UnixEpoch, messageId: messageId);
        _mailbox.SetBody(folder, uid, "內文", attachments: [attachment ?? Report]);
        return new MailFile(_mailbox.FindMails(folder, messageId)[0], messageId, attachment ?? Report);
    }

    [Fact]
    public async Task Attachment_IsLoadedFromTheMail_AndTheConnectionIsClosed()
    {
        var file = Deliver("INBOX", "a@example.com");

        Assert.Equal($"INBOX {file.Mail.Uid} 2", await LoadAsync(file.Reference));
        Assert.All(_mailbox.Connections, c => Assert.True(c.IsDisposed));
        Assert.DoesNotContain(_mailbox.Calls, c => c.Contains("SetSeen", StringComparison.Ordinal));
    }

    // 刪除通知時信會移到資源回收筒，從回收桶打開通知還是要能下載
    [Fact]
    public async Task MovedMail_IsFoundInTheTrashFirst()
    {
        var file = Deliver("INBOX", "a@example.com") with { };
        var moved = Deliver("回收筒", "a@example.com");
        Deliver("專案", "a@example.com");

        Assert.Equal($"回收筒 {moved.Mail.Uid} 2", await LoadAsync((file with { Mail = file.Mail with { Uid = 999 } }).Reference));
    }

    // Message-ID 是寄件人寫的，別人可以寄一封一樣的。附件的檔名、大小或 MD5 對不上就不是同一封
    [Fact]
    public async Task MovedMail_IsNotMixedUpWithAnotherMailThatHasTheSameId()
    {
        var file = Deliver("INBOX", "a@example.com");
        Deliver("INBOX", "a@example.com", Report with { Name = "報表 (1).pdf" });
        Deliver("INBOX", "a@example.com", Report with { Size = 2049 });
        Deliver("INBOX", "a@example.com", Report with { Md5 = "9e107d9d372bb6826bd81d3542a419d6" });
        Deliver("INBOX", "a@example.com", Report with { Section = "3" });
        var moved = file with { Mail = file.Mail with { Uid = 999 } };
        _mailbox.RemoveMail("INBOX", file.Mail.Uid);

        Assert.Null(await LoadAsync(moved.Reference));

        var real = Deliver("專案", "a@example.com");
        Assert.Equal($"專案 {real.Mail.Uid} 2", await LoadAsync(moved.Reference));
    }

    [Fact]
    public async Task DeletedMail_AndStrangeReferences_AreMissing()
    {
        var file = Deliver("INBOX", "a@example.com");

        Assert.Null(await LoadAsync((file with { Mail = file.Mail with { Uid = 999 }, MessageId = "gone@example.com" }).Reference));
        Assert.Null(await LoadAsync((file with { Mail = file.Mail with { Uid = 999 }, MessageId = null }).Reference));
        foreach (var strange in new[] { "", "[]", "7|abc", "[\"1\",\"2\",\"2] BODY[\",null,null,\"INBOX\"]" }) Assert.Null(await LoadAsync(strange));
    }
}
