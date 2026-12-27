namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class ContentsTests
{
    private readonly List<string> _logs = [];

    [Fact]
    public void Convert_Works_LogsNothing()
    {
        Assert.Equal("轉好的", Contents.Convert(() => "轉好的", () => "原本的", _logs.Add));
        Assert.Empty(_logs);
    }

    // 例外的訊息可能有留言的內容，使用者會把 log 傳給別人
    [Fact]
    public void Convert_Fails_UsesTheFallback_AndLogsOnlyTheKindOfError()
    {
        Assert.Equal("原本的", Contents.Convert(() => throw new FormatException("留言的內容"), () => "原本的", _logs.Add));
        Assert.Equal(["一則內容轉換不了：FormatException"], _logs);
    }
}
