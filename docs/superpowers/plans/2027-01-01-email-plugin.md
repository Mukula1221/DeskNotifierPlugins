# 電子郵件插件 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 新插件「電子郵件」：Gmail、iCloud、Yahoo 和其他 IMAP 信箱有新信時跳通知，可以看垃圾郵件，刪除通知時把信移到垃圾桶。

**Architecture:** Mail2000 插件裡和 Mail2000 無關的程式搬到 `src/Shared/Mail`，兩個插件各自編進去。共同的登入、重連、載入清單和下載放在 `MailPlugin`。`src/Email` 只有設定欄位、各家信箱的差別和 Gmail 的網址。

**Tech Stack:** .NET 10、MailKit 5.2.1、xUnit v3、DeskNotifier.PluginSdk 1.9.0

**Spec:** [2027-01-01-email-plugin-design.md](../specs/2027-01-01-email-plugin-design.md)

## Global Constraints

- 只改 `desk-notifier-plugins`。主程式和 DeskKit 的程式不動，只有 `desk-notifier` 的 `README.md` 要改文字。
- Mail2000 插件行為不變，版本維持 1.4.0。原本的 311 個測試不改內容，只改引用的位置。
- 不加新的套件，MailKit 維持 5.2.1。
- `MinimumHostVersion` 1.9.0。識別碼 `email`，名稱「電子郵件」，代表色 `#0F766E`，版本 0.1.0。
- 畫面文字不寫 Windows。log 不寫帳號、主旨、寄件人和 Gmail 的信件編號。
- Gmail 不送出標刪除記號（`\Deleted`）和清信（`EXPUNGE`）的指令。
- 測試資料用 `example.com`，不用真的帳號和公司主機。

## Review Focus

- 下完移動的指令才斷線，使用者在重新連上之前按了復原：信要回到原本的資料夾，不能留在垃圾桶。→ Task 5
- 打開「垃圾郵件也要通知」的那一刻，資料夾裡已經有幾十封舊的：不能全部跳出來。→ Task 4
- 帳號只填 `ming`，沒有 `@gmail.com`：「打開網頁」要對到那個帳號。→ Task 2
- 標籤的名稱排在 `INBOX` 前面：同一封促銷信不能從標籤跳出來。→ Task 3
- 一次刪很多則，裡面幾封已經在網頁刪掉：其他的照樣搬，不能整批失敗。→ Task 5

---

### Task 1: 收信的程式搬到共用的地方

**Files:**
- Move: `src/Mail2000/{Checkpoint,MailMover,MailPoller,ReadSync}.cs`、`src/Mail2000/Imap/*`、`src/Mail2000/Rules/*` → `src/Shared/Mail/`（資料夾結構不變）
- Create: `src/Shared/Mail/MailPlugin.cs`
- Move: `tests/Mail2000.Tests/{FakeImapServer,FakeMailServer,TestCertificate}.cs` → `tests/Shared/Mail/`
- Modify: `src/Mail2000/Mail2000Plugin.cs`、`src/Mail2000/Mail2000.csproj`、`src/Jira/Jira.csproj`、`tests/Mail2000.Tests/*`、`tests/Jira.Tests/*`（只改 `using`）

**Interfaces:**
- Produces: namespace `DeskNotifier.Plugins.Mail`、`.Mail.Imap`、`.Mail.Rules`，測試用 `DeskNotifier.Plugins.Mail.Tests`
- Produces: `record MailLogin(string Host, int Port, string Name, string Password)`
- Produces: `public abstract class MailPlugin : PollingNotifierPlugin`，建構式 `(Func<int, IMailServer> connect, TimeProvider time)`，要改寫 `MailLogin LoginOf(FieldValues)`、`MailSettings SettingsOf(FieldValues)`，可以改寫 `string SignInRefused(FieldValues)`（預設「帳號或密碼錯誤」）

- [x] 搬檔案，改 namespace 和 `using`，改兩個 `.csproj` 的 `Compile Include`
- [x] 把 `Mail2000Plugin` 裡除了 `Info`、`Fields` 以外的搬進 `MailPlugin`
- [x] 跑 Mail2000 和 Jira 的測試。Expected: Mail2000 311 個、Jira 全部通過，測試檔的 diff 只有 `using` 和 namespace
- [x] Commit `refactor: 收信的程式搬到 src/Shared/Mail，Mail2000 行為不變`

### Task 2: 電子郵件插件，先能收信

