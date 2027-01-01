# desk-notifier-plugins

Desk Notifier 的插件放在這個 repo。每個插件是 `src` 底下的一個資料夾，目前有 Mattermost、Mail2000、電子郵件（`Email`）、GitLab、Jira 和 GitHub。兩個收信的插件共用 `src/Shared/Mail`，改那裡的程式時，兩個插件都要測。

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
4. 改了通知的寫法、登入方式或 token 的權限時，一起改同一個資料夾的 `preview.json`。使用者安裝之前，在「查看可安裝插件」的小視窗看到的就是這些。格式看 desk-notifier 的 [writing-plugins.md](https://github.com/Mukula1221/DeskNotifier/blob/main/docs/writing-plugins.md#安裝之前的介紹)。

忘了寫 `<Version>` 的話，.NET 會給 `1.0.0`，測試 `Info_VersionIsTheOneInTheProjectFile` 會擋下來。

## 打包

在 `desk-notifier-plugins` 執行：

```
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mattermost/Mattermost.csproj --output artifacts
```

打包其他插件時，把 `src/Mattermost/Mattermost.csproj` 換成那個插件的 `.csproj`，例如 `src/Mail2000/Mail2000.csproj`。

`artifacts` 資料夾裡會多一個 `.dnplugin` 檔，檔名是「專案名稱-版本」，例如 `Mattermost-0.3.0.dnplugin`。打包時會載入插件做檢查，插件的介紹或設定欄位不合規定，這一步會失敗。

## CI

推上任何分支或開 PR 時，GitHub Actions 在 Windows 和 macOS 各跑一次：

1. 抓 `desk-notifier` 的 `main`，再照 `desk-notifier` 的 `DeskKitVersion` 抓 `deskkit` 同一版的標籤。
2. 編譯，跑全部測試。
3. 只有 Windows：查套件的作者有沒有公布新的漏洞，打包每個插件。

打包好的 `.dnplugin` 在那次執行頁面最下面的「Artifacts」，名稱就是檔名。在 Desk Notifier 打開「設定」的開發者選項「允許從檔案安裝沒有簽章的插件」，再到「插件」畫面按「從檔案安裝…」就能裝。這些檔只給驗收用，90 天後會被 GitHub 刪掉。

CI 每天也會在 Windows 自己跑一次，不打包。沒有人改程式的時候，用到的套件公布了漏洞，編譯也會失敗，錯誤代碼是 NU1901 到 NU1904。套件的作者先公布、GitHub 的漏洞資料庫還沒收的，是「套件的作者有沒有公布新的漏洞」失敗，會列出修好的版本和說明的網址。升級那個套件，再發布一次插件。

Dependabot 只檢查 GitHub Actions 的新版。NuGet 套件查不了，因為 Dependabot 看不到旁邊的 `desk-notifier` 和 `deskkit`。想知道哪些套件有新版，自己執行 `dotnet list package --outdated`。

公開的 repo 60 天沒有活動，GitHub 會停掉每天的檢查，要到 Actions 頁面重新打開。

## 發布

這一版的插件要先用 CI 打包的檔案，在另一台電腦照驗收清單驗過，才發布。

發布會把 `src` 底下所有插件一起打包、簽章，產生 Desk Notifier 檢查更新時讀的插件索引，上傳成 GitHub 的 Release。先把 `desk-notifier-plugins` 的 `main` 推上 GitHub，再雙擊旁邊 `desk-notifier` 根目錄的 `release.bat`，選「插件」。在終端機執行也可以：

```powershell
./release.ps1 plugins
```

- 要先裝 GitHub CLI，用 `gh auth login` 登入。Windows 內建的 PowerShell 5.1 和 PowerShell 7 都能執行，macOS 要裝 PowerShell 7。
- 第一次執行會問金鑰檔的路徑，之後不用再打。金鑰檔不能放在任何 git repo 裡。
- 先回答要不要設為正式版、失敗的步驟要不要自動重試一次，最後打金鑰的密碼，之後不用守著。不設為正式版的話只留草稿，同事看不到。
- `desk-notifier-plugins` 要放在 `desk-notifier` 旁邊、在 `main` 上、沒有未 commit 的改動，而且和 GitHub 上的 `main` 一樣。Release 的標籤打在這個 commit 上。
- 第一次發布、GitHub 上還沒有任何 Release 時，加 `--first`：`./release.ps1 plugins --first`。
- 版本沒變的插件，沿用目前已發布的插件檔。版本變大的插件，`CHANGELOG.md` 一定要有那一版的段落。
- 每個插件都要有 `preview.json`。只改了介紹時，不用改版本，再發布一次就好。
- 簽章前會解開每個插件檔，找這台電腦的 Windows 帳號名稱、電腦名稱和家目錄路徑。找到就停下來，訊息會寫是哪個檔案。
- 要從插件索引拿掉一個插件時，加 `--drop <識別碼>`，例如 `./release.ps1 plugins --drop mail2000`。
- Release 的標籤是發布那天的日期，例如 `2026.12.11`，同一天第二次起加 `.2`、`.3`。
- 做好的檔案放在 `artifacts\releases\{標籤}`，先上傳成 Release 草稿，再設為正式版。最後重新下載一次，確認 GitHub 上的插件索引和插件檔都對，印出「插件 {標籤} 已發布」才算完成。
- 某一步失敗時會寫原因，問要不要再重試。停下來之後再執行一次，可以從那一步接著做，或刪掉草稿重新開始。

金鑰怎麼產生、公鑰要貼到哪裡，看 desk-notifier 的 `docs/writing-plugins.md`「發布到插件索引」。

## 驗收

Mattermost 插件要用真的 Mattermost 驗收，步驟寫在 `desk-notifier` repo 的 `docs/stage3-mattermost-acceptance.md`。

Mail2000 插件要用真的 Mail2000 信箱驗收，步驟寫在 `desk-notifier` repo 的 `docs/stage3-mail2000-acceptance.md`。

電子郵件插件要用真的 Gmail 驗收，步驟寫在這個 repo 的 `docs/email-plugin-acceptance.md`。

GitLab、Jira、GitHub 插件要用真的服務驗收，步驟寫在這個 repo 的 `docs/service-plugins-acceptance.md`。

## 套件

Mattermost 插件沒有用任何套件。表情代碼的對照表 `src/Mattermost/Rules/emoji.tsv` 是從 emoji-datasource 16.0.0 的資料產生的（MIT 授權，授權全文在檔案開頭），只用名稱和碼點，沒有用圖片。Mail2000 和電子郵件插件用 MailKit 連 IMAP（讀信箱的標準通訊協定），MailKit 會一起打進插件檔。Jira 插件用 MimeKit.Core 讀 Jira 轉好的 HTML，也會一起打進插件檔。GitLab 和 GitHub 插件沒有用任何套件。
