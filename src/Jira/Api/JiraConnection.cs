using System.Net.Http.Headers;
using System.Text;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Api;

/// <summary>設定欄位「登入方式」。</summary>
internal enum SignInKind
{
    Password,
    /// <summary>自架版 8.14 以後的 Personal Access Token。</summary>
    Token,
    /// <summary>雲端版的 email 和 API token。</summary>
    Cloud,
}

/// <param name="Account">帳號，雲端版是 email。用 Token 登入時是空字串。</param>
internal sealed record JiraSignIn(SignInKind Kind, string Account, string Secret)
{
    public void Apply(HttpRequestMessage request) => request.Headers.Authorization = Kind == SignInKind.Token
        ? new AuthenticationHeaderValue("Bearer", Secret)
        : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Account}:{Secret}")));

    /// <summary>刻意不列出密碼，不小心寫進 log 才不會洩漏。</summary>
    public override string ToString() => $"JiraSignIn（{Kind}）";
}

internal static class JiraConnection
{
    // Personal Access Token 從 8.14 開始有
    private static readonly Version FirstWithTokens = new(8, 14);

    /// <summary>找到 Jira、看是哪一種，再確認登入方式選對了。這時候還沒登入。</summary>
    /// <param name="address">使用者填的網址，後面可以帶單號或看板。</param>
    /// <param name="handler">失敗時也會關掉。</param>
    /// <exception cref="PluginSignInException">登入方式選錯了，密碼沒有送出去。</exception>
    public static async Task<IJiraApi> ConnectAsync(Uri address, JiraSignIn signIn, HttpMessageHandler handler, TimeProvider time, CancellationToken ct)
    {
        var rest = new RestClient(handler, "連不到主機，請確認有沒有連上公司網路或 VPN", time);
        try
        {
            ServerInfo? info = null;
            var server = await rest.FindServerAsync(address, "rest/api/2/serverInfo", IsJira, "這個網址不是 Jira", ct);
            if (info is not null && FindProblem(info, signIn.Kind) is { } problem) throw new PluginSignInException(problem);
            return info is { IsCloud: true } ? new CloudJiraApi(rest, server, info.Version, signIn) : new ServerJiraApi(rest, server, info?.Version ?? "", signIn);

            bool IsJira(RestReply reply)
            {
                using var doc = reply.IsOk ? reply.TryParse() : null;
                if (doc is not null && doc.RootElement.Text("version") is { Length: > 0 } version && doc.RootElement.Text("baseUrl").Length > 0)
                {
                    var numbers = doc.RootElement.List("versionNumbers").Select(n => n.TryGetInt32(out var number) ? number : 0).ToList();

                    // 6.3 沒有 deploymentType，那時候只有自架版
                    info = new ServerInfo(version, new Version(numbers.ElementAtOrDefault(0), numbers.ElementAtOrDefault(1)), doc.RootElement.Text("deploymentType") == "Cloud");
                    return true;
                }

                // 不讓沒登入的人看版本。Jira 每個回應都有這個標頭
                return reply.Code is 401 or 403 && reply.Header("X-AREQUESTID") is not null;
            }
        }
        catch
        {
            rest.Dispose();
            throw;
        }
    }

    private static string? FindProblem(ServerInfo info, SignInKind kind) => (info.IsCloud, kind) switch
    {
        (true, not SignInKind.Cloud) => "這是雲端版的 Jira，登入方式請改選「雲端版」",
        (false, SignInKind.Cloud) => $"這台是自己架的 Jira，登入方式請改選「帳號密碼」{(info.Number >= FirstWithTokens ? "或「Token」" : "")}",
        (false, SignInKind.Token) when info.Number < FirstWithTokens => $"這台 Jira 是 {info.Number} 版，沒有 Token，登入方式請改選「帳號密碼」",
        _ => null,
    };

    private sealed record ServerInfo(string Version, Version Number, bool IsCloud);
}
