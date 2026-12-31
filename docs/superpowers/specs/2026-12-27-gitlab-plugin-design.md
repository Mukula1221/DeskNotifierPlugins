# GitLab 插件設計

2026-12-27。GitLab 有人請你 review、提到你、在你參與的 issue 或 MR 留言，或 pipeline 失敗時，Desk Notifier 跳通知。三家共用的規則看[共用的設計](2026-12-27-service-plugins-common-design.md)，這份只寫 GitLab 自己的。

名詞：

- **待辦**：GitLab 右上角的 To-Do List，GitLab 自己挑出來「等你處理」的事。
- **動態**：專案左邊選單 Manage → Activity 看到的事，包含別人之間的留言、開 issue、合併 MR。
- **通知等級**：GitLab 每個專案的鈴鐺選單，有 Watch、Participate、On mention、Custom、Disabled、Global。

## Claude 自己補的決定

- 〔Claude 定・使用者看過 12/27〕待辦和動態兩邊都查。待辦只有跟自己直接有關的事，專案設成 Watch 或 Custom 時要通知的留言、新 issue、合併，待辦裡沒有。
- 〔Claude 定・使用者看過 12/27〕「通知範圍」預設照 GitLab 每個專案的通知等級，另外提供「只通知我參與的」「所有動態都通知」。有人為了不收信把 GitLab 設成 Disabled，但桌面上還是想收，這時就選第二個。
- 〔Claude 定・使用者看過 12/27〕專案設成 Disabled 時，提到你、指派給你也不通知，跟 GitLab 寄信的規則一樣。GitLab 網頁上的待辦照舊會有。
- 〔Claude 定・使用者看過 12/27〕「pipeline 成功」和「MR 有新的 commit」預設關閉。這兩種量最多。GitLab 自己在大部分等級也不寄 pipeline 成功的信。
- 〔Claude 定・使用者看過 12/27〕通知等級查到後記 10 分鐘。在 GitLab 改了等級，最晚 10 分鐘後生效。
- 〔Claude 定・使用者看過 12/27〕已讀同步預設關閉，因為 GitLab 沒有「已讀」，只能把待辦標成完成。有人拿待辦當工作清單用，看過不等於做完。
- 〔Claude 定〕你已經在那張單回覆或處理過，比你更早的事就不通知。離線一晚上後補漏時才會遇到。
- 〔Claude 定〕對方送出 review 時留了言，只跳留言，不另外跳「審查了」。
- 〔Claude 定〕專案很大時，GitLab 查動態或 pipeline 會查到逾時，回 HTTP 500。這時只跳過那個專案，其他照常，並寫一行 log。Pipeline 之後會從上次查到的地方接著查，動態不會再補〔查過：在 gitlab.com 的大專案實際遇到〕。
- 〔沒查〕使用者要連的 GitLab 是哪一版。支援 13.0 到最新版，不用先知道，插件連上後會把版本寫進 log。
- 〔沒查〕待辦和動態出現的時間差多少。兩邊各跳一則的機會不大，驗收時確認。

## 通知範圍

〔使用者定 12/27〕每個 repo 要通知哪些事，讀 GitLab 上那個專案自己的設定。

