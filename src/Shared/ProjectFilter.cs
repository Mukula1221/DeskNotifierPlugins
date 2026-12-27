using System.Globalization;
using DeskKit.Forms;

namespace DeskNotifier.Plugins;

/// <summary>設定欄位「專案」：全部、只有勾選的、除了勾選的。勾了群組，底下的專案和以後新建的都算。</summary>
internal sealed class ProjectFilter
{
    private const string ModeKey = "projects";
    private const string OnlyKey = "onlyProjects";
    private const string ExceptKey = "exceptProjects";

    private readonly bool _onlyChosen;
    private readonly IReadOnlyList<string> _chosen;

    private ProjectFilter(bool onlyChosen, IReadOnlyList<string> chosen) => (_onlyChosen, _chosen) = (onlyChosen, chosen);

    /// <param name="label">欄位名稱，例如「專案」。</param>
    /// <param name="noun">接在「勾選的」後面的詞，例如「專案」「 repo」。</param>
    public static IReadOnlyList<SettingField> Fields(string label, string noun) =>
    [
        new(ModeKey, label, FieldKind.Choice)
        {
            IsRequired = true, Default = "all",
            Choices = [new("all", "全部"), new("only", $"只有勾選的{noun}"), new("except", $"除了勾選的{noun}")],
        },
        new(OnlyKey, $"要通知的{noun}", FieldKind.MultiChoice) { IsRequired = true, LoadsChoices = true, VisibleWhen = new(ModeKey, "only") },
        new(ExceptKey, $"不通知的{noun}", FieldKind.MultiChoice) { LoadsChoices = true, VisibleWhen = new(ModeKey, "except") },
    ];

    /// <summary>是不是要從服務載入專案清單的欄位。</summary>
    public static bool Owns(string fieldKey) => fieldKey is OnlyKey or ExceptKey;

    public static ProjectFilter From(FieldValues values) => values.Text(ModeKey) switch
    {
        "only" => new(true, values.List(OnlyKey)),
        "except" => new(false, values.List(ExceptKey)),
        _ => new(false, []),
    };

    /// <param name="path">專案的完整路徑，例如 <c>shop/web</c>。不屬於任何專案的事是空字串。</param>
    public bool Allows(string path) => _chosen.Any(c => Covers(c, path)) == _onlyChosen;

    /// <summary>把專案清單排成群組在上、專案在下的選項。</summary>
    /// <param name="projects">
    /// 專案的完整路徑，和用「 / 」隔開的顯示名稱。名稱的層數和路徑不一樣時（或沒有給），用路徑當名稱。
    /// </param>
    public static IReadOnlyList<FieldChoice> Tree(IEnumerable<(string Path, string Names)> projects)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, names) in projects)
        {
            var parts = path.Split('/');
            var shown = names.Split(" / ");
            for (var depth = 1; depth <= parts.Length; depth++)
                labels.TryAdd(string.Join('/', parts.Take(depth)), shown.Length == parts.Length ? shown[depth - 1] : parts[depth - 1]);
        }

        var byName = StringComparer.Create(CultureInfo.GetCultureInfo("zh-TW"), ignoreCase: true);
        return
        [
            .. labels.OrderBy(l => l.Key, byName)
                .Select(l => new FieldChoice(l.Key, l.Value) { Parent = l.Key.LastIndexOf('/') is > 0 and var at ? l.Key[..at] : null }),
        ];
    }

    // GitLab 和 GitHub 的路徑不分大小寫
    private static bool Covers(string chosen, string path) =>
        path.StartsWith(chosen, StringComparison.OrdinalIgnoreCase) && (path.Length == chosen.Length || path[chosen.Length] == '/');
}
