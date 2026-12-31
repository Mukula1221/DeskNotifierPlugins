using DeskKit.Forms;
using DeskNotifier.Plugins.Jira.Api;
using DeskNotifier.Plugins.Jira.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira;

/// <summary>Jira 有單指派給你、有人提到你，或你的單有新留言、改狀態時跳通知。</summary>
public sealed class JiraPlugin : PollingNotifierPlugin
{
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly TimeProvider _time;

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public JiraPlugin() : this(RestClient.CreateHandler, TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的連線換成假的。</summary>
    internal JiraPlugin(Func<HttpMessageHandler> createHandler, TimeProvider time) : base(time) => (_createHandler, _time) = (createHandler, time);

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "jira", "Jira", "有單指派給你、有人提到你，或你的單有新留言、改狀態時跳通知。",
        OwnVersion.Of(typeof(JiraPlugin)), new Version(1, 9, 0), "M4 4h16v16H4zM8 12l3 3 5-6", "#0052CC");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "Jira 網址", FieldKind.Url) { IsRequired = true },
        new("signIn", "登入方式", FieldKind.Choice)
        {
            IsRequired = true, Default = "password",
            Choices = [new("password", "帳號密碼"), new("token", "Token（自架版 8.14 以後）"), new("cloud", "雲端版")],
        },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true, VisibleWhen = new("signIn", "password") },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true, VisibleWhen = new("signIn", "password") },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, VisibleWhen = new("signIn", "token"), Help = "在 Jira 的個人資料 → Personal Access Tokens 建立。" },
        new("email", "Email", FieldKind.Text) { IsRequired = true, IsIdentity = true, VisibleWhen = new("signIn", "cloud") },
        new("apiToken", "API token", FieldKind.Secret) { IsRequired = true, VisibleWhen = new("signIn", "cloud"), Help = "在 id.atlassian.com 的 Security → API tokens 建立。有選 scopes 的話，要勾 read:jira-work 和 read:jira-user。" },
        new("interval", "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        JiraTopics.Roles.Field,
        JiraTopics.All.Field,
        .. ProjectFilter.Fields("專案", "專案"),
    ];

    /// <inheritdoc />
    public override async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (!ProjectFilter.Owns(fieldKey)) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        using var session = await ConnectAsync(values, _createHandler(), _time, _ => { }, ct);
        var projects = await session.Api.GetProjectsAsync(ct);
        return [.. projects.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => new FieldChoice(p.Key, $"{p.Name}（{p.Key}）"))];
    }

    /// <inheritdoc />
    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        if (Attachment.Parse(reference) is not { } attachment) return false;

        // 雲端版要登入過才知道走哪一個入口
        using var session = await ConnectAsync(values, _createHandler(), _time, _ => { }, ct);
        return await session.Api.SaveAttachmentAsync(attachment, destination, ct);
    }

    /// <summary>找到 Jira、確認登入得了。</summary>
    /// <param name="handler">失敗時也會關掉。</param>
    internal static async Task<JiraSession> ConnectAsync(FieldValues values, HttpMessageHandler handler, TimeProvider time, Action<string> log, CancellationToken ct)
    {
        var api = await JiraConnection.ConnectAsync(values.Url("server"), SignInFrom(values), handler, time, ct);
        try
        {
            var me = await api.GetMeAsync(ct);
            log($"連上 Jira {api.Version}");
            return new JiraSession(api, me);
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(values.Text("interval") == "5" ? 5 : 1);

    /// <inheritdoc />
    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        if (request.Session is not JiraSession session)
        {
            session = await ConnectAsync(request.Values, _createHandler(), _time, request.Log, ct);
            request.Session = session;
        }

        return await new JiraPoller(session, JiraSettings.From(request.Values), request.Log).PollAsync(request.Checkpoint, ct);
    }

    private static JiraSignIn SignInFrom(FieldValues values) => values.Text("signIn") switch
    {
        "token" => new JiraSignIn(SignInKind.Token, "", values.Secret("token") ?? ""),
        "cloud" => new JiraSignIn(SignInKind.Cloud, values.Text("email"), values.Secret("apiToken") ?? ""),
        _ => new JiraSignIn(SignInKind.Password, values.Text("account"), values.Secret("password") ?? ""),
    };
}
