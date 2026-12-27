# GitLab、Jira、GitHub 插件 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 做出三個可以裝進 Desk Notifier 的插件，各自通知 GitLab、Jira、GitHub 上跟使用者有關的事。

**Architecture:** 三個插件都繼承 `PollingNotifierPlugin`。每個插件分三層：`Api/` 連服務並轉成自己的資料，`Rules/` 決定要不要通知和怎麼寫（不連網），`{名稱}Poller` 查一輪。三家一樣的部分放 `src/Shared`，用連結檔案的方式編進各插件，跟現有的 `OwnVersion.cs` 一樣。

**Tech Stack:** .NET 10、System.Text.Json、xUnit v3。只有 Jira 多用 `MimeKit.Core`（解析 HTML）。

**Spec:** `docs/superpowers/specs/2026-12-27-service-plugins-common-design.md` 和同一天的 GitLab、Jira、GitHub 三份設計。

## Claude 自己補的決定

- 〔Claude 定〕進度（checkpoint）三家共用一個 `Progress`，不是每家各寫一份。三家要記的東西一樣：看到什麼時間、通知過的編號、還沒讀的清單。
- 〔Claude 定〕測試用假的 HTTP 主機，插件的 API 程式照真的跑。新舊格式的差別由假主機切換。
- 〔Claude 定〕`PlainText.cs` 和 `HtmlToMarkdown.cs` 用連結的方式共用，不搬檔案，Mattermost 和 Mail2000 插件完全不動。
- 〔Claude 定〕三個插件的第一版都是 `0.1.0`，`MinimumHostVersion` 是 `0.16.0`。

## Global Constraints

- 三個 repo 都公開：公司名稱、網址、主機、帳號、真實單號都不能出現在程式、測試、文件和 commit。測試網址一律用 `example.com`。
- 不改 `ci.yml`、`README.md`、`global.json`，不動 `src/Mattermost`、`src/Mail2000`。
- 只新增 `MimeKit.Core` 一個套件，版本 `5.2.0`，寫在 `Directory.Packages.props`。
- Token、密碼、單的標題、留言內容、人名不寫進 log 和進度。
- 每個要求都有時間上限 30 秒、大小上限 16 MB，不跟轉址，不留 cookie。
- 畫面文字、註解、文件用繁體中文。註解只寫「為什麼」。
- 執行 `dotnet` 前先把 `%LOCALAPPDATA%\Microsoft\dotnet` 放到 PATH 最前面，測試用 PowerShell 跑。

## Review Focus

1. 有人寫特別設計的留言（壞掉的字元、包很多層、幾十萬字）：只有那一則沒有內文，其他照常通知。測試放在 Task 1、4、7。
2. 查到一半斷線或對方回 5xx：這一輪不算數，下一輪從原本的位置重查，不漏也不重複。測試放在 Task 3、6、9。
3. 電腦的時鐘比主機快或慢幾分鐘：照樣不漏。測試放在 Task 3、6。
4. 換成別人的 token：重新開始，不會把別人以前的事全部跳出來。測試放在 Task 3、6、9。
5. 離線很久之後一次有幾百件事：留最新的 200 則，log 寫跳過幾則。測試放在 Task 3、6、9。

---

### Task 1: 三家共用的程式

**Files:**
- Create: `src/Shared/RestClient.cs`、`src/Shared/JsonRead.cs`、`src/Shared/Progress.cs`、`src/Shared/ProjectFilter.cs`、`src/Shared/Topics.cs`、`src/Shared/TextTools.cs`、`src/Shared/CommonLimits.cs`
- Create: `tests/Shared/FakeHost.cs`、`tests/Shared/PluginRun.cs`
- Test: `tests/GitLab.Tests/Shared/*Tests.cs`（共用程式編進每個插件，測一次就好，放在第一個插件的測試專案）

