# desk-notifier-plugins

Desk Notifier 的插件放在這個 repo。每個插件是 `src` 底下的一個資料夾，目前有 Mattermost 和 Mail2000。

## 資料夾位置

這個 repo 編譯時會用到 `desk-notifier` 和 `deskkit` 的程式，三個資料夾要放在同一層：

```
Deskkit/
  desk-notifier/
  deskkit/
  desk-notifier-plugins/
```

GitHub 上的名稱和資料夾名稱不一樣，下載時要指定資料夾：

```bash
git clone https://github.com/Mukula1221/DeskKit.git deskkit
git clone https://github.com/Mukula1221/DeskNotifier.git desk-notifier
git clone https://github.com/Mukula1221/DeskNotifierPlugins.git desk-notifier-plugins
```

少了其中一個，編譯一開始就會停下來，並說缺哪一個。

## 測試

在 `desk-notifier-plugins` 執行：

```
dotnet test DeskNotifier.Plugins.slnx
```

## 版本號

每個插件的版本寫在自己的 `.csproj`，例如 `src/Mattermost/Mattermost.csproj` 的 `<Version>0.3.0</Version>`。插件的 `Info.Version` 讀的就是這個值。

版本號照[語意化版本](https://semver.org/lang/zh-TW/)，規則和主程式一樣：

- 只修問題：加第三碼，例如 0.4.0 → 0.4.1。
- 加功能或改設定欄位：加第二碼，例如 0.4.1 → 0.5.0。
- 舊的設定或檢查點不能直接沿用：加第一碼。1.0.0 之前改成加第二碼，寫進 `CHANGELOG.md`。

改版時一起做這幾件事：

1. 改 `.csproj` 的 `<Version>`，只寫三段，例如 `0.4.0`。
2. 在同一個資料夾的 `CHANGELOG.md` 加一段 `## 0.4.0`，下一行寫這一版改了什麼。發布指令會把這一行放進插件索引，使用者在 Desk Notifier 的「插件」畫面看到的就是這一行。
3. 用到新版主程式才有的功能時，才調高插件程式裡的 `MinimumHostVersion`。

忘了寫 `<Version>` 的話，.NET 會給 `1.0.0`，測試 `Info_VersionIsTheOneInTheProjectFile` 會擋下來。

## 打包

在 `desk-notifier-plugins` 執行：

```
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mattermost/Mattermost.csproj --output artifacts
```

Mail2000 插件打包時，把 `src/Mattermost/Mattermost.csproj` 換成 `src/Mail2000/Mail2000.csproj`。

`artifacts` 資料夾裡會多一個 `.dnplugin` 檔，檔名是「專案名稱-版本」，例如 `Mattermost-0.3.0.dnplugin`。打包時會載入插件做檢查，插件的介紹或設定欄位不合規定，這一步會失敗。

## CI

推上任何分支或開 PR 時，GitHub Actions 在 Windows 和 macOS 各跑一次：

1. 抓 `desk-notifier` 的 `main`，再照 `desk-notifier` 的 `DeskKitVersion` 抓 `deskkit` 同一版的標籤。
2. 編譯，跑全部測試。
3. 只有 Windows：打包每個插件。

打包好的 `.dnplugin` 在那次執行頁面最下面的「Artifacts」，名稱就是檔名。在 Desk Notifier 打開「設定」的開發者選項「允許從檔案安裝沒有簽章的插件」，再到「插件」畫面按「從檔案安裝…」就能裝。這些檔只給驗收用，90 天後會被 GitHub 刪掉。

## 發布

這一版的插件要先用 CI 打包的檔案，在另一台電腦照驗收清單驗過，才發布。

發布會把 `src` 底下所有插件一起打包、簽章，產生 Desk Notifier 檢查更新時讀的插件索引。在 `desk-notifier-plugins` 執行：

```
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- release --plugins . --key D:\keys\desk-notifier-signing.pem --output artifacts\releases
```

- 指令會問金鑰檔的密碼。金鑰檔不能放在任何 git repo 裡。
- 第一次發布、GitHub 上還沒有任何 Release 時，加 `--first`。
- 版本沒變的插件，沿用目前已發布的插件檔。版本變大的插件，`CHANGELOG.md` 一定要有那一版的段落。
- 要從插件索引拿掉一個插件時，加 `--drop <識別碼>`，例如 `--drop mail2000`。
- 做完會印出上傳用的 `gh release create` 指令。指令只印出來，要自己執行。
- 上傳後執行印出來的 `check-published` 指令，確認 GitHub 上的插件索引和插件檔都對。

金鑰怎麼產生、公鑰要貼到哪裡，看 desk-notifier 的 `docs/writing-plugins.md`「發布到插件索引」。

## 驗收

Mattermost 插件要用真的 Mattermost 驗收，步驟寫在 `desk-notifier` repo 的 `docs/stage3-mattermost-acceptance.md`。

Mail2000 插件要用真的 Mail2000 信箱驗收，步驟寫在 `desk-notifier` repo 的 `docs/stage3-mail2000-acceptance.md`。

## 套件

Mattermost 插件沒有用任何套件。表情代碼的對照表 `src/Mattermost/Rules/emoji.tsv` 是從 emoji-datasource 16.0.0 的資料產生的（MIT 授權，授權全文在檔案開頭），只用名稱和碼點，沒有用圖片。Mail2000 插件用 MailKit 連 IMAP（讀信箱的標準通訊協定），MailKit 會一起打進插件檔。
