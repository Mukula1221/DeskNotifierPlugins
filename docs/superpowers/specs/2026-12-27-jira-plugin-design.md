# Jira 插件設計

2026-12-27。Jira 有單指派給你、有人在留言提到你，或你負責的單有新留言、改狀態時，Desk Notifier 跳通知。支援自架版 6.3 以上和雲端版。三家共用的規則看[共用的設計](2026-12-27-service-plugins-common-design.md)，這份只寫 Jira 自己的。

名詞：

- **負責人**：Jira 的 Assignee。
- **報告人**：Jira 的 Reporter，通常是開單的人。
- **關注**：單子右邊的 Watchers。自己按「Start watching」，或 Jira 在你開單、留言後自動加上。
- **JQL**：Jira 搜尋用的語法，例如 `assignee = currentUser()`。

## Claude 自己補的決定

- 〔Claude 定・使用者看過 12/27〕預設通知五種：指派給我、提到我、留言、狀態改變、優先度和到期日改變。這五種會影響「我接下來要做什麼」。
- 〔Claude 定・使用者看過 12/27〕預設不通知五種：改指派給別人、修復版本和 Sprint、標題和描述、附件、其他欄位。這些常常一次改一大批單。
- 〔Claude 定・使用者看過 12/27〕同一個人在同一輪對同一張單的改動合成一則。改狀態時順便留言，也只有一則。
- 〔Claude 定・使用者看過 12/27〕看板上拖拉排序（`Rank`）一律不通知，連開關都不放。拖一次可能動到很多張單。
- 〔Claude 定・使用者看過 12/27〕雲端版也用第 2 版 API。第 2 版的留言是文字，跟自架版一樣，第 3 版是另一種 JSON 格式。
- 〔Claude 定・使用者看過 12/27〕留言的排版用 Jira 自己轉好的 HTML，再用 Mail2000 插件現有的程式轉成 Markdown。這樣要多帶 `MimeKit.Core` 套件，插件檔大約多 0.6 MB。Mail2000 插件本來就在用同一個套件。好處是不用另外寫一套 Jira 語法的轉換。
- 〔Claude 定・使用者看過 12/27〕你自己在那張單留言或修改之後，之前那張單的通知標成已讀。Jira 不記誰讀過哪則留言，只能這樣推測。
- 〔Claude 定〕一張單的內容查不到時（沒有權限、超過 16 MB，或裝了壞掉的外掛），跳過那次更新，寫一行 log。那張單下次更新時會再看。
- 〔Claude 定〕停用了帳號密碼的 Jira（11 版預設就是），直接說要改選「Token」，不說成密碼錯誤。
- 〔Claude 定〕雲端版的 API token 有兩種，都支援。官方說明沒寫怎麼從 token 分辨，所以先走網站自己的網址，登入不了再走 `api.atlassian.com`。token 打錯時會因此送出兩次。
- 〔沒查〕真的有選 scopes 的 token，包含少勾權限時回什麼。只照官方說明和 Atlassian 社群上的錯誤訊息做，再用亂編的 token 確認兩個網址都會回登入失敗。
- 〔沒查〕6.3 的實際回應。只看了 6.3 的官方文件。新版自架版（10.3）和雲端版在公開主機實際查過。
- 〔沒查〕6.3 能不能用帳號名稱搜到「提到我」的留言。10.3 和雲端版試過可以。
- 〔沒查〕管理員把關注功能關掉時 6.3 回什麼。設計成拿掉「關注」條件再查一次。

## 登入方式

