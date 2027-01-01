using DeskKit.Forms;
using DeskNotifier.Plugins.Mail;
using DeskNotifier.Plugins.Mail.Imap;
using DeskNotifier.Plugins.Mail.Rules;

namespace DeskNotifier.Plugins.Email.Services;

/// <summary>一家信箱服務：和別家不一樣的欄位、主機、登入和網址。加一家只要多一個，放進 <see cref="MailServices.All"/>。</summary>
/// <param name="key">存進設定的值，發布後不能改。</param>
/// <param name="label">「信箱服務」選項上的名稱。</param>
internal abstract class MailService(string key, string label)
{
    /// <summary>「信箱服務」欄位的 Key。</summary>
    public const string ServiceKey = "service";

    // iCloud、Yahoo 和其他主機沒有標記號時用的名稱
    private static readonly FolderRules UnmarkedFolders = new()
    {
        TrashNames = [.. FolderRules.Default.TrashNames, "Deleted Messages"],
        JunkNames = [.. FolderRules.Default.JunkNames, "Bulk"],
        OtherNames = [.. FolderRules.Default.OtherNames, "Sent Messages", "Draft"],
    };

    public string Key => key;

    public string Label => label;

    /// <summary>放在「帳號」上面的欄位。</summary>
    public virtual IReadOnlyList<SettingField> HostFields => [];

    /// <summary>放在「帳號」下面的登入欄位。每家一個，換服務時才不會把密碼送到別家。</summary>
    public abstract SettingField SignInField { get; }

    /// <summary>放在「多久查一次」下面，只有這一家有的欄位。</summary>
    public virtual IReadOnlyList<SettingField> OwnFields => [];

    public virtual FolderRules Folders => UnmarkedFolders;

    /// <summary>信箱的網頁，清單上方的「打開網頁」用的。null 是看使用者填的網址欄位。</summary>
    public virtual Uri? Website => null;

    /// <summary>主機不收帳號或密碼時，畫面上的原因。</summary>
    public virtual string SignInRefused => MailErrors.SignInRefused;

    /// <summary>選了這一家才出現。</summary>
    protected FieldCondition WhenChosen => new(ServiceKey, key);

    /// <exception cref="PluginSdk.PluginSignInException">設定不能用，不要連線。</exception>
    public abstract MailLogin LoginOf(string account, FieldValues values);

    /// <summary>通知的「打開網頁」打開哪裡。不是 https 的話沒有那個按鈕。</summary>
    public abstract Uri WebOf(string account, FieldValues values);

    /// <summary>加上只有這一家有的規則。</summary>
    public virtual MailSettings Adjust(MailSettings settings, string account, FieldValues values) => settings;
}
