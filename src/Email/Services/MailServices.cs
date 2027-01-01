namespace DeskNotifier.Plugins.Email.Services;

/// <summary>認得的信箱服務，順序就是畫面上的順序，第一個是預設。</summary>
internal static class MailServices
{
    public static IReadOnlyList<MailService> All { get; } = [new GmailService(), new ICloudService(), new YahooService(), new OutlookService(), new OtherService()];

    public static MailService Of(string key) => All.FirstOrDefault(s => s.Key == key) ?? All[0];
}
