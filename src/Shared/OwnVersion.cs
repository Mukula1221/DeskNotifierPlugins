namespace DeskNotifier.Plugins;

/// <summary>
/// 插件自己的版本，寫在各自 .csproj 的 &lt;Version&gt;。
/// 放在插件 repo，不放進 PluginSdk：跑起來用的是主程式那一份 PluginSdk，舊版主程式沒有新加的方法，插件就載入不了。
/// </summary>
internal static class OwnVersion
{
    /// <returns>前三段，例如 0.3.0。組件版本是四段，直接用的話插件檔名和畫面都會多一段 .0。</returns>
    public static Version Of(Type type)
    {
        var version = type.Assembly.GetName().Version ?? throw new InvalidOperationException($"{type.Assembly.GetName().Name} 沒有版本");
        return new Version(version.Major, version.Minor, version.Build);
    }
}
