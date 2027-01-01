# iCloud、Yahoo、Outlook Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 電子郵件插件可以用瀏覽器登入 Outlook，登入和各家信箱的程式拆成模組。

**Architecture:** 瀏覽器登入放在 DeskKit.Core，不認識任何一家服務。主程式保管登入資料，只把短期的通行碼交給沙箱裡的插件。插件把「怎麼登入」和「每家信箱的差別」拆開，一家一個檔案。

**Tech Stack:** .NET 10、Avalonia 12.2.2、MailKit 5.2.1、xUnit v3

**Spec:** [2027-01-01-more-mailboxes-design.md](../specs/2027-01-01-more-mailboxes-design.md)

## Global Constraints

- 三個 repo 都在 feature 分支做，不推、不合併、不發布。deskkit 用 `feature/browser-sign-in`，另外兩個用現在的 `feature/email-plugin`。
- Task 4 是關卡：用真的 Outlook 測過才做 Task 5 之後的。測不過就停下來，主程式不動。
- 不做 Proton Mail，也不為它預留程式。
- DeskKit 的程式、文件和測試不提 Desk Notifier、微軟、信箱（`CONTRIBUTING.md` 的規則）。
- 不加新的套件。
- Mail2000 插件行為不變，版本維持 1.4.0。原本的 311 個測試不改內容。
- 密碼、通行碼、長期登入資料不出現在 `ToString()`、例外訊息、log、設定檔和匯出檔。
- 登入最多等 5 分鐘，通行碼到期前 5 分鐘換新。
- 版本：DeskKit 0.13.0、主程式 1.11.0、插件 1.0.0（`MinimumHostVersion` 1.11.0）。

## Review Focus

- 別的程式先連到等瀏覽器的那個 port，佔著不說話：使用者的登入要照樣完成。→ Task 3
- 瀏覽器先要 `/favicon.ico`，或使用者在登入頁停很久：不能提早結束。→ Task 3
- 微軟換新通行碼時沒有給新的長期登入資料：舊的要留著，不能變成空的。→ Task 3
- 電腦睡著時通行碼過期：醒來先換新再連線，不能顯示「需要重新登入」。→ Task 6
- 使用者登入之後改了帳號那一格：不能把前一個帳號的登入資料存到新帳號。→ Task 6

---

### Task 1: 每家信箱一個檔案

**Files:**
- Create: `src/Email/Services/{MailService,AppPasswordService,GmailService,ICloudService,YahooService,OtherService,MailServices}.cs`
- Move: `src/Email/GmailAddress.cs`、`src/Email/MailHost.cs` → `src/Email/Services/`
- Delete: `src/Email/MailServices.cs`
- Modify: `src/Email/EmailPlugin.cs`、`tests/Email.Tests/*`（只改 `using`）

**Interfaces:**
- Produces: `abstract class MailService`：`Key`、`Label`、`HostFields`、`SignInField`、`OwnFields`、`Folders`、`SignInRefused`、`LoginOf(string account, FieldValues) → MailLogin`、`WebOf(FieldValues) → Uri`、`Adjust(MailSettings, string account, FieldValues) → MailSettings`
- Produces: `MailServices.All`、`MailServices.Of(string key)`

- [x] 現有的測試就是這一步的保護，先跑一次當對照。Expected: 103 個通過
- [x] 搬程式。`EmailPlugin` 只剩介紹、共同欄位和「問現在選的那一家」，沒有任何一家的名稱
- [x] 跑 `Email.Tests`。Expected: 103 個通過，測試檔的 diff 只有 `using`
- [x] Commit `refactor: 每家信箱一個檔案`

### Task 2: 密碼和通行碼兩種登入

**Files:**
- Create: `src/Shared/Mail/SignIn/{MailCredential,PasswordCredential,TokenCredential}.cs`、`tests/Shared/Mail/SignInExtensions.cs`
- Modify: `src/Shared/Mail/MailPlugin.cs`、`src/Shared/Mail/Imap/{IMailServer,ImapMailServer}.cs`、`src/Mail2000/Mail2000Plugin.cs`、`src/Email/Services/*`、`tests/Shared/Mail/{FakeMailServer,FakeImapServer}.cs`
- Test: `tests/Email.Tests/TokenSignInTests.cs`

