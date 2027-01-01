using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Rules;

namespace DeskNotifier.Plugins.Email.Services;

internal sealed class GmailService() : AppPasswordService("gmail", "Gmail")
{
    private const string SkipTabsKey = "skipTabs";

    // 值就是 Gmail 搜尋用的名稱，例如 category:promotions
    private static readonly IReadOnlyList<FieldChoice> Tabs =
        [new("promotions", "促銷內容"), new("social", "社群網路"), new("forums", "論壇"), new("updates", "最新快訊")];

    public override IReadOnlyList<SettingField> OwnFields =>
    [
        new(SkipTabsKey, "不用跳通知的分頁", FieldKind.MultiChoice) { Default = """["promotions","social","forums"]""", Choices = Tabs, VisibleWhen = WhenChosen },
    ];

    // 裡面是 Gmail 自己的資料夾，有的沒有標記號，都是別處已經有的信
    public override FolderRules Folders { get; } = new() { HiddenRoots = ["[Gmail]", "[Google Mail]"] };

    protected override string Host => "imap.gmail.com";

    protected override Uri Web { get; } = new("https://mail.google.com/mail/");

    protected override string PasswordLabel => "應用程式密碼";

    protected override string PasswordHelp => "在 Google 帳號的「應用程式密碼」產生，要先開兩步驟驗證。";

    public override MailSettings Adjust(MailSettings settings, string account, FieldValues values) => settings with
    {
        SkippedTabs = [.. Tabs.Select(t => t.Value).Intersect(values.List(SkipTabsKey))],
        OpenUriOf = (mail, isJunk) => GmailAddress.Of(account, mail, isJunk),
    };
}
