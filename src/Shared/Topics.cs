using System.Text.Json;
using DeskKit.Forms;

namespace DeskNotifier.Plugins;

/// <summary>「要通知的事」的一個選項。</summary>
/// <param name="Key">存進設定的值，發布後不能改。</param>
/// <param name="IsOn">預設要不要通知。</param>
internal sealed record Topic<T>(T Value, string Key, string Label, bool IsOn);

/// <summary>勾選清單的設定欄位，例如「要通知的事」。以後要加新的一項時，做成現有選項的子項目，原本勾著的人才會繼續收到。</summary>
internal sealed class TopicList<T>(string key, string label, params Topic<T>[] topics) where T : struct, Enum
{
    public SettingField Field { get; } = new(key, label, FieldKind.MultiChoice)
    {
        Default = JsonSerializer.Serialize(topics.Where(t => t.IsOn).Select(t => t.Key)),
        Choices = [.. topics.Select(t => new FieldChoice(t.Key, t.Label))],
    };

    public IReadOnlySet<T> Read(FieldValues values)
    {
        var chosen = values.List(Field.Key).ToHashSet();
        return topics.Where(t => chosen.Contains(t.Key)).Select(t => t.Value).ToHashSet();
    }
}
