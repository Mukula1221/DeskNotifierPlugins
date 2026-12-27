# GitHub 插件設計

2026-12-27。GitHub 有人請你 review、提到你、在你參與的 issue 或 PR 留言，或 Actions 失敗時，Desk Notifier 跳通知。三家共用的規則看[共用的設計](2026-12-27-service-plugins-common-design.md)，這份只寫 GitHub 自己的。

名詞：

- **通知收件匣**：GitHub 右上角的收件匣圖示，網址是 `https://github.com/notifications`。
- **Watch**：每個 repo 右上角的選單，有 Participating and @mentions、All Activity、Ignore、Custom。Custom 可以只勾 Issues、Pull requests、Releases、Discussions、Security alerts。

## Claude 自己補的決定

- 〔Claude 定・使用者看過 12/27〕讀通知收件匣，不自己去讀每個 repo 的 Watch 設定再判斷。GitHub 先照每個 repo 的設定過濾，才把通知放進收件匣，所以讀到的就是照設定的結果。Custom 勾了哪些，API 也讀不到〔查過：[repo 訂閱 API](https://docs.github.com/en/rest/activity/watching) 只有 `subscribed` 和 `ignored`〕。
- 〔Claude 定・使用者看過 12/27〕收件匣只寫「哪個 PR 有新動靜」，不寫誰做了什麼。插件另外用 GraphQL（GitHub 的另一種查詢 API）查那個 issue 或 PR 最近發生的事，通知才寫得出「octocat 核准 shop-web#12」。
- 〔Claude 定・使用者看過 12/27〕「Actions 成功、取消」和「PR 有新的 commit」預設關閉，因為量最多。
- 〔Claude 定・使用者看過 12/27〕已讀同步預設關閉，跟 Mail2000、Mattermost 一樣。同一個 issue 或 PR 的通知在 Desk Notifier 都看過了，才在 GitHub 標成已讀。
- 〔Claude 定・使用者看過 12/27〕不指定 API 版本。沒指定時，GitHub 用還在支援的最舊版本，不會因為版本停用而突然不能用〔查過：[API Versions](https://docs.github.com/en/rest/about-the-rest-api/api-versions)〕。
- 〔Claude 定〕GitHub 只給 commit 寫好的時間，不給推上來的時間。插件記住看過哪些 commit，沒看過的就是新推的。第一次看到的 PR 沒有紀錄可以比，時間軸上又沒有別的事時，寫「shop-web#12 有新的 commit」〔查過：公開 repo 的 24 個 PR、93 個 commit，時間軸都照寫好的時間排，看不出哪些是後來推的〕。
- 〔Claude 定〕看不到內容的 PR（token 沒勾 `repo` 的私人 repo），「有人請你 review」只說一次，之後的更新寫「有新動靜」。GitHub 給的原因不會變，每次照寫的話，別人留言也會寫成請你 review。討論區和 commit 的「提到你」也一樣。
- 〔Claude 定〕一次請好幾個團隊 review 時，GitHub 每個團隊各記一筆，只通知一則。有直接請你的話，寫「請你 review」。
- 〔Claude 定〕同步已讀之前，先問那個 PR 有沒有還沒看過的新動靜，有的話先不標。GitHub 只能整個 PR 一起標，不先問的話，剛好進來的留言就不會通知。
- 〔Claude 定〕「載入清單」列三種 repo：自己有權限的、Watch 的、最近收過通知的。只列 Watch 的話，沒有 Watch 任何 repo 的人會看到空的清單。
- 〔查過〕Actions 失敗的那一筆，欄位和標題的寫法跟程式讀的一樣。2026-12-28 用真的帳號收到一筆，插件一分鐘內就通知。
- 〔沒查〕其他種類的通知，收件匣的真實回應。每一筆的欄位只比對了官方文件，驗收時確認。GraphQL 用公開 repo 的 19 個 issue 和 PR 實際查過，都讀得懂。
- 〔沒查〕在網頁讀過之後，收件匣多久會更新。
- 〔沒查〕只勾 `notifications` 的 token，能不能查到公開 repo 誰做了什麼。查不到時只寫標題，通知照跳。

## 通知範圍

〔使用者定 12/27〕每個 repo 要通知哪些事，讀 GitHub 上那個 repo 自己的設定。

| 選項 | 意思 |
|---|---|
| 照 GitHub 每個 repo 的 Watch 設定（預設） | 收件匣有什麼就通知什麼 |
| 只通知我參與的 | 只留你開的、被指派、被提到、請你 review、留過言的。Watch 整個 repo 收到的不通知 |

- 「只通知我參與的」由插件自己過濾：原因是 `subscribed`（因為 Watch 才收到）的不通知。不用 API 的 `participating` 參數，因為 Actions 失敗和安全警示可能會一起被濾掉〔Claude 定・使用者看過 12/27〕。
- 想多收某個 repo 的事，到 GitHub 那個 repo 的 Watch 選單改。
- GitHub 從 2025 年 5 月起不會自動 Watch 新的 repo〔查過：[公告](https://github.blog/changelog/2025-05-22-sunset-of-automatic-watching-of-repositories-and-teams/)〕，自己開的也一樣〔查過：一個有 6 個 repo 的帳號，Watch 是 0 個〕。沒有 Watch 的 repo，只有你參與的事會進收件匣，在插件勾了那個 repo 也一樣。
- Actions 的結果要 Watch 那個 repo，再到 GitHub 的 Settings → Notifications → System → Actions 選「On GitHub」，才會進收件匣。同一個選單勾了「Only notify for failed workflows」時，只有失敗的會進來，Email 和 On GitHub 共用這個勾選〔查過：[Managing GitHub Actions notifications](https://docs.github.com/en/subscriptions-and-notifications/how-tos/managing-github-actions-notifications)，和 GitHub 的設定頁〕。
- GitHub 的 Settings → Notifications 要打開「On GitHub」，收件匣才會有東西〔查過：[Configuring notifications](https://docs.github.com/en/subscriptions-and-notifications/get-started/configuring-notifications)〕。只開 Email 的話，插件什麼都收不到。

## 要通知的事

選項和預設值都是〔Claude 定・使用者看過 12/27〕。

| 選項 | 預設 | 怎麼判斷 |
|---|---|---|
| 請我 review、請我核准部署 | 開 | 有人把我或我的團隊加成 reviewer，或原因是 `approval_requested` |
| 指派給我 | 開 | 有人把我加成負責人 |
| 提到我 | 開 | 留言、說明或 review 裡有 `@我的帳號` |
| 提到我的團隊 | 開 | 原因是 `team_mention` |
| PR 的審查結果：核准、要求修改 | 開 | 有人送出 review |
| 留言 | 開 | 新的留言，或 review 只留言沒有核准 |
| 新的 issue | 開 | issue 剛開 |
| 新的 PR | 開 | PR 剛開 |
| Issue 關閉、重新打開 | 開 | |
| PR 合併、關閉、重新打開 | 開 | |
| PR 有新的 commit | 關 | |
| 新版本（Release） | 開 | |
| 討論區（Discussions） | 開 | |
| Actions 失敗 | 開 | 標題寫 failed |
| Actions 成功、取消 | 關 | 標題寫 succeeded、cancelled、skipped |
| 安全警示 | 開 | 原因是 `security_alert` |
| 其他 | 開 | 邀請加入 repo 等等，和以後新增的種類 |

- 收件匣的「原因」不能直接拿來當種類。你被請過 review 的 PR，之後別人留言，原因還是寫 `review_requested`〔查過：[原因照固定的優先順序選一個](https://docs.github.com/en/subscriptions-and-notifications/concepts/about-notifications#reasons-for-receiving-notifications)〕。所以種類看實際發生的事，查不到時才看原因。
- 一個 PR 在兩輪查詢之間有三則留言，就通知三則。一個 PR 一輪最多 20 則，留最新的〔Claude 定・使用者看過 12/27〕。
- 自己做的事不通知。

## 使用者看到的

設定欄位（共用設計「設定畫面」的 GitHub 那一欄）：

| 欄位 | 說明文字 |
|---|---|
| GitHub 網址 | 公司自己架的 GitHub Enterprise 才要改。 |
| Token | 要 classic token，權限勾 notifications。要看私人 repo 的內容，再勾 repo。 |
| 多久查一次 | |
| 通知範圍 | 要到 GitHub 的 Settings → Notifications 選「On GitHub」才收得到。沒有 Watch 的 repo，只會通知你參與的。 |
| 要通知的事 | Actions 的結果要 Watch 那個 repo，再到 GitHub 的 Settings → Notifications → Actions 選「On GitHub」。要收成功的，取消同一個選單的「Only notify for failed workflows」。 |
| Repo | |
| 已讀狀態同步到 GitHub | 同一個 issue 或 PR 的通知都看過，才會標成已讀。 |

- 設定畫面要寫出 GitHub 網站上要打開什麼〔使用者定 12/28〕。寫在「通知範圍」和「要通知的事」底下〔Claude 定：沒選「On GitHub」時什麼都收不到，「測試連線」卻會成功，從畫面看不出原因〕。

通知的寫法是〔Claude 定・使用者看過 12/27〕，句型照 Mattermost 插件。主程式會在標題前面加「GitHub：」：

| 發生的事 | 標題 | 內文第一行 | 內文第二行 |
|---|---|---|---|
| 請你 review | octocat 請你 review shop-web#12 | PR 的標題 | 說明的開頭 |
| 指派給你 | octocat 把 shop-web#34 指派給你 | issue 的標題 | 說明的開頭 |
| 提到你、提到你的團隊 | octocat 在 shop-web#12 提到你 | PR 的標題 | 留言的開頭 |
| 留言 | octocat 在 shop-web#12 留言 | PR 的標題 | 留言的開頭 |
| 核准、要求修改 | octocat 核准 shop-web#12 | PR 的標題 | review 的開頭 |
| 開新的 | octocat 開了 shop-web#34 | issue 的標題 | 說明的開頭 |
| 合併、關閉、重新打開 | octocat 合併 shop-web#12 | PR 的標題 | |
| 新的 commit | octocat 推了 3 個 commit 到 shop-web#12 | PR 的標題 | 最後一個 commit 的標題 |
| 新版本 | shop-web 發布 v1.2.0 | Release 的標題 | 說明的開頭 |
| Actions | shop-web 的 Actions 失敗 | workflow 名稱和分支 | |
| 請你核准部署 | octocat 請你核准 shop-web 的部署 | | |
| 討論區 | shop-web 的討論有新動靜 | 討論的標題 | |
| commit 上的留言 | shop-web 的 commit 有新留言 | commit 的標題 | |
| 安全警示 | shop-web 有安全警示 | 警示的標題 | |
| 邀請加入 repo | shop 邀請你加入 web | | |
| 看不到內容，但知道原因 | 有人請你 review shop-web#12 | PR 的標題 | |
| 查不到發生什麼事 | shop-web#12 有新動靜 | PR 的標題 | |

- 人名用 GitHub 帳號，跟 GitHub 網頁一樣。
- 閱讀畫面顯示整則留言或整份說明，照 Markdown 排版。「打開網頁」直接到那則留言。
- 在 GitHub 讀過或按 Done 之後，Desk Notifier 裡同一個 issue 或 PR 的通知都變成已讀。

## 怎麼查

```
每 1 分鐘（或 5 分鐘，GitHub 要求慢一點時照 GitHub 的）
  │
  ├─ GET /notifications                還沒讀的通知
  │     └─ 之前通知過、現在不在清單上的 → 標成已讀
  ├─ 有新動靜的 issue 和 PR → GraphQL 一次查 20 個，問最近發生的事
  │     └─ 沒有權限或查不到 → 只用收件匣的標題和原因
  ├─ Release → 查說明
  └─ Actions、安全警示、討論 → 只用標題
```

- 沒事的時候，一分鐘只有 1 個要求。GitHub 的上限是一小時 5000 個。
- GitHub 在回應的 `X-Poll-Interval` 寫最快多久能查一次，插件照做〔查過：[通知 API](https://docs.github.com/en/rest/activity/notifications)〕。
- Actions、安全警示和討論，GitHub 不一定給對應的網址。給不出來時，「打開網頁」開那個 repo 的 Actions、Security 或 Discussions 頁面。Gitify（開源的 GitHub 桌面通知程式）也是這樣做〔查過：[它的原始碼](https://github.com/gitify-app/gitify)〕。

## 哪些 GitHub 能用

| 網址 | 查詢送到哪裡 |
|---|---|
| `https://github.com` | `https://api.github.com` |
| `https://example.ghe.com`（GitHub 代管、資料放指定地區） | `https://api.example.ghe.com` |
| 其他，例如 `https://github.example.com`（自己架的 GitHub Enterprise Server） | `https://github.example.com/api/v3`，GraphQL 是 `/api/graphql` |

〔查過〕github.com 和 GitHub Enterprise Server 3.20、3.23 的通知 API 文件，網址、欄位和 token 規定都一樣。2026-03-10 版 API 的不相容改動裡，通知那幾支只動到 repo 資料的欄位，插件用不到那些欄位。

## Token

- 只能用 classic token。GitHub 的通知 API 不接受 fine-grained token〔查過：[通知 API](https://docs.github.com/en/rest/activity/notifications)〕。使用者貼了 `github_pat_` 開頭的 token 時，插件不送出去，直接寫「GitHub 的通知只能用 classic token」。
- 只勾 `notifications`：全部的通知都收得到。私人 repo 的通知只有標題，沒有誰做的和內容。
- 加勾 `repo`：私人 repo 也看得到內容。這個權限也能改 repo，classic token 沒有「只能讀」的選項。
- 組織開了 SSO 時，要在 GitHub 的 token 頁面按「Configure SSO」授權那個組織，不然看不到那個組織的通知。

## GitHub 自己的上限

最後三個是〔Claude 定〕，其他是〔Claude 定・使用者看過 12/27〕。

| 名稱 | 預設 | 意思 |
|---|---|---|
| `ThreadPages` | 5 頁，每頁 50 筆 | 還沒讀的通知最多看幾頁 |
| `ThreadsPerQuery` | 20 個 | 一次 GraphQL 查幾個 issue 或 PR |
| `EventsPerThread` | 20 件 | 一個 issue 或 PR 看最近的幾件事，所以一輪最多通知這麼多則 |
| `Slack` | 1 分鐘 | 收件匣的時間和事情發生的時間會差一點，往前多看多久 |
| `SameAction` | 2 分鐘 | 同一個人的兩件事，差多久以內算同一次動作 |
| `ListedRepos` | 1000 個 | 設定畫面「載入清單」最多列幾個 repo，先列最近有人推 commit 的。一頁 100 個大約要 1 秒，主程式最多等 30 秒 |

## 已知限制

- 在 Desk Notifier 標成未讀，GitHub 不會跟著變。GitHub 沒有標成未讀的 API〔查過：[通知 API](https://docs.github.com/en/rest/activity/notifications) 只有標成已讀和 Done〕。
- 在 GitHub 只看了一個 PR 的其中一則留言，那個 PR 的通知會全部變成已讀，因為 GitHub 以整個 PR 記已讀〔查過：收件匣一個 PR 只有一筆〕。
- GitHub 的收件匣只留 3 個月〔查過：[Notification retention policy](https://docs.github.com/en/subscriptions-and-notifications/concepts/about-notifications#notification-retention-policy)〕，不影響 30 天的補漏。

## 怎麼驗收

準備：一個自己的測試 repo，加上另一個 GitHub 帳號。

1. 填 classic token，按「測試連線」成功。貼 fine-grained token：寫出只能用 classic token。
2. 對方開 PR 請你 review：跳「請你 review」，點「打開網頁」到那個 PR。
3. 對方在同一個 PR 留兩則言：跳兩則「留言」，不是「請你 review」。
4. 在 GitHub 網頁打開那個 PR：Desk Notifier 裡那個 PR 的通知都變成已讀。
5. 對方開一個跟你無關的 issue，repo 設成 All Activity：會跳。改成 Participating：再開一個，不跳。
6. 「通知範圍」選「只通知我參與的」，repo 設成 All Activity，對方再開一個：不跳。
7. 推一個會失敗的 Actions：跳「Actions 失敗」。
8. 打開「已讀狀態同步到 GitHub」，在 Desk Notifier 看過那個 PR 的全部通知：GitHub 收件匣也變成已讀。
9. 換成只勾 `notifications` 的 token，在私人 repo 做第 2 步：跳通知，但只有標題。