**Interfaces:**
- Produces: `abstract class MailCredential { Task SignInAsync(ImapClient client, string account, CancellationToken ct) }`，`PasswordCredential(string password)`、`TokenCredential(string token)`
- Produces: `record MailLogin(string Host, int Port, string Name, MailCredential Credential)`、`IMailServer.SignInAsync(string host, string account, MailCredential credential, CancellationToken ct)`

- [x] 測試先寫：通行碼用 `XOAUTH2` 送出，內容是 `user=帳號^Aauth=Bearer 通行碼^A^A`，沒有送 `LOGIN`。被拒絕時只送一次，轉成 `PluginSignInException`。主機不收密碼（`LOGINDISABLED`）時照樣登入。`MailLogin` 和兩種登入方式的 `ToString()` 都沒有密碼和通行碼
- [x] 確認失敗，寫程式，確認通過
- [x] 跑 `Email.Tests`、`Mail2000.Tests`。Expected: 原本的全部通過
- [x] Commit `feat: 收信可以用通行碼登入`

### Task 3: DeskKit 的瀏覽器登入

**Files:**
- Create: `deskkit/src/DeskKit.Core/SignIn/{BrowserSignIn,SignInService,SignInTokens,SignInException,RedirectListener}.cs`
- Test: `deskkit/tests/DeskKit.Core.Tests/BrowserSignInTests.cs`、`ReadmeExamples/SignInWithBrowser.cs`
- Modify: `deskkit/src/DeskKit.Core/README.md`、`deskkit/CHANGELOG.md`、`deskkit/README.md`（有列功能的話）

**Interfaces:**
- Produces: `record SignInService(Uri AuthorizeAddress, Uri TokenAddress, string ClientId, IReadOnlyList<string> Scopes)`，兩個網址都要 https
- Produces: `class BrowserSignIn(SignInService service, string appName, TimeProvider time, HttpMessageHandler? handler = null) : IDisposable`，`TimeSpan Patience { get; init; }`（預設 5 分鐘）、`SignInAsync(Action<Uri> openBrowser, string? account, CancellationToken cancel) → Task<SignInTokens>`、`RenewAsync(string refreshToken, CancellationToken cancel) → Task<SignInTokens>`
- Produces: `class SignInTokens { string AccessToken; string? RefreshToken; DateTimeOffset ExpiresAt; }`
- Produces: `class SignInException { SignInFailure Failure; string? Code; string? Description; }`，`enum SignInFailure { Declined, TimedOut, Expired, Network, Refused }`

- [x] 測試先寫：
  - 成功：打開的網址有 `response_type=code`、`state`、`code_challenge_method=S256`、`login_hint`，原本的 query 留著。換登入資料時送的 `code_verifier` 對得上 `code_challenge`，`redirect_uri` 一樣。到期時間從現在算
  - 不同意是 `Declined`，5 分鐘是 `TimedOut`，取消丟 `OperationCanceledException`。每一種之後 port 都關了
  - `state` 不對、`/favicon.ico`、佔著不說話的連線、亂送的內容：繼續等，之後登入照樣成功
  - 換登入資料時：400 是 `Refused`，500 和連不上是 `Network`。不是 JSON 也是 `Network`，因為多半是公司的 proxy 擋住了。不是 `Bearer` 是 `Refused`
  - 換新：沒有給新的長期登入資料時留著舊的，`invalid_grant` 是 `Expired`，503 是 `Network`
  - 網址不是 https 丟 `ArgumentException`
  - `ToString()` 和例外訊息沒有通行碼、代碼和長期登入資料
- [x] 確認失敗，寫程式，確認通過
- [x] README 加一段和可以編譯的範例，CHANGELOG 加 0.13.0
- [x] 跑 `DeskKit.Core.Tests`、`Architecture.Tests`。Expected: 全部通過
- [x] Commit `feat: 用瀏覽器登入別的服務`

