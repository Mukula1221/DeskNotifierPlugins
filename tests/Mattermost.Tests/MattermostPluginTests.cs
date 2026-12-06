using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.Mattermost.Tests;

public class MattermostPluginTests
{
    [Fact] public void Description_PassesContractChecks() => PluginContractChecks.CheckDescription(new MattermostPlugin());

    [Fact] public void Fields_AreTheAgreedKeysInOrder() =>
        Assert.Equal(["server", "account", "password", "threads", "channels"], new MattermostPlugin().Fields.Select(f => f.Key));

    [Fact] public void Account_IsIdentityAndWarnsAboutOnlineStatus()
    {
        var account = new MattermostPlugin().Fields.Single(f => f.Key == "account");
        Assert.True(account.IsIdentity);
        Assert.Equal("工具開著時，Mattermost 會顯示你在線上。手機推播設成只有離線時才推，就會收不到。", account.Help);
    }

    [Fact] public void Threads_IsOnByDefault() => Assert.Equal("true", new MattermostPlugin().Fields.Single(f => f.Key == "threads").Default);

    // 設計文件第 10 節：插件只能參考 PluginSdk
    [Fact] public void Plugin_ReferencesOnlyTheSdkAndDotNet()
    {
        var names = typeof(MattermostPlugin).Assembly.GetReferencedAssemblies().Select(a => a.Name!);
        Assert.All(names, n => Assert.True(
            n is "DeskNotifier.PluginSdk" or "DeskKit.Forms" || n.StartsWith("System") || n is "netstandard" or "mscorlib", n));
    }
}
