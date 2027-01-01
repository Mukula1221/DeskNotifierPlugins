using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;
using DeskNotifier.Plugins.Mail.SignIn;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>Outlook.com、Hotmail、Live 和公司的 Microsoft 365。不收密碼，要在微軟的網頁登入，主程式再給通行碼。</summary>
internal sealed class OutlookService() : MailService("outlook", "Outlook")
{
    private const string ClientKey = "outlookClient";
    private const string SignInKey = "outlookSignIn";

    // 微軟自己的網域，後面可能接國家，例如 hotmail.com.tw
    private static readonly string[] PersonalDomains = ["outlook.", "hotmail.", "live.", "msn.", "passport."];

    private static readonly Uri PersonalWeb = new("https://outlook.live.com/mail/");
    private static readonly Uri WorkWeb = new("https://outlook.office.com/mail/");

    // 還沒有註冊好的編號可以給大家用，所以使用者自己註冊。之後有了，放在 Default 就不用填
    public override IReadOnlyList<SettingField> HostFields =>
    [
        new(ClientKey, "程式編號", FieldKind.Text)
        {
            IsRequired = true, IsIdentity = true, VisibleWhen = WhenChosen,
            Steps =
            [
                "用個人的 Microsoft 帳號登入 entra.microsoft.com。說沒有目錄的話，先申請 Azure 免費帳號。",
                "選「應用程式註冊」→「新增註冊」，名稱填 Desk Notifier。",
                "「支援的帳戶類型」選「任何 Entra ID 租戶 + 個人 Microsoft 帳戶」。",
                "「重新導向 URI」選「公用用戶端/原生」，填 http://localhost，按「註冊」。",
                "把「應用程式 (用戶端) 識別碼」貼到這裡。",
            ],
        },
    ];

    public override SettingField SignInField => new(SignInKey, "Microsoft 帳號", FieldKind.Secret)
    {
        IsRequired = true, VisibleWhen = WhenChosen,

        // 沒有 offline_access 的話，每小時都要重新登入
        SignIn = new(
            new("https://login.microsoftonline.com/common/oauth2/v2.0/authorize"), new("https://login.microsoftonline.com/common/oauth2/v2.0/token"),
            ["https://outlook.office.com/IMAP.AccessAsUser.All", "offline_access"], ClientKey) { AccountKey = EmailPlugin.AccountKey },
        Steps =
        [
            "打開 Outlook 網頁版的「設定」→「郵件」→「轉寄和 IMAP」。",
            "打開「允許裝置和應用程式使用 IMAP」，按「儲存」。",
            "回到這裡按「用瀏覽器登入」，登入後同意讓 Desk Notifier 讀信。",
        ],
    };

    public override Uri? Website => PersonalWeb;

    // 主機登入前沒有說會不會標記號，所以中英文的名稱都認
    public override FolderRules Folders { get; } = new()
    {
        TrashNames = [.. FolderRules.Default.TrashNames, "Deleted", "刪除的郵件", "已刪除的郵件", "已刪除郵件"],
        JunkNames = [.. FolderRules.Default.JunkNames, "Junk Email", "Junk E-mail", "垃圾電子郵件"],
        OtherNames = [.. FolderRules.Default.OtherNames, "草稿", "Outbox", "寄件匣", "Conversation History", "交談記錄", "Notes", "記事", "便箋"],
    };

    // 主機只說登入失敗，分不出是登入了別的帳號，還是沒有打開 IMAP
    public override string SignInRefused => "Outlook 不收這次登入，請確認登入的帳號和上面填的一樣，而且 Outlook 網頁版打開了 IMAP";

    public override MailLogin LoginOf(string account, FieldValues values) =>
        new("outlook.office365.com", ImapMailServer.DefaultPort, account, new TokenCredential(values.Secret(SignInKey) ?? ""));

    public override Uri WebOf(string account, FieldValues values) =>
        account.Split('@') is [_, var domain] && !PersonalDomains.Any(d => domain.StartsWith(d, StringComparison.OrdinalIgnoreCase)) ? WorkWeb : PersonalWeb;
}