**Interfaces (Produces):**
- `RestClient(HttpMessageHandler handler, string unreachable)`：`Task<RestReply> SendAsync(HttpMethod method, Uri address, Action<HttpRequestMessage>? prepare, CancellationToken ct, string? json = null)`。連不到、逾時、憑證錯都丟 `PluginUnreachableException`。`TimeSpan ClockOffset` 是主機時間減本機時間，從回應的 `Date` 算。
- `RestReply(HttpStatusCode Status, string? ContentType, string Body, IReadOnlyDictionary<string,string> Headers)`：`Code`、`IsOk`、`Header(name)`、`JsonDocument Parse()`、`void ThrowIfHostProblem()`（3xx、429、5xx）。
- `JsonRead`（`JsonElement` 的擴充方法）：`Text`、`Number`、`Flag`、`Time`、`Child`、`List`、`Items`。沒有、型別不對、字元壞掉都回空值，不丟例外。
- `Progress(string User, DateTimeOffset LastAt, IReadOnlyList<string> Recent, IReadOnlyList<Tracked> Unread, IReadOnlyDictionary<string,long> Numbers)`：`static Progress? Parse(string? text, string user)`，看不懂或換了使用者回 null。`string Serialize()` 只留最新的 `MaxRecent`、`MaxTracked`。`Tracked(string Id, string Target, DateTimeOffset At, string Detail = "")`。
- `ProjectFilter.From(FieldValues)`、`bool Allows(string path)`、`static IReadOnlyList<SettingField> Fields(string label, string noun)`。
- `TopicList<T>(params (T Topic, string Key, string Label, bool IsOn)[])`：`SettingField Field`、`IReadOnlySet<T> Read(FieldValues)`。
- `TextTools`：`Preview(string)`（一行、100 字）、`EscapeMarkdown(string)`、`Mentions(string text, string account)`。

- [ ] 寫測試：`Send_TimesOut_IsUnreachable`、`Send_Redirect_IsNotFollowed`、`Send_TooLarge_IsUnreachable`、`ClockOffset_ComesFromTheDateHeader`、`Text_BrokenSurrogate_IsEmpty`、`Time_AcceptsOffsetWithoutColon`（`2026-12-27T10:00:00.000+0800`）、`Progress_RoundTrips`、`Progress_OfAnotherUser_IsNull`、`Progress_KeepsOnlyTheNewest`、`Filter_GroupCoversProjectsBelow`、`Filter_IgnoresCase`、`Mentions_NeedsTheWholeAccount`（`@ming` 不算 `@ming.lee`）、`Mentions_InCode_DoNotCount`。
- [ ] 跑測試確認失敗，寫程式，跑到通過，commit。

### Task 2: GitLab 的 API 層

**Files:** `src/GitLab/GitLab.csproj`、`src/GitLab/Api/{IGitLabApi,GitLabApi,GitLabErrors,Models}.cs`、`tests/GitLab.Tests/{FakeGitLab,GitLabApiTests}.cs`，並加進 `DeskNotifier.Plugins.slnx`。

**Interfaces (Produces):** `IGitLabApi`：`ConnectAsync(Uri, token, handler, ct)`、`GetVersionAsync`、`GetMeAsync`、`GetPendingTodosAsync`、`GetLatestActivitiesAsync`、`GetProjectActivitiesAsync`、`GetActiveProjectsAsync`、`GetProjectsAsync`、`GetProjectAsync`、`GetLevelAsync(LevelOf)`、`GetItemAsync(ItemRef)`、`FindMergeRequestAsync`、`GetMyPipelinesAsync`、`GetPreviousStatusAsync`、`MarkDoneAsync`。

- [ ] 測試：從帶專案的網址找到 GitLab、轉址和不是 GitLab 的訊息、401 和 403 兩種權限不足的訊息、13.0 沒有編號的動態、19.x 的 `WorkItem`、少了欄位的待辦、分頁、錯誤內容不出現在例外裡。
- [ ] 寫程式，跑到通過，commit。

### Task 3: GitLab 的規則、查一輪和插件

**Files:** `src/GitLab/Rules/{GitLabTopics,NotificationLevels,Classifier,NotificationFactory,Links}.cs`、`src/GitLab/{GitLabPoller,GitLabCache,GitLabPlugin,Limits}.cs`、`CHANGELOG.md`，測試各一個檔。

- [ ] 測試等級對照表的每一格（設計「通知範圍」）、每一種「要通知的事」開和關、專案的三種選法、待辦和動態重複時只通知一次、漏接時逐專案補、自己做的事把舊通知標成已讀、待辦完成後標成已讀、pipeline 失敗、修好、成功、已讀同步、Review Focus 第 2 到 5 項、`PluginContractChecks` 四項、設定欄位和設計一致。
- [ ] 寫程式，跑到通過，commit。打包成 `artifacts/GitLab-0.1.0.dnplugin`。

### Task 4: Jira 的 API 層

**Files:** `src/Jira/Jira.csproj`、`src/Jira/Api/{IJiraApi,JiraConnection,JiraApi,ServerJiraApi,CloudJiraApi,JiraErrors,Models}.cs`、`tests/Jira.Tests/{FakeJira,JiraApiTests}.cs`。