預設是「帳號密碼」〔Claude 定・使用者看過 12/27〕，因為 8.13 以前只能用這個。11 以後要改選「Token」，Jira 從 11.0 開始預設停用帳號密碼呼叫 API〔查過：[Jira 11.0 升級說明](https://confluence.atlassian.com/jirasoftware/jira-software-11-0-x-upgrade-notes-1587941263.html)，公開的 11.3 主機實際也不收〕。

| 選項 | 適用 | 要填什麼 |
|---|---|---|
| 帳號密碼 | 自架版。8.13 以前只能用這個，11 以後預設不能用 | 帳號、密碼 |
| Token | 自架版 8.14 以後〔查過：[Personal Access Token](https://confluence.atlassian.com/enterprise/using-personal-access-tokens-1026032365.html)〕 | 在 Jira 的個人資料建立的 Personal Access Token |
| 雲端版 | 網址像 `https://example.atlassian.net` | Email、在 Atlassian 帳號建立的 API token |

連線時先問 `serverInfo`（不用登入就能查版本和是不是雲端版），選錯登入方式就直接說怎麼改。查不到時當成自架版，照使用者選的登入：

- 8.13 以前的自架版選了 Token：「這台 Jira 是 6.3 版，沒有 Token，登入方式請改選『帳號密碼』」。
- 雲端版選了帳號密碼：「這是雲端版的 Jira，登入方式請改選『雲端版』」。
- 停用了帳號密碼的自架版選了帳號密碼：登入時才知道，寫「這台 Jira 停用了帳號密碼，登入方式請改選『Token』」〔Claude 定〕。8.16 以後管理員也可以自己關〔查過：[停用帳號密碼的說明](https://confluence.atlassian.com/enterprise/disabling-basic-authentication-1044776464.html)〕。

雲端版的 API token 分成兩種〔查過：[Manage API tokens](https://support.atlassian.com/atlassian-account/docs/manage-api-tokens-for-your-atlassian-account/)〕：

| 建立時按的按鈕 | 權限 | 查詢送到哪裡 |
|---|---|---|
| Create API token | 跟你的帳號一樣 | `https://example.atlassian.net` |
| Create API token with scopes | 只有勾選的。插件要 `read:jira-work` 和 `read:jira-user`〔查過：[Jira Cloud 的 API 規格](https://developer.atlassian.com/cloud/jira/platform/swagger.v3.json)〕 | `https://api.atlassian.com/ex/jira/{cloudId}`，`cloudId` 從網站的 `/_edge/tenant_info` 查〔查過：[Cloud ID 的說明](https://support.atlassian.com/jira/kb/retrieve-my-atlassian-sites-cloud-id/)〕 |

少勾一項時寫「這把 API token 的權限不夠，要勾 read:jira-work 和 read:jira-user」。

密碼錯太多次，Jira 會要求輸入驗證碼。插件一次登入失敗就停下來，不會一直試。已經被要求驗證碼時，寫「登入失敗太多次，先用瀏覽器登入一次 Jira，再回來重新輸入密碼」。

## 哪些單

| 選項 | 預設 |
|---|---|
| 指派給我的 | 開 |
| 我報告的 | 開 |
| 我關注的 | 開 |

- 〔Claude 定・使用者看過 12/27〕分法照 Jira 雲端版的個人通知設定：負責人、報告人、關注、提到我〔查過：[Jira personal settings](https://support.atlassian.com/jira-software-cloud/docs/manage-your-jira-personal-settings/)〕。
- 「指派給我」和「提到我」不看這裡，跟你無關的單提到你也會通知。

## 要通知的事

〔使用者定 12/27〕預設通知哪些由 Claude 決定，使用者可以用開關調整。下表的選項和預設值是〔Claude 定・使用者看過 12/27〕。

| 選項 | 預設 | 包含 |
|---|---|---|
| 指派給我 | 開 | 負責人改成我，或別人開單時就指派給我 |
| 提到我 | 開 | 留言或描述裡有 `@我` |
| 留言 | 開 | 新的留言 |
| 狀態改變 | 開 | 狀態、解決結果 |
| 優先度、到期日改變 | 開 | |
| 改指派給別人 | 關 | 負責人改成別人 |
| 修復版本、Sprint 改變 | 關 | |
| 標題、描述改變 | 關 | |
| 新的附件 | 關 | |
| 其他欄位改變 | 關 | 標籤、模組、連結、自訂欄位等等 |

自己做的事不通知。編輯舊留言不通知。

## 使用者看到的

設定欄位。登入方式不同，下面出現的欄位不同：

| 欄位 | 什麼時候出現 | 說明文字 |
|---|---|---|
| Jira 網址 | 一直 | |
| 登入方式 | 一直 | |
| 帳號、密碼 | 選「帳號密碼」 | |
| Token | 選「Token」 | 在 Jira 的個人資料 → Personal Access Tokens 建立。 |
| Email、API token | 選「雲端版」 | 在 id.atlassian.com 的 Security → API tokens 建立。有選 scopes 的話，要勾 read:jira-work 和 read:jira-user。 |
| 多久查一次 | 一直 | |
| 哪些單 | 一直 | |
| 要通知的事 | 一直 | |
| 專案 | 一直 | |

通知的寫法是〔Claude 定・使用者看過 12/27〕，句型照 Mattermost 插件。主程式會在標題前面加「Jira：」：

| 發生的事 | 標題 | 內文第一行 | 內文第二行 |
|---|---|---|---|
| 指派給你 | 王小明 把 SHOP-123 指派給你 | 單的標題 | |
| 提到你 | 王小明 在 SHOP-123 提到你 | 單的標題 | 留言的開頭 |
| 留言 | 王小明 在 SHOP-123 留言 | 單的標題 | 留言的開頭 |
| 改狀態 | 王小明 把 SHOP-123 改成「已完成」 | 單的標題 | 進行中 → 已完成 |
| 改狀態又留言 | 王小明 把 SHOP-123 改成「已完成」 | 單的標題 | 留言的開頭 |
| 改指派給別人 | 王小明 把 SHOP-123 改指派給 李小華 | 單的標題 | 王小華 → 李小華 |
| 改其他欄位 | 王小明 改了 SHOP-123 的優先度 | 單的標題 | 中 → 高 |
| 一次改好幾個欄位 | 王小明 改了 SHOP-123 的優先度、到期日 | 單的標題 | 優先度：中 → 高、到期日：無 → 2026-12-31 |

- 閱讀畫面列出每一項改動，下面接整則留言，保留粗體、清單、表格和程式碼。
- 「打開網頁」到那張單，有留言時直接到那則留言。

## 怎麼查

Jira 自架版沒有「列出我的通知」的 API，官方的[功能需求單](https://jira.atlassian.com/browse/JSWSERVER-25810)還沒有要做〔查過 12/27〕。所以每一輪用 JQL 找最近更新、跟我有關的單，再看每張單的留言和異動紀錄。

```
每 1 分鐘（或 5 分鐘）
  │
  ├─ 用 JQL 找最近更新的單（只要編號和更新時間）
  │     updated >= -6m AND (
  │       assignee = currentUser() OR reporter = currentUser() OR watcher = currentUser()
  │       OR comment ~ "我的帳號" OR description ~ "我的帳號" )
  │
  └─ 每一張更新時間變了的單 → 查留言和異動紀錄
        ├─ 上次之後的 → 自己做的不通知，其他照「哪些單」「要通知的事」「專案」判斷
        └─ 內容太大或沒有權限 → 跳過那張單，寫一行 log
```

- 沒事的時候，一分鐘只有 1 個要求。
- 時間用「幾分鐘前」，不用日期。Jira 照每個人設定的時區解讀日期〔查過：[JQL 欄位說明](https://confluence.atlassian.com/jirasoftwareserver/advanced-searching-fields-reference-939938743.html)〕，寫「幾分鐘前」就不會差好幾個小時。
- `-6m` 是查詢間隔 1 分鐘加上重疊的 5 分鐘。離線一晚上之後，數字會變大。
- `comment ~` 只是先把可能的單找出來。有沒有真的提到你，插件再看留言裡有沒有 `[~你的帳號]`。
- 補漏一輪最多 200 張單，超過的留最新的，log 寫跳過幾張。

## 自架版和雲端版的差別

| 差別 | 自架版 | 雲端版 |
|---|---|---|
| 搜尋 | `/rest/api/2/search`，用第幾筆分頁 | `/rest/api/2/search/jql`，用 `nextPageToken` 分頁。舊的搜尋已經移除，回 410 |
| 使用者的編號 | `key`，和帳號名稱不一定一樣 | `accountId` |
| 留言裡的「@人」 | `[~帳號]` | `[~accountid:編號]` |
| 異動紀錄的順序 | 舊的在前 | 新的在前 |
| 是不是雲端版 | `deploymentType` 是 `Server`。6.3 沒有這個欄位，當成自架版 | `deploymentType` 是 `Cloud` |

〔查過 12/27〕6.3、7.0、8.20、9.12、10.4、11.0、11.3 的官方文件都有自架版那支搜尋。上表的差別在公開的 10.3 自架版和雲端版主機實際查過。

程式分成 `ServerJiraApi` 和 `CloudJiraApi`，都轉成同一種資料。後面判斷要不要通知、寫標題的程式只有一份。

## Jira 自己的上限

`ListedProjects` 是〔Claude 定〕，其他是〔Claude 定・使用者看過 12/27〕。

| 名稱 | 預設 | 意思 |
|---|---|---|
| `MaxIssuesPerRound` | 200 張 | 一輪最多看幾張單 |
| `SameAction` | 5 秒 | 同一個人的改動和留言，差多久以內算同一次 |
| `ListedProjects` | 3000 個 | 設定畫面「載入清單」最多列幾個專案 |

## 已知限制

- 在 Jira 網頁看過，Desk Notifier 不會變成已讀，也沒有「已讀同步」的開關。Jira 的 API 沒有誰讀過的資料〔查過：6.3 和 10.3 的單、留言、異動紀錄都沒有這種欄位〕。
- 單或留言被刪掉，Desk Notifier 裡的通知還在〔Claude 定・使用者看過 12/27：要逐張單去問才知道有沒有被刪〕。
- 有人把單從你這裡改指派給別人，而你不是報告人也沒有關注時，不會通知〔Claude 定・使用者看過 12/27〕。
- 編輯舊留言時才加上 `@你`，不會通知〔Claude 定・使用者看過 12/27〕。

## 怎麼驗收

準備：自己的帳號，加上一個同事幫忙改單。

1. 填網址和登入方式，按「測試連線」成功。故意選錯登入方式：寫出該改選哪一個。
2. 同事把一張單指派給你：跳「指派給你」。
3. 同事在那張單留言、在跟你無關的單 `@你`：各跳一則。
4. 同事改狀態並順便留言：只跳一則，標題是改狀態，內文是留言。
5. 同事改優先度：會跳。改修復版本：不跳。到插件打開「修復版本、Sprint 改變」，再改一次：會跳。
6. 自己在那張單留言：不跳，而且那張單之前的通知變成已讀。
7. 「專案」選「只有指定的」，打開另一個專案：這個專案的單不再跳。
8. 關掉 Desk Notifier，請同事改兩三張單，再打開：漏掉的補進清單。
9. 留言裡有清單、粗體和程式碼：閱讀畫面的排版正常。
