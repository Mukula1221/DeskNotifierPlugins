using System.Text.Json;

namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class JsonReadTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Values_AreRead()
    {
        var json = Parse("""{"name":"ming","id":42,"on":true,"in":{"b":"x"},"list":[1,2]}""");

        Assert.Equal(("ming", 42L, true, "x", 2), (json.Text("name"), json.Number("id"), json.Flag("on"), json.Child("in").Text("b"), json.List("list").Count()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"x":null}""")]
    [InlineData("""{"x":[]}""")]
    [InlineData("[]")]
    [InlineData("3")]
    public void MissingOrOfAnotherType_IsEmpty(string text)
    {
        var json = Parse(text);

        Assert.Equal(("", 0L, false, null, "", 0), (json.Text("x"), json.Number("x"), json.Flag("x"), json.Time("x"), json.Child("x").Text("y"), json.Child("x").List("y").Count()));
        Assert.Empty(default(JsonElement).List("x"));
    }

    // 只有一半的 surrogate，JsonDocument 不會擋，GetString 才丟例外。有人故意寫這種留言時，不能讓整輪失敗
    [Fact]
    public void Text_BrokenSurrogate_IsEmpty() => Assert.Equal("", Parse("""{"x":"\ud800"}""").Text("x"));

    [Theory]
    [InlineData("2016-06-17T07:52:35.225Z", "2016-06-17T07:52:35.225+00:00")]
    [InlineData("2026-12-27T10:00:00.000+0800", "2026-12-27T10:00:00.000+08:00")]
    [InlineData("2026-12-27T10:00:00-07:00", "2026-12-27T10:00:00.000-07:00")]
    public void Time_AcceptsEveryServicesFormat(string written, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), Parse($$"""{"x":"{{written}}"}""").Time("x"));

    [Fact]
    public void Time_NotATime_IsNull() => Assert.Null(Parse("""{"x":"昨天"}""").Time("x"));

    [Theory, InlineData("12", 12), InlineData("abc", 0)]
    public void Number_AcceptsTextFromOlderServers(string written, long expected) => Assert.Equal(expected, Parse($$"""{"x":"{{written}}"}""").Number("x"));
}
