using System.Text.RegularExpressions;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Api;

internal static partial class GitLabErrors
{
    /// <summary>不是成功的回應就丟出使用者看得懂的原因。GitLab 回的內容不放進訊息，那裡面什麼都可能有。</summary>
    /// <param name="scope">token 的權限不夠時，告訴使用者要勾哪一個。</param>
    public static void ThrowIfFailed(RestReply reply, string scope = "read_api")
    {
        if (reply.IsOk) return;
        reply.ThrowIfHostProblem();
        throw reply.Code switch
        {
            401 => new PluginSignInException("Token 不對或已經過期，請重新輸入"),
            403 when IsScopeProblem(reply) => new PluginSignInException(MissingPermissions(reply) is { } names
                ? $"這把 token 少了權限：{names}。到 GitLab 的 Personal access tokens 補上"
                : $"這把 token 的權限不夠，要勾 {scope}"),
            403 => new PluginUnreachableException("GitLab 不讓這個帳號查詢，請先用瀏覽器登入看看"),
            _ => new PluginUnreachableException($"GitLab 拒絕了要求（HTTP {reply.Code}）"),
        };
    }

    /// <summary>
    /// 被刪掉、沒有權限，或專案沒有打開那個功能。token 的權限不夠不算，那個要告訴使用者。
    /// 500 也算：專案很大時 GitLab 會查到逾時。502、503 是整台主機的問題，不算。
    /// </summary>
    public static bool IsHidden(RestReply reply) => reply.Code is 404 or 500 || (reply.Code == 403 && !IsScopeProblem(reply));

    private static bool IsScopeProblem(RestReply reply)
    {
        using var doc = reply.TryParse();
        return doc?.RootElement.Text("error") is "insufficient_scope" or "insufficient_granular_scope";
    }

    // 新版可以只給部分權限的 token，GitLab 會在中括號裡寫少了哪些。只取看起來像權限名稱的字
    private static string? MissingPermissions(RestReply reply)
    {
        using var doc = reply.TryParse();
        var match = Permissions().Match(doc?.RootElement.Text("error_description") ?? "");
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"permissions: \[([A-Za-z][A-Za-z :,/_-]{0,200})\]")]
    private static partial Regex Permissions();
}