**Files:**
- Create: `src/Email/{Email.csproj,EmailPlugin.cs,MailServices.cs,MailHost.cs,preview.json,CHANGELOG.md}`
- Create: `tests/Email.Tests/{Email.Tests.csproj,EmailPluginTests.cs,MailHostTests.cs,FolderRulesTests.cs}`
- Modify: `src/Shared/Mail/Rules/FolderSelection.cs`、`src/Shared/Mail/Imap/{IMailServer,ImapMailServer}.cs`、`src/Shared/Mail/MailPoller.cs`、`DeskNotifier.Plugins.slnx`

**Interfaces:**
- Consumes: `MailPlugin`、`MailLogin`（Task 1）
- Produces: `record FolderRules { IReadOnlyList<string> SystemNames; TrashNames; JunkNames; string? HiddenRoot… }`，`FolderSelection.Watched(all, skipped, rules = null)`、`Choices(all, rules = null)`、`Trash(all, rules = null)`
- Produces: `FolderRole.Virtual`（`\All`、`\Flagged`、`\Important`）、`MailSummary.GmailId`（`ulong?`）、`MailSettings.OpenUriOf`（`Func<MailSummary, bool, Uri>?`，第二個參數是不是垃圾郵件）
- Produces: `MailHost.Parse(string) → (string Host, int Port)?`

- [x] 測試先寫：
  - 欄位順序、種類、預設值和顯示條件照設計「設定畫面」
  - 四種服務連到的主機、port、登入用的名稱。iCloud 的 `ming@icloud.com` 送 `ming`，`ming@example.com` 照原樣。`abcd efgh ijkl mnop` 送 `abcdefghijklmnop`
  - 換服務之後讀不到另一家的密碼
  - `MailHost`：`imap.example.com`、`imap.example.com:1993`、前後有空白可以。`https://…`、中間有空白、`host:abc`、`host:0`、`host:70000`、空的不行
  - 收信主機填錯、填 Outlook 的兩個主機：丟 `PluginSignInException`，文字照設計，沒有開連線
  - Gmail 的網址：有編號 `…/mail/?authuser=ming%40example.com#all/18f0abcdef123456`，垃圾郵件 `…#spam`，帳號沒有 `@` 時補 `@gmail.com`
  - 其他信箱沒填網頁版網址：通知照跳，`OpenUri` 不是 `https`
  - `[Gmail]`、`[Google Mail]` 底下的都不查也不在清單上，包含沒有標記號的
  - `Sent Messages`、`Deleted Messages`、`Bulk`、`Draft` 在這個插件算系統資料夾，在 Mail2000 插件不算
  - 各家登入失敗的文字
- [x] 跑測試，確認因為還沒有程式而失敗
- [x] 寫程式到全部通過，Mail2000 的測試也要過
- [x] Commit `feat: 電子郵件插件，Gmail、iCloud、Yahoo 和其他 IMAP 信箱`

### Task 3: Gmail 的分頁

**Files:**
- Modify: `src/Shared/Mail/MailPoller.cs`、`src/Shared/Mail/Imap/{IMailServer,ImapMailServer}.cs`、`src/Email/EmailPlugin.cs`、`tests/Shared/Mail/FakeMailServer.cs`
- Test: `tests/Email.Tests/GmailTabsTests.cs`

**Interfaces:**
- Produces: `MailSettings.SkippedTabs`（`IReadOnlyList<string>`，例如 `promotions`）
- Produces: `IMailServer.FindInTabsAsync(string folder, IReadOnlyCollection<uint> uids, IReadOnlyList<string> tabs, CancellationToken ct) → Task<IReadOnlySet<uint>?>`，主機拒絕時是 null

- [x] 測試先寫：勾選的分頁不跳、其他的和不在分頁裡的跳一次。在兩個分頁時勾一個就不跳。同一封在標籤裡也不跳，這一輪和下一輪都是，標籤排在 `INBOX` 前面也是。一個都沒勾、沒有新信時沒有問主機。主機拒絕時全部跳，寫一行 log
- [x] 確認失敗，寫程式，確認通過
- [x] Commit `feat: Gmail 不用跳通知的分頁`

### Task 4: 垃圾郵件

**Files:**
- Modify: `src/Shared/Mail/MailPoller.cs`、`src/Shared/Mail/Rules/{FolderSelection,MailRules,MailNotifications,MailContent}.cs`、`src/Email/EmailPlugin.cs`
- Test: `tests/Email.Tests/JunkMailTests.cs`

