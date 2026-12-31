using System.Globalization;
using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Events;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>Mattermost 有人私訊你、提到你、回覆你追蹤的討論串，或在你的頻道發新訊息時跳通知。</summary>
public sealed class MattermostPlugin : INotifierPlugin
{
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly IEventStream _events;
    private readonly TimeProvider _time;

    // 跨 RunAsync 沿用，斷線、睡醒重新執行時才不用重新登入（設計文件第 8 節）。「測試連線」不用這份
    private readonly TokenCache _tokens = new();

    // 也跨 RunAsync 沿用，斷線那一刻還沒同步的已讀變動，下次連上接著做
    private readonly UnsyncedReadChanges _unsynced = new();
    private readonly FileSessions _files;

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public MattermostPlugin() : this(CreateHandler, new WebSocketEventStream(), TimeProvider.System)
    {
    }

    /// <summary>測試用，把真的連線換成假的。<paramref name="createHandler"/> 每次連線都會呼叫一次，連線結束時會一起 Dispose。</summary>
    internal MattermostPlugin(Func<HttpMessageHandler> createHandler, IEventStream? events = null, TimeProvider? time = null)
    {
        _createHandler = createHandler;
        _events = events ?? new WebSocketEventStream();
        _time = time ?? TimeProvider.System;
        _files = new FileSessions(_time, SignInAsync);
    }

    /// <inheritdoc />
    public PluginInfo Info { get; } = new(
        "mattermost", "Mattermost", "Mattermost 有人私訊你、提到你、回覆你追蹤的討論串，或在你的頻道發新訊息時跳通知。",
        OwnVersion.Of(typeof(MattermostPlugin)), new Version(1, 9, 0), "M4 4h16v12H9l-5 4z", "#1E325C");

    /// <inheritdoc />
    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "伺服器網址", FieldKind.Url) { IsRequired = true },
        new("account", "帳號", FieldKind.Text)
        {
            IsRequired = true, IsIdentity = true,
            Help = "工具開著時，Mattermost 不會把你當成離線。手機推播設成只有離線時才推，就會收不到。",
        },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
        new("notify", "通知內容", FieldKind.Choice)
        {
            Default = "all",
            Choices = [new("all", "所有的新訊息"), new("mention", "提及、私人訊息與群組訊息"), new("none", "無")],
        },
        new("threads", "討論串有新回覆時通知", FieldKind.Toggle) { Default = "true" },
        new("quietChannels", "這些頻道不用每則都通知", FieldKind.MultiChoice) { LoadsChoices = true, VisibleWhen = new("notify", "all") },
        new("syncRead", "已讀狀態同步到 Mattermost", FieldKind.Toggle)
        {
            Help = "在這裡標成已讀或未讀，Mattermost 上也跟著改。同一個頻道裡更早的訊息會一起變成已讀。",
        },
    ];

    /// <inheritdoc />
    public async Task TestConnectionAsync(FieldValues values, CancellationToken ct) =>
        await UseSignedInAsync(values, (api, token) => api.GetMeAsync(token), ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (fieldKey != "quietChannels") throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        return await UseSignedInAsync(values, ListChannelChoicesAsync, ct);
    }

    /// <inheritdoc />
    public async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        try
        {
            return await _files.UseAsync(values, api => api.SaveFileAsync(reference, destination, ct), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && MattermostErrors.Describe(ex) is { } reason)
        {
            throw new PluginUnreachableException(reason, ex);
        }
    }

    /// <inheritdoc />
    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        using var api = await MattermostApiFactory.ConnectAsync(context.Values.Url("server"), _createHandler(), ct);
        await new MattermostRunner(api, _events, _tokens, _time, _unsynced).RunAsync(context, ct);
    }

    // 不跟著轉址，不然密碼會被送到使用者沒輸入過的網址。不留 cookie，登入只用 token，檔案轉到別的主機時才不會跟著送
    internal static HttpClientHandler CreateHandler() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };

    private static async Task<IReadOnlyList<FieldChoice>> ListChannelChoicesAsync(IMattermostApi api, CancellationToken ct)
    {
        var channels = (await api.GetMyChannelsAsync(ct)).Where(c => c.Type is "O" or "P").ToList();

        // 只有「同名而且在不同團隊」才要加團隊名稱，不然每個選項都多一段字
        var duplicated = channels.GroupBy(c => c.DisplayName)
            .Where(g => g.Select(c => c.TeamId).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        var teams = duplicated.Count > 0 ? (await api.GetTeamsAsync(ct)).ToDictionary(t => t.Id) : [];

        string TeamLabel(Channel channel) =>
            duplicated.Contains(channel.DisplayName) && teams.TryGetValue(channel.TeamId, out var team)
                ? (team.DisplayName.Length > 0 ? team.DisplayName : team.Name)
                : "";

        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo("zh-TW"), ignoreCase: true);
        return
        [
            .. channels
                .Select(c => (Channel: c, Team: TeamLabel(c)))
                .OrderBy(x => x.Channel.DisplayName, comparer)
                .ThenBy(x => x.Team, comparer)
                .Select(x => new FieldChoice(x.Channel.Id, x.Team.Length > 0 ? $"{x.Channel.DisplayName}（{x.Team}）" : x.Channel.DisplayName)),
        ];
    }

    private async Task<IMattermostApi> SignInAsync(FieldValues values, CancellationToken ct)
    {
        var api = await MattermostApiFactory.ConnectAsync(values.Url("server"), _createHandler(), ct);
        try
        {
            await api.SignInAsync(values.Text("account"), values.Secret("password") ?? "", ct);
            return api;
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    // 只登入、做一件事、登出。不連 WebSocket，也不留 token
    private async Task<T> UseSignedInAsync<T>(FieldValues values, Func<IMattermostApi, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var api = await SignInAsync(values, ct);

        T result;
        try
        {
            result = await action(api, ct);
        }
        catch
        {
            await TrySignOutAsync(api, ct);
            throw;
        }

        await api.SignOutAsync(ct);
        return result;
    }

    // 登出失敗不能蓋掉原本的錯誤，使用者要看到的是原本那個
    private static async Task TrySignOutAsync(IMattermostApi api, CancellationToken ct)
    {
        try
        {
            await api.SignOutAsync(ct);
        }
        catch (Exception ex) when (ex is PluginUnreachableException or MattermostUnauthorizedException or OperationCanceledException)
        {
        }
    }
}
