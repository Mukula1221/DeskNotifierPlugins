using System.Diagnostics;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Rules;

namespace DeskNotifier.Plugins.Mattermost.Tests.Rules;

public class MentionDetectorTests
{
    private static Me Ming(string firstName = "小明", string[]? keys = null, bool firstNameCounts = false) =>
        new("u1", "ming", firstName, "王", "", new MentionSettings(keys ?? [], firstNameCounts, true));

    private static bool Mentions(string message, Me me, bool channelWideAllowed = true) =>
        MentionDetector.MentionsMe(message, me, channelWideAllowed);

    // 整合程式的卡片可以有 80 萬個字，每一段都要找有沒有提到自己
    [Theory]
    [InlineData("", "[")]
    [InlineData("", "![")]
    [InlineData("", "[a](")]
    [InlineData("a", ".")]
    public void HugeCards_AreSearchedQuickly(string start, string repeated)
    {
        var text = start + string.Concat(Enumerable.Repeat(repeated, 800_000 / repeated.Length)) + " @ming";
        var watch = Stopwatch.StartNew();

        Assert.True(Mentions(text, Ming()));

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("@ming....", true)]
    [InlineData("@ming-_:.", true)]
    [InlineData("@mingg....", false)]
    [InlineData("@min....", false)]
    public void Username_WithTrailingPunctuation(string message, bool expected) => Assert.Equal(expected, Mentions(message, Ming()));

    [Theory]
    [InlineData("@ming 幫我看一下", true)]
    [InlineData("@MING 幫我看一下", true)]
    [InlineData("@ming. 好了", true)]
    [InlineData("@ming: 好了", true)]
    [InlineData("@ming，請看", true)]
    [InlineData("看一下.@ming", true)]
    [InlineData("**@ming**", true)]
    [InlineData("> @ming", true)]
    [InlineData("### @ming", true)]
    [InlineData("寄到 ming@example.com", false)]
    [InlineData("@mingwang 你好", false)]
    [InlineData("@ming-wang 你好", false)]
    [InlineData("`@ming`", false)]
    [InlineData("```\n@ming\n```", false)]
    [InlineData("~~~\n@ming\n~~~", false)]
    [InlineData("    @ming", false)]
    [InlineData("文字\n    @ming", true)]
    [InlineData("`沒有成對 @ming", true)]
    [InlineData("[連結](https://example.com/@ming)", false)]
    [InlineData("https://example.com/@ming", false)]
    [InlineData("請看https://example.com/@ming", false)]
    [InlineData("請看www.example.com/@ming", false)]
    [InlineData("[foo](this \"shouldn't mention @ming at all\")", false)]
    [InlineData("[@ming](https://example.com)", true)]
    [InlineData(":ming:", false)]
    public void Username(string message, bool expected) =>
        Assert.Equal(expected, Mentions(message, Ming()));

    [Fact]
    public void CodeBlockEnds_TextAfterItCounts() =>
        Assert.True(Mentions("```\n@ming\n```\n@ming 你看", Ming()));

    [Fact]
    public void CustomKeyword_MatchesWholeWordForAscii()
    {
        var me = Ming(keys: ["deploy"]);
        Assert.True(Mentions("今晚 deploy 了", me));
        Assert.True(Mentions("Deploy:", me));
        Assert.False(Mentions("redeploy 了", me));
    }

    [Fact]
    public void CustomKeyword_NonAsciiMatchesInsideWord()
    {
        // 筆記步驟 3 的第 2.6 點：含非 ASCII 的關鍵字，字裡包含就算
        var me = Ming(keys: ["上線"]);
        Assert.True(Mentions("今晚上線", me));
        Assert.False(Mentions("今晚下線", me));
    }

    [Fact]
    public void OtherUsersAtWord_StillMatchesNonAsciiKeyword() =>
        Assert.True(Mentions("@john今晚上線", Ming(keys: ["上線"])));

    [Fact]
    public void OtherUsersAtWord_StillMatchesNonAsciiFirstName() =>
        Assert.True(Mentions("@小明", Ming(firstName: "小明", firstNameCounts: true)));

    [Fact]
    public void AtAllGluedToText_MatchesNonAsciiKeywordEvenWhenChannelWideNotAllowed() =>
        Assert.True(Mentions("@all今晚上線", Ming(keys: ["上線"]), channelWideAllowed: false));

    [Fact]
    public void ChineseRightAfterMyUsername_IsNotAMention() =>
        Assert.False(Mentions("@ming的報告", Ming()));

    // 筆記第 1 題的推論表：字先被空白切開，含空白的關鍵字永遠比不中
    [Fact]
    public void CustomKeyword_WithSpace_NeverMatches() =>
        Assert.False(Mentions("project x 上線了", Ming(keys: ["project x"])));

    [Fact]
    public void FirstName_NonAscii_MatchesInsideSentence() =>
        Assert.True(Mentions("請小明看一下", Ming(firstName: "小明", firstNameCounts: true)));

    [Fact]
    public void CustomKeyword_IsCaseInsensitive() =>
        Assert.True(Mentions("DEPLOY", Ming(keys: ["Deploy"])));

    [Fact]
    public void FirstName_CountsOnlyWhenEnabled()
    {
        Assert.False(Mentions("小明 你好", Ming(firstNameCounts: false)));
        Assert.True(Mentions("小明 你好", Ming(firstNameCounts: true)));
    }

    [Fact]
    public void FirstName_EmptyNeverCounts() =>
        Assert.False(Mentions("你好", Ming(firstName: "", firstNameCounts: true)));

    [Fact]
    public void FirstName_WithUppercase_MustMatchExactly()
    {
        var me = Ming(firstName: "Ming", firstNameCounts: true);
        Assert.False(Mentions("ming please", me));
        Assert.True(Mentions("Ming please", me));
    }

    [Fact]
    public void FirstName_AllLowercase_MatchesAnyCase()
    {
        var me = Ming(firstName: "ming", firstNameCounts: true);
        Assert.True(Mentions("Ming please", me));
        Assert.True(Mentions("MING please", me));
    }

    [Theory]
    [InlineData("@channel 開會了")]
    [InlineData("@all 開會了")]
    [InlineData("@here 開會了")]
    [InlineData("@HERE 開會了")]
    [InlineData("!@here!")]
    [InlineData("\"@channel\"")]
    public void ChannelWide_FollowsSetting(string message)
    {
        Assert.True(Mentions(message, Ming(), channelWideAllowed: true));
        Assert.False(Mentions(message, Ming(), channelWideAllowed: false));
    }

    [Theory]
    [InlineData("`@channel`")]
    [InlineData(":@here:")]
    [InlineData("```\n@all\n```")]
    public void ChannelWide_InsideCodeOrEmoji_NeverCounts(string message) =>
        Assert.False(Mentions(message, Ming(), channelWideAllowed: true));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    public void EmptyMessage_IsNotAMention(string message) =>
        Assert.False(Mentions(message, Ming(firstNameCounts: true, keys: ["上線"])));
}
