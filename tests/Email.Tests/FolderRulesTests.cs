using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;

namespace DeskNotifier.Plugins.Email.Tests;

public class FolderRulesTests
{
    private static MailFolder Folder(string fullName, FolderRole role = FolderRole.Normal, bool canOpen = true)
    {
        var slash = fullName.LastIndexOf('/');
        return new MailFolder(fullName, fullName[(slash + 1)..], slash < 0 ? null : fullName[..slash], role, canOpen);
    }

    private static MailService Service(string key) => MailServices.All.Single(s => s.Key == key);

    private static List<string> Watched(FolderRules? rules, params MailFolder[] all) => [.. FolderSelection.Watched(all, [], rules).Select(f => f.FullName)];

    [Theory, InlineData("[Gmail]"), InlineData("[Google Mail]")]
    public void Gmail_HidesItsOwnFolders_EvenWithoutMarks(string root)
    {
        MailFolder[] all =
        [
            Folder("INBOX", FolderRole.Inbox), Folder(root, canOpen: false), Folder($"{root}/全部郵件", FolderRole.Virtual), Folder($"{root}/重要郵件"),
            Folder($"{root}/垃圾桶", FolderRole.Trash), Folder($"{root}/垃圾郵件", FolderRole.Junk), Folder("專案"), Folder("專案/客戶A"),
        ];

        Assert.Equal(["INBOX", "專案", "專案/客戶A"], Watched(Service("gmail").Folders, all));
        Assert.Equal(["專案", "專案/客戶A"], FolderSelection.Choices(all, Service("gmail").Folders).Select(c => c.Value));
    }

    [Theory, InlineData("icloud"), InlineData("yahoo"), InlineData("other")]
    public void OtherHosts_KnowMoreNames_WhenNothingIsMarked(string service)
    {
        MailFolder[] all = [Folder("INBOX", FolderRole.Inbox), Folder("Sent Messages"), Folder("Deleted Messages"), Folder("Bulk"), Folder("Draft"), Folder("Archive"), Folder("專案"), Folder("專案/Draft")];
        var rules = Service(service).Folders;

        Assert.Equal(["INBOX", "Archive", "專案", "專案/Draft"], Watched(rules, all));
        Assert.Equal("Deleted Messages", FolderSelection.Trash(all, rules)?.FullName);
        Assert.Equal("Bulk", FolderSelection.Junk(all, rules)?.FullName);

        // Mail2000 插件不認這幾個，行為不變
        Assert.Equal(8, Watched(null, all).Count);
        Assert.Null(FolderSelection.Trash(all));
    }

    [Fact]
    public void Junk_PrefersTheMarkedOne()
    {
        MailFolder[] all = [Folder("INBOX", FolderRole.Inbox), Folder("Spam"), Folder("廣告", FolderRole.Junk)];
        Assert.Equal("廣告", FolderSelection.Junk(all)?.FullName);
        Assert.Equal("Spam", FolderSelection.Junk(all[..2])?.FullName);
        Assert.Null(FolderSelection.Junk(all[..1]));
        Assert.Null(FolderSelection.Junk([Folder("專案"), Folder("專案/Spam")]));
    }

    // 「所有郵件」這種資料夾，裡面都是別處已經有的信
    [Fact]
    public void VirtualFolders_AreNeverWatched() =>
        Assert.Equal(["INBOX"], Watched(null, Folder("INBOX", FolderRole.Inbox), Folder("All Mail", FolderRole.Virtual)));
}
