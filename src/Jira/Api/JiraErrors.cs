using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Jira.Api;

internal static class JiraErrors
{
    /// <summary>不是成功的回應就丟出使用者看得懂的原因。Jira 回的內容不放進訊息。</summary>
    /// <param name="isSigningIn">「我是誰」這種沒登入就一定不給看的，403 也算登入失敗。</param>
    public static void ThrowIfFailed(RestReply reply, SignInKind kind, bool isSigningIn = false)
    {
        if (reply.IsOk) return;
        reply.ThrowIfHostProblem();
        if (IsLocked(reply)) throw new PluginSignInException("登入失敗太多次，先用瀏覽器登入一次 Jira，再回來重新輸入密碼");
        if (RefusesPasswords(reply)) throw new PluginSignInException("這台 Jira 停用了帳號密碼，登入方式請改選「Token」");
        if (LacksScope(reply)) throw new PluginSignInException("這把 API token 的權限不夠，要勾 read:jira-work 和 read:jira-user");
        if (reply.Code == 401 || (isSigningIn && reply.Code == 403))
        {
            throw new PluginSignInException(kind switch
            {
                SignInKind.Token => "Token 不對或已經過期，請重新輸入",
                SignInKind.Cloud => "Email 或 API token 不對，或 API token 已經過期",
                _ => "帳號或密碼錯誤",
            });
        }

        throw new PluginUnreachableException(reply.Code == 403 ? "Jira 不讓這個帳號查詢，請先用瀏覽器登入看看" : $"Jira 拒絕了要求（HTTP {reply.Code}）");
    }

    /// <summary>只有這張單查不到，其他的照樣可以查。500 也算：有的單裝了壞掉的外掛，一查就錯。</summary>
    public static bool IsHidden(RestReply reply) => reply.IsTooLarge || reply.Code is 404 or 410 or 500 || (reply.Code == 403 && !IsLocked(reply) && !RefusesPasswords(reply));

    // 11 版預設停用帳號密碼，8.16 以後管理員也可以自己關。狀態碼跟沒有權限一樣是 403，只有內容看得出來
    private static bool RefusesPasswords(RestReply reply) => reply.Body.Contains("Basic Authentication has been disabled", StringComparison.OrdinalIgnoreCase);

    // 雲端版有選 scopes 的 token 才會這樣。狀態碼跟 token 不對一樣是 401
    private static bool LacksScope(RestReply reply) => reply.Body.Contains("scope does not match", StringComparison.OrdinalIgnoreCase);

    // 密碼錯太多次，Jira 要求輸入驗證碼
    private static bool IsLocked(RestReply reply) =>
        reply.Header("X-Seraph-LoginReason")?.Contains("AUTHENTICATION_DENIED", StringComparison.Ordinal) == true
        || reply.Header("X-Authentication-Denied-Reason")?.Contains("CAPTCHA", StringComparison.Ordinal) == true;
}
