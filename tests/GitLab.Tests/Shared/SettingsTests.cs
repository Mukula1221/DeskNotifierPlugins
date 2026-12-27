using DeskKit.Forms;

namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class SettingsTests
{
    private static FieldValues Values(params (string Key, string Value)[] values) => new(values.ToDictionary(v => v.Key, v => v.Value), _ => null);

    private static ProjectFilter Filter(string mode, string list) => ProjectFilter.From(Values(("projects", mode), (mode == "only" ? "onlyProjects" : "exceptProjects", list)));

    [Theory, InlineData("all"), InlineData("")]
    public void Filter_All_AllowsEverything(string mode) => Assert.True(ProjectFilter.From(Values(("projects", mode))).Allows("shop/web"));

    [Fact]
    public void Filter_Only_AllowsTheChosen()
    {
        var filter = Filter("only", """["shop/web"]""");

        Assert.True(filter.Allows("shop/web"));
        Assert.False(filter.Allows("shop/api"));
        Assert.False(filter.Allows("shop/web-old"));

        // 不屬於任何專案的事，例如 SSH key 快到期
        Assert.False(filter.Allows(""));
    }

    [Fact]
    public void Filter_Except_AllowsTheRest()
    {
        var filter = Filter("except", """["shop/web"]""");

        Assert.False(filter.Allows("shop/web"));
        Assert.True(filter.Allows("shop/api"));
        Assert.True(filter.Allows(""));
    }

    // 勾了群組，底下的專案和以後新建的都算
    [Fact]
    public void Filter_GroupCoversProjectsBelow()
    {
        var filter = Filter("except", """["shop"]""");

        Assert.False(filter.Allows("shop/new/thing"));
        Assert.True(filter.Allows("shopping/web"));
    }

    [Fact]
    public void Filter_IgnoresCase() => Assert.True(Filter("only", """["Shop/Web"]""").Allows("shop/web"));

    [Fact]
    public void Filter_Fields_ShowTheListOnlyWhenNeeded()
    {
        var fields = ProjectFilter.Fields("專案", "專案");

        Assert.Equal(["projects", "onlyProjects", "exceptProjects"], fields.Select(f => f.Key));
        Assert.Equal(("專案", "all", true), (fields[0].Label, fields[0].Default, fields[0].IsRequired));
        Assert.Equal(["全部", "只有勾選的專案", "除了勾選的專案"], fields[0].Choices.Select(c => c.Label));
        Assert.Equal(new FieldCondition("projects", "only"), fields[1].VisibleWhen);
        Assert.Equal(new FieldCondition("projects", "except"), fields[2].VisibleWhen);

        // 選了「只有勾選的」卻一個都沒勾，就什麼都收不到，所以不給存
        Assert.True(fields[1].IsRequired);
        Assert.False(fields[2].IsRequired);
        Assert.All(fields.Skip(1), f => Assert.True(f.LoadsChoices && ProjectFilter.Owns(f.Key)));
    }

    [Fact]
    public void Tree_PutsProjectsUnderTheirGroups()
    {
        var choices = ProjectFilter.Tree([("shop/web", "商店 / 網站"), ("lab/try", ""), ("shop/tools/cli", "商店 / 工具 / cli")]);

        Assert.Equal(
            [("lab", "lab", null), ("lab/try", "try", "lab"), ("shop", "商店", null), ("shop/tools", "工具", "shop"), ("shop/tools/cli", "cli", "shop/tools"), ("shop/web", "網站", (string?)"shop")],
            choices.Select(c => (c.Value, c.Label, c.Parent)));
    }

    private enum Color { Red, Blue }

    private static readonly TopicList<Color> Topics = new("topics", "要通知的事", new(Color.Red, "red", "紅色", IsOn: true), new(Color.Blue, "blue", "藍色", IsOn: false));

    [Fact]
    public void Topics_FieldListsThem_AndChecksTheDefaults()
    {
        var field = Topics.Field;

        Assert.Equal(("topics", "要通知的事", FieldKind.MultiChoice, """["red"]"""), (field.Key, field.Label, field.Kind, field.Default));
        Assert.Equal([("red", "紅色"), ("blue", "藍色")], field.Choices.Select(c => (c.Value, c.Label)));
        Assert.False(field.LoadsChoices);
    }

    [Theory]
    [InlineData("""["blue"]""", "Blue")]
    [InlineData("""["blue","以後才有的"]""", "Blue")]
    [InlineData("[]", "")]
    public void Topics_Read(string saved, string expected) => Assert.Equal(expected, string.Join(",", Topics.Read(Values(("topics", saved)))));
}