**Interfaces:**
- Produces: `MailSettings.IncludesJunk`（`bool`）、`FolderSelection.Junk(all, rules)`、`RuleContext.IsJunk`、`MailNotifications.Create(id, mail, openUri, isJunk = false)`、`MailContent.Create(…, isJunk = false)`

- [x] 測試先寫：
  - 關著時沒有查那個資料夾。打開後跳一則，主旨是 `[垃圾郵件] 您的包裹無法投遞`，種類是 `("封", "垃圾郵件")`
  - 剛打開時，一小時以前收到的都不跳
  - 寄件人是自己、寄出時間寫成一年前的也跳
  - HTML 的 `<a href="https://evil.example/x">按這裡</a>`：內容是 `ContentFormat.PlainText`，看得到 `https://evil.example/x`
  - 附件有檔名和大小，`Reference` 是 null
  - 主機沒有標記號時，照名稱找得到
  - 關掉開關後，原本的垃圾郵件通知標成已讀
- [x] 確認失敗，寫程式，確認通過
- [x] Commit `feat: 垃圾郵件也要通知`

### Task 5: 一個指令把信移到垃圾桶

**Files:**
- Modify: `src/Shared/Mail/{MailMover,Checkpoint}.cs`、`src/Shared/Mail/Imap/{IMailServer,ImapMailServer}.cs`、`tests/Shared/Mail/{FakeMailServer,FakeImapServer}.cs`、`src/Email/EmailPlugin.cs`
- Test: `tests/Email.Tests/{MoveMailTests,GmailMoveTests}.cs`

**Interfaces:**
- Produces: `enum MoveWay { Copy, Move, None }`，`IMailServer.MoveWay`
- Produces: `IMailServer.MoveAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, Action<IReadOnlyDictionary<uint, string?>> beforeMoving, CancellationToken ct) → Task<IReadOnlyDictionary<uint, uint>?>`
- Produces: `record MoveAttempt(string To, FolderPosition Since, string? MessageId)`，`MailMove.Attempt`，存檔時是 `attempt`，舊的存檔沒有這一欄也讀得懂

做法：下指令之前把 `Attempt` 存檔，收到結果才清掉。`Attempt` 還在代表不知道搬了沒有，下次先到目的地用 Message-ID 找。使用者換方向時 `Attempt` 不能丟，不然信會留在垃圾桶。

- [x] 測試先寫：
  - 300 封在同一個資料夾：`MoveAsync` 呼叫 1 次。兩個資料夾 2 次。復原也是
  - 在下指令之前、之後斷線，兩個方向都試：下一輪做完，信只有一份，位置對
  - 下完指令斷線，接著按復原：信回到原本的資料夾，通知還在追蹤
  - 裡面 2 封已經不在：其他的照搬，寫一行 log
  - 主機沒有回報新的編號：用 Message-ID 找得到
  - `MoveWay.None`：不搬，寫一行 log。`MoveWay.Copy`：和原本一樣
  - 舊的存檔讀得懂，新的寫出去再讀回來一樣
  - 假的 Gmail 主機（真的協定）：刪除、復原、再刪一次，標籤都在，沒有多跳通知，沒有收到 `\Deleted` 和 `EXPUNGE`。1,000 封編號不連續時只有 1 個 `UID MOVE`
- [x] 確認失敗，寫程式，確認通過，Mail2000 的測試也要過
- [x] Commit `feat: 刪除通知時把信移到垃圾桶，同一個資料夾只送一個指令`

### Task 6: 文件、整個走一遍、試用的檔案

**Files:**
- Modify: `README.md`、`.github/workflows/ci.yml`、`src/Email/CHANGELOG.md`
- Create: `docs/email-plugin-acceptance.md`
- Modify: `../desk-notifier/README.md`（開 `feature/email-plugin` 分支）
- Test: `tests/Email.Tests/EmailPluginTests.cs`

- [x] `PluginContractChecks` 全部通過，包含密碼不會寫進 log。`preview.json` 的範例和真的通知一樣
- [x] 改文件：兩個 README、CI 多打包一個、驗收步驟照設計
- [x] 全部測試、`check-advisories`、打包 `Email-0.1.0.dnplugin`
- [x] 對照 `git diff main` 整個檢查一遍
- [x] Commit `docs: 電子郵件插件的說明和驗收步驟`