**Interfaces (Produces):** `IJiraApi`：`GetMeAsync`、`FindUpdatedAsync(string jql, int max, ct)`、`GetIssueAsync(string id, ct)`、`GetProjectsAsync`、`MentionOf(JiraUser)`、`SearchWord(JiraUser)`、`Uri AddressOf(string key, string? commentId)`、`DateTimeOffset ServerNow`。

- [ ] 測試：6.3（沒有 `deploymentType`、沒有使用者 key）、10.3、雲端版三種格式讀出一樣的資料，選錯登入方式的三種訊息，驗證碼的訊息，密碼錯只送一次，分頁兩種寫法，太大的單回 null。
- [ ] 寫程式，跑到通過，commit。

### Task 5: Jira 的規則

**Files:** `src/Jira/Rules/{JiraTopics,JiraQuery,Happenings,FieldNames,NotificationFactory}.cs`，測試各一個檔。

- [ ] 測試：JQL 的內容和跳脫、同一個人的改動合成一則、改狀態加留言合成一則、`Rank` 不通知、每一種欄位歸哪一類、標題和內文的每一種寫法、改來改去最後沒變的不通知、轉換失敗時沒有內文。
- [ ] 寫程式，跑到通過，commit。

### Task 6: Jira 查一輪和插件

**Files:** `src/Jira/{JiraPoller,JiraPlugin,Limits}.cs`、`CHANGELOG.md`，測試各一個檔。

- [ ] 測試：角色和種類的組合、跟我無關但提到我、關注功能關掉時改查一次、沒變的單不重查、自己留言後標成已讀、Review Focus 第 2 到 5 項、`PluginContractChecks` 四項、設定欄位和設計一致。
- [ ] 寫程式，跑到通過，commit。打包成 `artifacts/Jira-0.1.0.dnplugin`。

### Task 7: GitHub 的 API 層

**Files:** `src/GitHub/GitHub.csproj`、`src/GitHub/Api/{IGitHubApi,GitHubApi,GitHubErrors,SubjectQuery,Models}.cs`、`tests/GitHub.Tests/{FakeGitHub,GitHubApiTests}.cs`。

**Interfaces (Produces):** `IGitHubApi`：`GetMeAsync`、`GetUnreadAsync(DateTimeOffset since, ct)`、`GetSubjectsAsync(IReadOnlyList<GitHubThread>, ct)`、`GetReleaseAsync`、`MarkReadAsync`、`GetReposAsync`、`DateTimeOffset ServerNow`。

- [ ] 測試：三種網址對到的 API 位址、fine-grained token 不送出去、403 的四種訊息（權限、SSO、次數、其他）、`X-Poll-Interval`、GraphQL 一部分失敗時其他照樣讀得到。
- [ ] 用 GitHub 公開的 GraphQL 規格檢查查詢裡的每個欄位都存在。
- [ ] 寫程式，跑到通過，commit。

### Task 8: GitHub 的規則

**Files:** `src/GitHub/Rules/{GitHubTopics,Classifier,NotificationFactory,Links}.cs`，測試各一個檔。

- [ ] 測試：每一種發生的事歸哪一類、請別人 review 不通知、合併時只通知一則、收件匣原因是 `review_requested` 但實際是留言、Actions 標題的五種結果、每一種類型的網址、查不到細節時的寫法。
- [ ] 寫程式，跑到通過，commit。

### Task 9: GitHub 查一輪和插件

**Files:** `src/GitHub/{GitHubPoller,GitHubPlugin,Limits}.cs`、`CHANGELOG.md`，測試各一個檔。

- [ ] 測試：只通知我參與的、讀過的標成已讀、同一個 PR 全部看過才同步、GitHub 要求慢一點時不查、Review Focus 第 2、4、5 項、`PluginContractChecks` 四項、設定欄位和設計一致。
- [ ] 寫程式，跑到通過，commit。打包成 `artifacts/GitHub-0.1.0.dnplugin`。

### Task 10: 收尾

- [ ] 用公開主機的真實回應跑過 GitLab 和 Jira 的 API 程式（暫存程式，不 commit）。
- [ ] 用真的插件重畫三張設定畫面，跟設計比對。
- [ ] 寫 `docs/service-plugins-acceptance.md`：每家要準備什麼、怎麼裝、照著做的步驟和應該看到什麼。
- [ ] 整個分支重新看一遍：重複的程式、沒用到的程式、公司資訊、設計文件和程式對不上的地方。
- [ ] 全部測試跑一次，三個插件重新打包。