### Task 4: 用真的 Outlook 確認（關卡）

**Files:**
- Create: `.superpowers/research/2027-01-01-more-mailboxes/outlook/*`（git 忽略），編譯好放 `artifacts/outlook-check`

**Interfaces:**
- Consumes: `BrowserSignIn`（Task 3）、`TokenCredential`、`ImapMailServer`、`MailPoller`、`MailMover`（直接用插件的程式）

- [x] 小工具只問程式編號和帳號。打開瀏覽器登入，再用插件的程式列資料夾、查信、讀內容。使用者同意才做移信：自己寄的一封測試信移到「刪除的郵件」再移回來
- [x] 結果檔寫：登入資料有幾個 bytes、幾秒到期、換新成功沒有、主機支援的功能、系統資料夾的名稱和記號、移信花多久。不寫帳號、自建資料夾的名稱、主旨和內容
- [x] 用假主機跑一次自我測試
- [ ] 使用者註冊程式，跑小工具，把結果貼回來。對照設計第 13 到 15 條，把結果寫回設計

### Task 5: 設定欄位可以用瀏覽器登入

**Files:** `deskkit/src/DeskKit.Forms/SettingField.cs`、`deskkit/src/DeskKit.UI/Forms/{FieldModel,FormModel,FormView}`

- Produces: `SettingField.SignIn`（`FieldSignIn?`：兩個網址、程式編號、權限、服務名稱），`Kind` 是 `Secret` 才有用。`FieldChoice.Website`（`Uri?`）
- Produces: `FormModel` 多一個 `signIn` 參數：`Func<string, CancellationToken, Task<string>>`，回傳要當成密碼存起來的登入資料

- [ ] 測試先寫：按鈕的四種狀態照設計「設定畫面」，登入好之後 `TypedSecrets` 有那一格，改了帳號之後要重新登入，離開畫面會取消
- [ ] 寫程式，三種外觀、深淺色各拍一張看過
- [ ] Commit `feat: 設定欄位可以用瀏覽器登入`

### Task 6: 主程式保管登入資料

**Files:** `desk-notifier/src/DeskNotifier.Core/Plugins/SignIns.cs`、`ConnectionSecrets.cs`、`PluginManager*.cs`、`Remote/*`、`DeskNotifier.PluginProtocol/Messages.cs`、`DeskNotifier.PluginHost/*`、`NotificationsViewModel.cs`

- Produces: 訊息 `SecretsChanged(long RunId, IReadOnlyDictionary<string, string> Secrets)`，插件讀 `Values.Secret(key)` 拿到的一律是最新的通行碼

- [ ] 測試先寫：插件只拿到通行碼。到期前 5 分鐘換新再交一次。換不到時是「需要重新登入」，網路斷掉時照現在的規則重試。睡醒先換新再連線。匯出檔和 log 都沒有登入資料。太長時分段存，刪除連線時每一段都刪掉。選項有網址時清單上方有「打開網頁」
- [ ] 確認失敗，寫程式，確認通過
- [ ] Commit `feat: 插件可以用瀏覽器登入`

### Task 7: Outlook

**Files:** `src/Email/Services/OutlookService.cs`、`src/Email/EmailPlugin.cs`、`tests/Email.Tests/OutlookTests.cs`

- [ ] 測試先寫：假主機裝成 Outlook（只收通行碼、有 `MOVE`、資料夾照 Task 4 看到的）。收信、移信、垃圾郵件、登入失敗的說明、「其他」填 Outlook 主機時的說明
- [ ] 確認失敗，寫程式，確認通過
- [ ] Commit `feat: Outlook`

### Task 8: 文件、版本、打包

- [ ] `README.md`、`CHANGELOG.md`、`preview.json`、`writing-plugins.md`、`SECURITY.md`、驗收步驟
- [ ] 三個 repo 的測試全部跑過，打包試用版給使用者
