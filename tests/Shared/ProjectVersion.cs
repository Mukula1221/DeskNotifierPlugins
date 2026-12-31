using System.Xml.Linq;

namespace DeskNotifier.Plugins;

/// <summary>讀插件 .csproj 裡寫的 &lt;Version&gt;。</summary>
internal static class ProjectVersion
{
    /// <param name="project">src 底下的專案名稱，例如 Mattermost。</param>
    /// <returns>.csproj 寫的版本，沒寫的話是 null。</returns>
    public static Version? Of(string project)
    {
        var file = Path.Combine(RepositoryRoot(), "src", project, project + ".csproj");
        var version = XDocument.Load(file).Descendants("Version").SingleOrDefault()?.Value;
        return version is null ? null : Version.Parse(version);
    }

    // 編譯時用 PathMap 改掉了原始碼路徑，CallerFilePath 拿不到真的資料夾，所以從執行檔的位置往上找
    /// <summary>這個 repo 的根目錄。</summary>
    internal static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "DeskNotifier.Plugins.slnx"))) return folder.FullName;
        }

        throw new InvalidOperationException($"從 {AppContext.BaseDirectory} 往上找不到 DeskNotifier.Plugins.slnx");
    }
}