一個專案用哪個等級，照 GitLab 寄信的順序找〔查過：[Notification scope](https://docs.gitlab.com/user/profile/notifications/#notification-scope)、[`notification_recipient.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/models/notification_recipient.rb)〕：

1. 專案自己的設定。
2. 是 Global 的話，看它所在的群組，再往上一層一層找，用第一個不是 Global 的。
3. 都是 Global，用你帳號的全域設定。沒改過的帳號是 Participate〔查過：[`user.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/models/user.rb) 的 `DEFAULT_NOTIFICATION_LEVEL`〕。

每個等級通知哪些事〔查過：[官方對照表](https://docs.gitlab.com/user/profile/notifications/#issue-merge-request-and-epic-events)和上面那個程式〕：

| 發生的事 | Watch | Participate | On mention | Custom | Disabled |
|---|---|---|---|---|---|
| 提到你、指派給你、請你 review | 通知 | 通知 | 通知 | 通知 | 不通知 |
| 你參與的 issue、MR：留言、審查結果、不能合併、關閉、合併、重新打開 | 通知 | 通知 | 不通知 | 通知 | 不通知 |
| 你沒參與的：留言、新的 issue 和 MR、關閉、合併、重新打開 | 通知 | 不通知 | 不通知 | 在 GitLab 勾了那一項才通知 | 不通知 |
| 你觸發的 pipeline 失敗、修好 | 通知 | 通知 | 不通知 | 通知，除非在 GitLab 取消那一項 | 不通知 |
| 你觸發的 pipeline 成功、你參與的 MR 有新的 commit | 看插件的開關 | 看插件的開關 | 不通知 | 看插件的開關 | 不通知 |

- 「參與」用 GitLab 自己的判斷：你開的、被指派、當 reviewer、留過言、被提到過，或手動按了「Notifications on」。單張 issue 和 MR 的 API 有 `subscribed` 欄位〔查過：[MR API](https://docs.gitlab.com/api/merge_requests/)〕。
- Commit、snippet、設計圖上的留言，API 沒有「有沒有參與」的資料。這些留言只有專案是 Watch、Custom 勾了留言，或提到你時才通知〔Claude 定・使用者看過 12/27〕。
- 不屬於任何專案的待辦不看等級，例如 SSH key 快到期〔Claude 定・使用者看過 12/27〕。
- 選「只通知我參與的」時，每個專案都當成 Participate。選「所有動態都通知」時，都當成 Watch〔Claude 定・使用者看過 12/27〕。

## 要通知的事

選項和預設值都是〔Claude 定・使用者看過 12/27〕。

| 選項 | 預設 | 從哪裡來 |
|---|---|---|
| 請我 review、請我核准 | 開 | 待辦 `review_requested`、`approval_required`、`added_approver` |
| 指派給我 | 開 | 待辦 `assigned` |
| 提到我 | 開 | 待辦 `mentioned`、`directly_addressed`，或留言裡有 `@我的帳號` |
| MR 的審查結果：核准、要求修改 | 開 | 待辦 `review_submitted`、`review_approved`、`review_changes_requested`，動態 `approved` |
| 我的 MR 不能合併 | 開 | 待辦 `unmergeable`、`merge_train_removed` |
| Pipeline 失敗、修好 | 開 | 待辦 `build_failed`，加上我觸發的 pipeline |
| Pipeline 成功 | 關 | 我觸發的 pipeline |
| 留言 | 開 | 動態 `commented on` |
| 新的 issue | 開 | 動態 `opened` |
| 新的 MR | 開 | 動態 `opened` |
| Issue 關閉、重新打開 | 開 | 動態 `closed`、`opened` |
| MR 合併、關閉、重新打開 | 開 | 動態 `accepted`、`closed`、`opened` |
| MR 有新的 commit | 關 | 動態 `pushed to`，再找那個分支的 MR |
| 其他待辦 | 開 | 其他的待辦，例如有人申請加入群組、SSH key 快到期，和以後新增的種類 |

- GitLab 的動態把「開新的」和「重新打開」都叫 `opened`〔查過：[`event.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/models/event.rb)〕。插件看那張單的建立時間分辨。
- 自己做的事不通知，自己按「Add to To-Do List」的也不通知。Pipeline 失敗和 MR 不能合併的待辦，作者欄寫的是你自己，要除外〔查過：[`todo_service.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/services/todo_service.rb)〕。
- 同一則留言在待辦和動態都有時，用留言編號認出來，只通知一次。
- 有人開 MR 的同時請你 review，只通知「請你 review」，不另外通知「新的 MR」。
- 同一個分支的 pipeline 失敗，5 分鐘內只通知一次。MR 的待辦和 pipeline 清單會各出現一次。

GitLab 的 Custom 還有幾項插件做不到，因為待辦和動態都沒有：別人之間改指派、別人之間改 reviewer、設成自動合併、issue 明天到期、發布 release、專案搬移、新的 epic〔查過：[通知設定 API](https://docs.gitlab.com/api/notification_settings/)的清單，對照[動態 API](https://docs.gitlab.com/api/events/)〕。

## 使用者看到的

設定欄位（共用設計「設定畫面」的 GitLab 那一欄）：

| 欄位 | 說明文字 |
|---|---|
| GitLab 網址 | |
| Token | 在 GitLab 的 Edit profile → Access → Personal access tokens 建立，權限勾 read_api。 |
| 多久查一次 | |
| 通知範圍 | 照 GitLab 的設定時，你沒參與的 issue 和 MR，要在專案的鈴鐺選 Watch，或在 Custom 勾起來才會通知。選 Disabled 就全部不通知。不想改 GitLab 的話，選「所有動態都通知」。 |
| 要通知的事 | |
| 專案 | |
| 已讀時把 GitLab 的待辦標成完成 | Token 的權限要改勾 api。 |

- 設定畫面要寫出 GitLab 那邊要設定什麼，不去改使用者的 GitLab〔使用者定 12/28〕。寫在「通知範圍」底下〔Claude 定：沒改過設定的帳號是 Participate，「留言」「新的 issue」都勾了，沒參與的還是不會通知，從畫面看不出原因〕。

通知的寫法是〔Claude 定・使用者看過 12/27〕，句型照 Mattermost 插件。主程式會在標題前面加「GitLab：」：

| 發生的事 | 標題 | 內文第一行 | 內文第二行 |
|---|---|---|---|
| 請你 review、請你核准 | 王小明 請你 review shop-web!12 | MR 的標題 | 說明的開頭 |
| 指派給你 | 王小明 把 shop-web#34 指派給你 | issue 的標題 | 說明的開頭 |
| 提到你 | 王小明 在 shop-web!12 提到你 | MR 的標題 | 留言的開頭 |
| 留言 | 王小明 在 shop-web!12 留言 | MR 的標題 | 留言的開頭 |
| 核准、要求修改 | 王小明 核准 shop-web!12 | MR 的標題 | |
| 送出 review，沒有核准也沒有留言 | 王小明 審查了 shop-web!12 | MR 的標題 | |
| 開新的 | 王小明 開了 shop-web#34 | issue 的標題 | 說明的開頭 |
| 關閉、重新打開 | 王小明 關閉 shop-web#34 | issue 的標題 | |
| 合併 | 王小明 合併 shop-web!12 | MR 的標題 | |
| 新的 commit | 王小明 推了新的 commit 到 shop-web!12 | MR 的標題 | |
| 不能合併 | shop-web!12 不能合併 | MR 的標題 | |
| Pipeline 失敗、修好、成功 | shop-web 的 pipeline 失敗 | 分支 main | |
| Commit、snippet、設計圖上的留言 | 王小明 在 shop-web 的 commit 留言 | commit 的標題 | 留言的開頭 |
| 其他待辦 | SSH key 快到期 | 待辦的內容 | |

- `!12` 是 MR、`#34` 是 issue，跟 GitLab 網頁的寫法一樣。
- 閱讀畫面顯示整則留言或整份說明，照 Markdown 排版。「打開網頁」直接到那則留言。
- 在 GitLab 把待辦按成完成，或 GitLab 自己把它完成（例如你合併了那個 MR），Desk Notifier 的那一則也變成已讀。

## 怎麼查

```
每 1 分鐘（或 5 分鐘）
  │
  ├─ GET /todos                     還沒完成的待辦
  │     └─ 之前通知過、現在不在清單上的 → 標成已讀
  ├─ GET /events?scope=all          所有專案最新 20 筆動態
  │     └─ 20 筆都是新的，中間可能有漏 → 找出這段時間有動靜的專案，逐個補
  ├─ 每一筆新的動態
  │     ├─ 自己做的 → 不通知，之前那張單的通知標成已讀
  │     ├─ 查專案的通知等級（記 10 分鐘）
  │     └─ 查那張 issue 或 MR → 我有沒有參與、標題、說明
  └─ 我最近 24 小時推過或合併過的專案 → 查我觸發的 pipeline
```

- 沒事的時候，一分鐘只有 2 個要求。24 小時內推過或合併過的專案，每個多 1 個。
- `GET /events?scope=all` 一次就能看所有專案，但固定只給最新 20 筆，13.0 到最新版都一樣〔查過：[`event_collection.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/app/models/event_collection.rb)〕。所以離線一晚上之後要逐個專案補。
- 找有動靜的專案用 `GET /projects?membership=true&last_activity_after=…`，時間往前多抓 1 小時。GitLab 的專案活動時間最多會慢 1 小時才更新〔查過：[專案 API](https://docs.gitlab.com/api/projects/)〕。
- 「修好」的意思是這次成功、同一個分支的上一次失敗。查到成功時再問上一次的結果。
- 「要通知的事」裡動態那幾項全部沒勾時，不查動態。Pipeline 兩項都沒勾時，不查 pipeline。

## 新舊版本

| 差別 | 怎麼處理 |
|---|---|
| 待辦的種類：13.0 有 7 種，現在有 20 幾種 | 不認得的歸在「其他待辦」 |
| 17.8 之前，同一張單的待辦還沒完成時，再提到你不會多一筆待辦 | 從動態的留言找 `@我的帳號`，一樣會通知 |
| 13.3 以前的動態沒有編號 | 用時間、專案、動作、對象和作者合起來當編號，判斷通知過沒有 |
| 新版動態把 issue 寫成 `WorkItem` | 當成 issue |
| 新版的 token 可以只給部分權限 | 少了權限時，從 GitLab 的回應取出權限名稱，寫出要補哪一項 |

〔查過〕比對了 13.0、14.0、15.0、16.0、17.0、18.0 和開發中的最新版（19.8）的原始碼。待辦、動態、通知設定、單張 issue 和 MR 的網址都一樣，插件用到的欄位差別只有上表這幾項。

## Token

- 只收通知：勾 `read_api`。待辦、動態、通知設定、專案、pipeline 都讀得到〔查過：[`api.rb`](https://gitlab.com/gitlab-org/gitlab/-/blob/master/lib/api/api.rb)〕。
- 要用已讀同步：勾 `api`，這個權限可以改 GitLab 上的東西。
- Token 到期後 GitLab 回 401，插件停下來請使用者換一把。新版 GitLab 預設最長 365 天就到期〔查過：[Access token expiration](https://docs.gitlab.com/user/profile/personal_access_tokens/#access-token-expiration)〕。
- 只勾了別的權限時，GitLab 回 403 `insufficient_scope`，插件寫「這把 token 的權限不夠，要勾 read_api」。

使用者填的網址後面帶了群組或專案時，從最長的路徑往回試，找到 GitLab 的 API 為止，做法和 Mattermost 插件一樣。

## GitLab 自己的上限

最後三個是〔Claude 定〕，其他是〔Claude 定・使用者看過 12/27〕。

| 名稱 | 預設 | 意思 |
|---|---|---|
| `SettingsCache` | 10 分鐘 | 通知等級和專案資料記多久 |
| `TodoPages` | 5 頁，每頁 100 筆 | 待辦最多看幾頁 |
| `CatchUpProjects` | 50 個 | 逐個專案補動態時，最多補幾個專案 |
| `CatchUpPages` | 3 頁，每頁 100 筆 | 每個專案最多補幾頁 |
| `PipelineLookback` | 24 小時 | 多久內推過的專案才查 pipeline |
| `SamePipeline` | 5 分鐘 | 同一個分支的 pipeline 失敗，多久內只通知一次 |
| `SameAction` | 2 分鐘 | 同一個人的待辦和動態，差多久以內算同一件事 |
| `ListedProjects` | 3000 個 | 設定畫面「載入清單」最多列幾個專案 |

## 已知限制

- 手動關掉某一張單的通知（Notifications off），但專案設成 Watch 時，插件還是會通知那張單。API 分不出「沒參與」和「手動關掉」〔查過：兩種都是 `subscribed: false`〕。
- 排程觸發的 pipeline 失敗，那個專案 24 小時內沒推過東西的話不會通知〔Claude 定・使用者看過 12/27：不想每分鐘把所有專案的 pipeline 都查一遍〕。
- 說明和留言裡的圖片，GitLab 17.4 以上才看得到，更舊的版本是可以點的連結〔查過：下載的 API 從 17.4 開始有〕。貼別的網站網址的圖片都是連結，原因在主程式的 `2026-12-31-comment-images-design.md`。

## 怎麼驗收

準備：一個測試專案，加上另一個帳號（同事幫忙，或自己的第二個帳號）。

1. 填網址和 `read_api` 的 token，按「測試連線」成功。
2. 對方開一個 MR 請你 review：只跳一則「請你 review」，點「打開網頁」到那個 MR。
3. 對方在 MR 留言、在留言裡 `@你`：各跳一則，內文是留言的開頭。
4. 在 GitLab 把那個待辦按成完成：下一輪 Desk Notifier 的那一則變成已讀。
5. 把專案設成 Watch，對方開一個跟你無關的 issue：會跳。改成 Participate，等 10 分鐘，再開一個：不跳。
6. 在插件取消勾選「留言」，對方再留言：不跳。
7. 「專案」選「除了勾選的」，勾那個專案，對方再請你 review：不跳。
8. 推一個會失敗的 commit：跳「pipeline 失敗」。修好再推：跳「修好了」。
9. 關掉 Desk Notifier，請對方做兩三件事，再打開：漏掉的補進清單。
