# desk-notifier-plugins

Desk Notifier 的插件放在這個 repo。每個插件是 `src` 底下的一個資料夾，目前只有 Mattermost。

## 資料夾位置

這個 repo 編譯時會用到 `desk-notifier` 和 `deskkit` 的程式，三個資料夾要放在同一層：

```
Deskkit/
  desk-notifier/
  deskkit/
  desk-notifier-plugins/
```

少了其中一個，編譯一開始就會停下來，並說缺哪一個。

## 測試

在 `desk-notifier-plugins` 執行：

```
dotnet test DeskNotifier.Plugins.slnx
```

## 打包

在 `desk-notifier-plugins` 執行：

```
dotnet run --project ../desk-notifier/src/DeskNotifier.PluginPack -- src/Mattermost/Mattermost.csproj --output artifacts
```

`artifacts` 資料夾裡會多一個 `.dnplugin` 檔。打包時會載入插件做檢查，插件的介紹或設定欄位不合規定，這一步會失敗。

## 驗收

Mattermost 插件要用真的 Mattermost 驗收，步驟寫在 `desk-notifier` repo 的 `docs/stage3-mattermost-acceptance.md`。
