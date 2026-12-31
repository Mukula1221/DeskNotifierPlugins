using DeskKit.Forms;
using DeskNotifier.Plugins.GitHub.Api;
using DeskNotifier.Plugins.GitHub.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub;

/// <summary>GitHub 有人請你 review、提到你、在你參與的 issue 或 PR 留言，或 Actions 失敗時跳通知。</summary>
public sealed class GitHubPlugin : PollingNotifierPlugin
{
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly TimeProvider _time;

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public GitHubPlugin() : this(RestClient.CreateHandler, TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的連線換成假的。</summary>
    internal GitHubPlugin(Func<HttpMessageHandler> createHandler, TimeProvider time) : base(time) => (_createHandler, _time) = (createHandler, time);

    /// <inheritdoc />
    public override PluginInfo Info { get; } = new(
        "github", "GitHub", "有人請你 review、提到你、在你參與的 issue 或 PR 留言，或 Actions 失敗時跳通知。",
        OwnVersion.Of(typeof(GitHubPlugin)), new Version(1, 9, 0),
        "M6 3a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM6 7v10M6 17a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM18 3a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM18 7v2a4 4 0 0 1-4 4H6", "#8250DF");

    /// <inheritdoc />
    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "GitHub 網址", FieldKind.Url) { IsRequired = true, Default = "https://github.com", Help = "公司自己架的 GitHub Enterprise 才要改。" },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, Help = "要 classic token，權限勾 notifications。要看私人 repo 的內容，再勾 repo。" },
        new("interval", "多久查一次", FieldKind.Choice)
        {
            IsRequired = true, Default = "1",
            Choices = [new("1", "每 1 分鐘"), new("5", "每 5 分鐘")],
        },
        new("scope", "通知範圍", FieldKind.Choice)
        {
            IsRequired = true, Default = "server",
            Choices = [new("server", "照 GitHub 每個 repo 的 Watch 設定"), new("mine", "只通知我參與的")],
            Help = "要到 GitHub 的 Settings → Notifications 選「On GitHub」才收得到。沒有 Watch 的 repo，只會通知你參與的。",
        },
        GitHubTopics.All.Field with { Help = "Actions 的結果要 Watch 那個 repo，再到 GitHub 的 Settings → Notifications → Actions 選「On GitHub」。要收成功的，取消同一個選單的「Only notify for failed workflows」。" },
        .. ProjectFilter.Fields("Repo", " repo"),
        new("syncRead", "已讀狀態同步到 GitHub", FieldKind.Toggle) { Help = "同一個 issue 或 PR 的通知都看過，才會標成已讀。" },
    ];

    /// <inheritdoc />
    public override async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (!ProjectFilter.Owns(fieldKey)) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        using var session = await ConnectAsync(values, _createHandler(), _time, _ => { }, ct);
        return ProjectFilter.Tree((await session.Api.GetReposAsync(ct)).Select(r => (r, "")));
    }

    /// <inheritdoc />
    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        using var api = new GitHubApi(values.Url("server"), values.Secret("token") ?? "", _createHandler(), _time);
        return await Attachments.SaveAsync(api, reference, destination, ct);
    }

    /// <summary>確認 token 能用。</summary>
    /// <param name="handler">失敗時也會關掉。</param>
    internal static async Task<GitHubSession> ConnectAsync(FieldValues values, HttpMessageHandler handler, TimeProvider time, Action<string> log, CancellationToken ct)
    {
        var api = new GitHubApi(values.Url("server"), values.Secret("token") ?? "", handler, time);
        try
        {
            var me = await api.GetMeAsync(ct);
            log("連上 GitHub");
            return new GitHubSession(api, me, time);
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
        if (request.Session is not GitHubSession session)
        {
            session = await ConnectAsync(request.Values, _createHandler(), _time, request.Log, ct);
            request.Session = session;
        }

        return await new GitHubPoller(session, GitHubSettings.From(request.Values), request.Log).PollAsync(request.Checkpoint, ct);
    }

    /// <inheritdoc />
    protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        request.Values.Toggle("syncRead") && request.Session is GitHubSession session
            ? new GitHubPoller(session, GitHubSettings.From(request.Values), request.Log).SyncReadAsync(request.Checkpoint!, changes, ct)
            : Task.FromResult(request.Checkpoint!);
}
