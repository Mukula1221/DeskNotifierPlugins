using DeskKit.Forms;
using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.GitLab.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab;

/// <summary>GitLab 有人請你 review、提到你、在你參與的 issue 或 MR 留言，或 pipeline 失敗時跳通知。</summary>
public sealed class GitLabPlugin : PollingNotifierPlugin
{
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly TimeProvider _time;

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public GitLabPlugin() : this(RestClient.CreateHandler, TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的連線換成假的。</summary>
    internal GitLabPlugin(Func<HttpMessageHandler> createHandler, TimeProvider time) : base(time) => (_createHandler, _time) = (createHandler, time);

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "gitlab", "GitLab", "有人請你 review、提到你、在你參與的 issue 或 MR 留言，或 pipeline 失敗時跳通知。",
        OwnVersion.Of(typeof(GitLabPlugin)), new Version(1, 9, 0), "M12 21L3 14l3-10 3 6h6l3-6 3 10z", "#E24329");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "GitLab 網址", FieldKind.Url) { IsRequired = true },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, Help = "在 GitLab 的 Edit profile → Access → Personal access tokens 建立，權限勾 read_api。" },
        new("interval", "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        new("scope", "通知範圍", FieldKind.Choice)
        {
            IsRequired = true, Default = "server", Help = "照 GitLab 的設定時，你沒參與的 issue 和 MR，要在專案的鈴鐺選 Watch，或在 Custom 勾起來才會通知。選 Disabled 就全部不通知。不想改 GitLab 的話，選「所有動態都通知」。",
            Choices = [new("server", "照 GitLab 每個專案的通知設定"), new("mine", "只通知我參與的"), new("all", "所有動態都通知")],
        },
        GitLabTopics.All.Field,
        .. ProjectFilter.Fields("專案", "專案"),
        new("syncRead", "已讀時把 GitLab 的待辦標成完成", FieldKind.Toggle) { Help = "Token 的權限要改勾 api。" },
    ];

    /// <inheritdoc />
    public override async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (!ProjectFilter.Owns(fieldKey)) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        using var session = await ConnectAsync(values, _createHandler(), _time, _ => { }, ct);
        var projects = await session.Api.GetProjectsAsync(null, Limits.ListedProjects, ct);
        return ProjectFilter.Tree(projects.Select(p => (p.Path, p.Names)));
    }

    /// <inheritdoc />
    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        if (Upload.Parse(reference) is not { } upload) return false;

        using var api = await GitLabApi.ConnectAsync(values.Url("server"), values.Secret("token") ?? "", _createHandler(), _time, ct);
        return await api.SaveUploadAsync(upload, destination, ct);
    }

    /// <summary>找到 GitLab、確認 token 能用。</summary>
    /// <param name="handler">失敗時也會關掉。</param>
    internal static async Task<GitLabSession> ConnectAsync(FieldValues values, HttpMessageHandler handler, TimeProvider time, Action<string> log, CancellationToken ct)
    {
        var api = await GitLabApi.ConnectAsync(values.Url("server"), values.Secret("token") ?? "", handler, time, ct);
        try
        {
            var me = await api.GetMeAsync(ct);
            log($"連上 GitLab {await api.GetVersionAsync(ct)}");
            return new GitLabSession(api, me, time);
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
        if (request.Session is not GitLabSession session)
        {
            session = await ConnectAsync(request.Values, _createHandler(), _time, request.Log, ct);
            request.Session = session;
        }

        return await new GitLabPoller(session, GitLabSettings.From(request.Values), request.Log).PollAsync(request.Checkpoint, ct);
    }

    /// <inheritdoc />
    protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        request.Values.Toggle("syncRead") && request.Session is GitLabSession session
            ? new GitLabPoller(session, GitLabSettings.From(request.Values), request.Log).SyncReadAsync(request.Checkpoint!, changes, ct)
            : Task.FromResult(request.Checkpoint!);
}
