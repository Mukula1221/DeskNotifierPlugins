using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitHub.Api;

internal static class GitHubErrors
{
    /// <summary>不是成功的回應就丟出使用者看得懂的原因。GitHub 回的內容不放進訊息。</summary>
    public static void ThrowIfFailed(RestReply reply)
    {
        if (reply.IsOk) return;
        if (IsRateLimited(reply)) throw new PluginUnreachableException("查詢次數太多，晚一點會自動再試");
        reply.ThrowIfHostProblem();
        throw reply switch
        {
            { Code: 401 } => new PluginSignInException("Token 不對或已經過期，請重新輸入"),
            { Code: 403 } when reply.Header("X-GitHub-SSO")?.StartsWith("required", StringComparison.OrdinalIgnoreCase) == true
                => new PluginUnreachableException("這把 token 還沒授權給組織，到 GitHub 的 token 頁面按「Configure SSO」"),

            // GitHub 每個回應都會寫 token 有哪些權限
            { Code: 403 } when reply.Header("X-OAuth-Scopes") is { } scopes && !scopes.Split(',', StringSplitOptions.TrimEntries).Any(s => s is "notifications" or "repo")
                => new PluginSignInException("這把 token 的權限不夠，要勾 notifications"),
            _ => new PluginUnreachableException($"GitHub 不讓這把 token 查詢（HTTP {reply.Code}）"),
        };
    }

    // 超過次數時，GitHub 有時回 429，有時回 403 加這兩個標頭的其中一個
    private static bool IsRateLimited(RestReply reply) =>
        reply.Code == 429 || (reply.Code == 403 && (reply.Header("X-RateLimit-Remaining") == "0" || reply.Header("Retry-After") is not null));
}
