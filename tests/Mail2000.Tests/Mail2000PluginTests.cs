using DeskKit.Forms;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class Mail2000PluginTests
{
    [Fact]
    public void Fields_MatchTheDesign()
    {
        var fields = new Mail2000Plugin().Fields;
        Assert.Equal(["server", "account", "password", "interval", "skipFolders"], fields.Select(f => f.Key));

        var server = fields[0];
        Assert.Equal("信箱網址", server.Label);
        Assert.Equal(FieldKind.Url, server.Kind);
        Assert.True(server.IsRequired);
        Assert.False(server.IsIdentity);
        Assert.Equal("填你平常打開 Mail2000 網頁的網址。", server.Help);

        var account = fields[1];
        Assert.Equal("帳號", account.Label);
        Assert.Equal(FieldKind.Text, account.Kind);
        Assert.True(account.IsRequired);
        Assert.True(account.IsIdentity);

        var password = fields[2];
        Assert.Equal("密碼", password.Label);
        Assert.Equal(FieldKind.Secret, password.Kind);
        Assert.True(password.IsRequired);
        Assert.False(password.IsIdentity);

        var interval = fields[3];
        Assert.Equal("多久查一次", interval.Label);
        Assert.Equal(FieldKind.Choice, interval.Kind);
        Assert.True(interval.IsRequired);
        Assert.Equal("1", interval.Default);
        Assert.Equal([("1", "每 1 分鐘"), ("5", "每 5 分鐘")], interval.Choices.Select(c => (c.Value, c.Label)));

        var skip = fields[4];
        Assert.Equal("不用跳通知的資料夾", skip.Label);
        Assert.Equal(FieldKind.MultiChoice, skip.Kind);
        Assert.True(skip.LoadsChoices);
        Assert.False(skip.IsRequired);
    }

    [Fact]
    public void Info_MatchesTheDesign()
    {
        var info = new Mail2000Plugin().Info;
        Assert.Equal("mail2000", info.Id);
        Assert.Equal("Mail2000", info.Name);
        Assert.Equal("收件夾和你自己建的資料夾有新信時跳通知。", info.Description);
        Assert.Equal(new Version(0, 1, 0), info.Version);
        Assert.Equal(new Version(0, 1, 0), info.MinimumHostVersion);
    }

    [Fact] public void Description_PassesTheContractChecks() => PluginContractChecks.CheckDescription(new Mail2000Plugin());

    [Theory, InlineData("1", 1), InlineData("5", 5), InlineData("", 1), InlineData("30", 1)]
    public void Interval_IsOneOrFiveMinutes(string value, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), GetInterval(new FieldValues(new Dictionary<string, string> { ["interval"] = value }, _ => null)));

    // GetInterval 是 protected，用 reflection 呼叫，plugin 才能維持 sealed
    private static TimeSpan GetInterval(FieldValues values) =>
        (TimeSpan)typeof(Mail2000Plugin).GetMethod("GetInterval", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(new Mail2000Plugin(), [values])!;
}
