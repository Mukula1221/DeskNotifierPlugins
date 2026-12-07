# Mattermost 11.9.1 的通知相關行為

這份紀錄是插件實作的依據。Task 2 之後，Mattermost 的行為以這份為準。內容全部從 Mattermost 的原始碼讀出來，沒有連過真的主機。

- 版本：GitHub `mattermost/mattermost` 的 tag `v11.9.1`。`server/public/model/version.go` 第 16 行列了 `"11.9.1"`，確認是同一版。
- 連結格式：`https://github.com/mattermost/mattermost/blob/v11.9.1/{路徑}#L{行號}`。例如 `mention_parser_standard.go:30-93` 的連結是 `https://github.com/mattermost/mattermost/blob/v11.9.1/server/channels/app/mention_parser_standard.go#L30-L93`。
- 下面寫「`檔案:行號`」時，有寫完整路徑的照寫的找。沒寫完整路徑的照這張表補前面的資料夾。只寫「`:行號`」時是同一段前面提過的那個檔案。

  | 簡寫 | 完整路徑 |
  |---|---|
  | `notification.go`、`mention_*.go`、`channel.go`、`user.go`、`post.go`、`preference.go`、`login.go`、`authentication.go`、`web_broadcast_hooks.go`、`notification_push.go` | `server/channels/app/` |
  | `api4/…` | `server/channels/api4/` |
  | `web/…`、`handlers.go` | `server/channels/web/` |
  | `channel_store.go`、`post_store.go`、`thread_store.go` | `server/channels/store/sqlstore/` |
  | `config.go`、`thread.go`、`channel_member.go`、`websocket_message.go`、`client4.go` | `server/public/model/` |
  | `markdown/…` | `server/public/shared/markdown/` |
  | `i18n.go` | `server/public/shared/i18n/` |
  | `zh-TW.json` | `server/i18n/` |
  | `notification_test.go`、`mention_parser_standard_test.go` | `server/channels/app/` |
  | `notification_actions.tsx`、`new_post.ts` | `webapp/channels/src/actions/` |
- 「伺服器」指 `server/`，「網頁版」指 `webapp/`。桌面版（Desktop App）跑的是同一份網頁版程式，只是最後顯示通知時改呼叫桌面版的介面（`webapp/channels/src/actions/notification_actions.tsx:426-428`），所以下面講網頁版的地方，桌面版都一樣。
- 標【推論】的是從程式推出來、沒有找到直接寫明的地方。標【查不到】的是找不到根據，照設計文件的預設做法。

---

## 和設計文件不同的地方

### 一、和設計文件衝突，要改做法

1. **`channel_viewed` 事件在 11.9.1 不存在。** 使用者打開頻道時，伺服器推送的是 `multiple_channels_viewed`，資料是 `channel_times`：一個「頻道識別碼 → 時間（毫秒）」的物件。設計文件第 6 節「在網頁看過就收回」和第 11 節「3 秒內收到 `channel_viewed` 就不跳」都要改成這個事件。詳見第 5 題。
2. **`posted` 事件的 `followers` 不是追蹤者名單。** 裡面最多只有自己的識別碼。而且只有在「伺服器沒停用收合回覆、使用者開著收合回覆、自己追蹤這個討論串、自己的桌面通知設定允許」全部成立時才會出現。使用者把桌面通知設成「不要」，或把討論串通知設成「只有提到我」，`followers` 就不會出現，但使用者其實還是追蹤者。設計文件第 7 節說「即時收到的 `posted` 事件可能附了追蹤者名單」，實作不能拿 `followers` 判斷是不是追蹤者，要查 REST API。詳見第 3、4 題。
3. **「工具開著時使用者一定在線上」不成立，`@here` 會受影響。** 伺服器只在使用者「當下狀態是線上（`online`）」時把 `@here` 算成提到他。插件連上 WebSocket 時伺服器會把狀態設成線上，但之後伺服器每次收到 WebSocket 的 pong 回應都會檢查：超過 `UserStatusAwayTimeout`（預設 300 秒）沒有活動，就改成「離開（`away`）」。使用者手動設成離開、請勿打擾、離線時，伺服器也不會改回線上。所以伺服器的 `mentions` 名單常常不會因為 `@here` 列入使用者。設計文件第 7 節「工具開著時使用者一定在線上，所以照算」的前提不對。要決定插件怎麼做，見下面「要決定的事」第 1 題。設計文件第 5 節帳號欄位的說明「工具開著時，Mattermost 會顯示你在線上」也只有剛連上的前 5 分鐘左右成立【推論：依 pong 時檢查閒置時間的程式推出，沒實測】。
4. **網頁版會跳「有人把你加進頻道」這種系統訊息。** 訊息種類是 `system_add_to_channel`，而且 `props.addedUserId` 是自己時，網頁版照樣跳通知，伺服器也把它算成提到你。設計文件第 6 節寫「系統訊息不跳」。見「要決定的事」第 2 題。
5. **網頁版只排除「自己發、而且不是 webhook 發的」訊息。** 訊息的 `props.from_webhook` 是 `"true"` 時，就算 `user_id` 是自己，網頁版也照跳。伺服器在私訊裡也把 webhook 發的訊息算進 `mentions`。設計文件第 6 節寫「自己發的訊息不跳」。見「要決定的事」第 3 題。

### 二、設計文件沒寫到，照原始碼補上的規則

6. **`@channel`、`@all`、`@here` 還有三個伺服器條件。** 頻道成員人數大於或等於 `MaxNotificationsPerChannel`（預設 1000）時不算。發文的人在這個頻道沒有 `use_channel_mentions` 權限時不算。修改頻道標題、頻道用途的系統訊息裡的不算（系統訊息本來就不跳，不影響）。詳見第 1 題。
7. **靜音頻道裡的 `@channel` 預設不算。** 頻道成員的 `ignore_channel_mentions` 是 `"default"`、而且 `mark_unread` 是 `"mention"`（靜音）時，伺服器把整個頻道的提及當成忽略。靜音頻道本來就不跳，所以只影響「拿 `mentions` 名單比對」的 log。
8. **比對規則的細節。** `first_name` 的大小寫看名字本身：名字全小寫時不分大小寫，名字裡有大寫時要完全相同才算。`mention_keys` 不分大小寫。中文、日文、韓文這類非 ASCII 的關鍵字用「字串包含」比對，不看字的邊界。`@帳號` 後面直接接中文（例如 `@ming請看`）不算。網址、表情符號 `:smile:`、連結的網址和標題裡的字不算。訊息附件（attachment）的 `pretext`、`text` 和欄位值裡的字也要算。完整規則見第 1 題。
9. **伺服器的 `mentions` 名單不只是「提到你」。** 群組私訊的每一則都列全部成員。私訊列對方。沒開收合回覆的使用者，`comments` 設定會讓討論串回覆也列進去。有人把你加進頻道的系統訊息也列進去。拿 `mentions` 和插件判斷比對時，要先排除這幾種，不然 log 會一直報不一致。
10. **刪掉討論串的第一則，回覆會一起被刪，但只推一個 `post_deleted`。** 收到 `post_deleted` 而且被刪的那則 `root_id` 是空字串時，要連這個討論串裡回覆的通知一起收回。詳見第 5 題。
11. **收合回覆開著時，討論串回覆的通知要看 `desktop_threads`，不是 `comments`。** 設計文件第 7 節的理由寫「`comments` 在 Mattermost 的預設值可能是不通知」。查證結果：`comments` 預設是 `"never"`（不通知），但 `comments` 只在沒開收合回覆時有作用。11.9.1 的收合回覆預設是 `always_on`，這時網頁版看的是 `desktop_threads`，預設 `"all"`。設計的決定（只看插件的開關）不用改，只是理由要更正。
12. **`posted` 事件給的名字不能直接當通知標題。** `sender_name` 固定是 `@帳號`。私訊的 `channel_display_name` 是 `@寄件人帳號`，群組私訊是全部成員帳號用逗號接起來。要顯示姓名、暱稱，得另外查使用者。詳見第 4 題。
13. **沒有文字、也沒有檔案的訊息，設計文件沒定內文。** 例如只有訊息附件的整合程式訊息、外掛自訂的 `custom_*` 訊息。見「要決定的事」第 4 題。

### 三、設計文件標【未驗證】、查證後和預設做法一致

- 第 5 節：私訊和群組私訊的訊息用使用者加入的任一個團隊名稱組 `/{團隊名稱}/pl/{訊息識別碼}`，網頁版打得開（第 7 題）。
- 第 6 節第 3 條：網頁版不跳靜音的私訊、群組私訊。靜音頻道裡你追蹤的討論串有新回覆，網頁版也不跳（第 2 題）。
- 第 6 節：看過討論串時推送 `thread_read_changed`，討論串的已讀時間從 `GET /api/v4/users/me/teams/{team_id}/threads/{thread_id}` 查（第 3 題）。
- 第 7 節：伺服器把收合回覆設成停用時，只要 `ThreadAutoFollow` 還開著（預設開），伺服器照樣記追蹤者（第 3 題）。

### 要決定的事

1. **`@here` 怎麼算？**
   - 選項 A：照設計文件，插件一律把 `@here` 算成提到你。
   - 選項 B：照伺服器，只在使用者當下是線上時才算。即時收到時查自己的狀態，補漏時沒辦法知道當時的狀態，只能一律算或一律不算。
   - 建議 A。理由：插件自己讓使用者幾分鐘後變成「離開」，照 B 的話 `@here` 幾乎都不跳，使用者會以為漏了。代價是和網頁版的結果會不一樣，比對 log 會出現這類不一致。
2. **有人把你加進頻道，要不要跳？**
   - 選項 A：照設計文件，系統訊息一律不跳。
   - 選項 B：照網頁版，`system_add_to_channel` 而且 `props.addedUserId` 是自己時，歸成「提到你」跳出來。
   - 建議 B，理由是使用者要求「跟網頁版一致」。
3. **自己帳號透過 webhook 發的訊息，要不要跳？**
   - 選項 A：照設計文件，`user_id` 是自己就不跳。
   - 選項 B：照網頁版，`props.from_webhook` 是 `"true"` 時照跳。
   - 建議 B。一般使用者帳號很少建 webhook，影響很小，但照網頁版比較不用解釋。
4. **沒有文字、也沒有檔案的訊息，內文寫什麼？**
   - 選項 A：網頁版的做法，依序取第一個附件的 `fallback`、`pretext`、`text`，都沒有就寫一句固定文字。固定文字要使用者定，因為畫面文字不能自己編。
   - 選項 B：這種訊息內文留空。
   - 建議 A，固定文字請使用者給。
5. **訊息帶 `props.force_notification` 為 `true` 時，要不要無視靜音？** 網頁版遇到這個 prop 會跳過靜音和請勿打擾的檢查（`notification_actions.tsx:121`、`:276-278`）。這個 prop 是整合程式或外掛設定的，一般發文不會有【推論：伺服器的一般發文流程沒看到設定它的地方，沒逐一查完】。
   - 選項 A：不理這個 prop。
   - 選項 B：照網頁版，`force_notification` 為 `true` 時不看靜音。
   - 建議 B，改動只有一個判斷。
6. **靜音頻道同時被指定成「每則都通知」時，裡面追蹤的討論串回覆跳不跳？** 設計文件第 6 節第 3 條說「在插件裡指定了那個頻道才跳」，第 7 條說指定頻道的討論串回覆照第 2 條處理，兩條合起來沒講清楚。
   - 選項 A：指定了就跳，討論串回覆也跳（只要追蹤）。
   - 選項 B：指定頻道只解除「直接發在頻道裡的訊息」的靜音，討論串回覆照網頁版不跳。
   - 建議 A，使用者會指定頻道，代表他在意那個頻道。
   - 2026-12-07 規則改成靜音頻道一律不跳，這題不適用。

---

## 共通：WebSocket 事件的外層格式

每個事件都是一個 JSON 物件，欄位定義在 `server/public/model/websocket_message.go:231-234`：

```json
{
  "event": "posted",
  "data": { "...": "..." },
  "broadcast": {
    "omit_users": null,
    "user_id": "",
    "channel_id": "cccccccccccccccccccccccccc",
    "team_id": "",
    "connection_id": "",
    "omit_connection_id": ""
  },
  "seq": 12
}
```

- `broadcast` 的欄位在 `websocket_message.go:147-154`。有些事件把頻道或團隊放在 `broadcast.channel_id`、`broadcast.team_id`，不放在 `data` 裡。下面會分別講。
- 事件名稱的常數在 `websocket_message.go:15-77`。

---

## 第 1 題：判斷「提到你」的規則

### 結論

伺服器在每則新訊息存進資料庫後，用頻道全部成員的關鍵字去比對訊息文字，算出 `mentions` 名單。網頁版自己不比對（只有群組私訊加上桌面通知設成「只有提到」時例外），直接用伺服器給的名單決定要不要跳。所以插件照伺服器的規則改寫。

下面是可以照著實作的規則。輸入是一則訊息、頻道種類、自己的使用者資料、自己在這個頻道的成員資料。

**步驟 0：私訊和群組私訊**

- 私訊（`channel_type` 是 `"D"`）：發文的人不是自己，就算提到你。`props.from_webhook` 是 `"true"` 時，自己發的也算（`server/channels/app/notification.go:1063-1087`）。
- 群組私訊（`"G"`）：每一則都算提到全部成員，然後拿掉發文的人自己，webhook 例外（`notification.go:1094-1103`、`:1144-1147`）。
- 其他種類往下走。

**步驟 1：建立自己的關鍵字**（`server/channels/app/mention_keywords.go:50-87`）

| 關鍵字 | 什麼時候加 | 大小寫 |
|---|---|---|
| `"@" + 帳號名稱` | 一定加 | 轉小寫存，比對時不分大小寫 |
| `notify_props.mention_keys` 的每一個 | 用逗號切開、去掉前後空白、跳過空字串 | 轉小寫存，比對時不分大小寫 |
| `first_name`（名字原樣） | `notify_props.first_name` 是 `"true"` 而且名字不是空的 | 名字全小寫時不分大小寫，名字有大寫時要完全相同才算（`mention_keywords.go:66-69`、`mention_parser_standard.go:117-126`） |
| `@channel`、`@all` | 見下面「整個頻道的提及」 | 不分大小寫 |
| `@here` | 同上，再加上自己當下狀態是 `online` | 不分大小寫 |

`mention_keys` 的切法在 `server/public/model/user.go:628-642`。

**整個頻道的提及**：下面四個條件都成立，才加 `@channel`、`@all`（和 `@here`）：

1. 發文的人在這個頻道有 `use_channel_mentions` 權限（`notification.go:1477-1479`）。
2. 訊息種類不是 `system_header_change`、`system_purpose_change`（`notification.go:1481-1483`）。
3. 頻道成員人數小於 `MaxNotificationsPerChannel`，預設 1000（`notification.go:1485-1487`、`server/public/model/config.go:2631-2633`）。伺服器算的是頻道成員的使用者資料筆數（`notification.go:64`、`:1089`）。停用的帳號算不算在內【查不到】，沒查資料庫查詢。
4. 自己的 `notify_props.channel` 是 `"true"`，而且沒有被頻道設定忽略（`mention_keywords.go:72-83`）。「被忽略」的條件：
   - 頻道成員的 `ignore_channel_mentions` 是 `"on"`，或
   - 頻道成員的 `mark_unread` 是 `"mention"`（靜音），而且 `ignore_channel_mentions` 是 `"default"`。
   - 注意：伺服器拿字串直接比。`ignore_channel_mentions` 不存在時，既不是 `"on"` 也不是 `"default"`，就算靜音也不忽略。

`@here` 另外要求自己「當下」狀態是 `online`（`mention_keywords.go:80-82`）。要不要照做見「要決定的事」第 1 題。

群組提及（`@群組名稱`）要專業版以上的授權（`notification.go:1493-1496`）。公司的主機是非企業版，不用做。

**步驟 2：取出要比對的文字**（`notification.go:1419-1473`）

- 要比對的欄位：`message`，加上每個訊息附件（`props.attachments`）的 `pretext`、`text`，以及附件欄位（`fields`）裡型別是字串的 `value`。附件欄位的 `title` 不比對（測試案例 `notification_test.go:1348`）。
- 每個欄位當成 Mattermost 的 Markdown 解析。只拿「文字節點」出來比對，相鄰的文字節點接成一段，遇到非文字節點就切斷（`notification.go:1426-1441`）。
- 不比對的東西：
  - 程式碼區塊：用三個以上 `` ` `` 或 `~` 圍起來的區塊、每行前面縮排 4 個空白的區塊（`server/public/shared/markdown/blocks.go:131-147`）。縮排的區塊不能插在一般段落中間：上一行是一般文字時，下一行縮排 4 格仍算段落文字（CommonMark 規則）。
  - 行內程式碼：前後用同樣個數的 `` ` `` 包起來的字（`markdown/inlines.go:144`）。沒有成對時當一般文字，所以 `` `this should mention @channel`` `` 這種會算（測試 `notification_test.go:1240`）。
  - 自動連結的網址：`http`、`https`、`ftp`、`mailto`、`tel` 開頭的網址，和 `www.` 開頭的網址（`markdown/autolink.go:16-17`、`markdown/inlines.go:498-561`）。自動連結的文字不會被走訪（`markdown/inspect.go:131-148` 只走訪連結和圖片的子節點）。
  - 表情符號 `:名稱:`（`markdown/inlines.go:590-601`）。
  - 連結的網址和標題（測試 `notification_test.go:1235`）。連結顯示的文字和圖片的替代文字要比對。
- 照樣比對的東西：引言 `>`、清單、標題 `#`、粗體斜體、刪除線。11.9.1 的 Markdown 解析器沒有標題、表格、粗體這些節點，`#`、`*`、`~` 都留在文字裡，後面切字時當分隔符號（`markdown/blocks.go:131-157` 只認引言、清單、兩種程式碼區塊，其餘都是段落）。

**步驟 3：切字和比對**（`server/channels/app/mention_parser_standard.go:30-129`）

1. 把一段文字切成字。分隔符號是「不是字母、不是數字、也不是 `:` `.` `-` `_` `@`」的任何字元。字母和數字的判斷用 Unicode 的定義，中文字算字母，所以中文句子不會被切開（`mention_parser_standard.go:33-36`）。
2. 對每個字：
   1. 開頭和結尾都是 `:` 的字跳過，例如 `:ming:`（`:38-40`）。
   2. 去掉開頭的 `:` `.` `-` `_`（`:42`）。
   3. 比對：字轉小寫後是關鍵字，或字原樣是關鍵字（給 `first_name` 用），就算提到，換下一個字（`:44-46`、`:100-129`）。
   4. 字的結尾是 `.` `-` `:` `_` 時，一次去掉一個字元再比對，直到比中或字被去光（`:48-62`）。比中就換下一個字。
   5. 字以 `@` 開頭、而且不是 `@here` `@channel` `@all`：不再往下切（`:64-72`）。其他含 `.` `-` `:` 的字，用這三個字元再切成小段，每段照第 3 步比對（`:73-87`）。
   6. 字裡有非 ASCII 字元時：自己的關鍵字裡含非 ASCII 字元的，只要「字包含這個關鍵字」就算提到（`:89-91`、`:141-160`）。比對時不轉小寫。
3. 自己發的訊息拿掉，webhook 例外（`notification.go:1144-1147`）。

**和伺服器做法的差別**：伺服器拿「頻道全部成員」的關鍵字一起比對，插件只知道自己的。第 3 步一比中別人的關鍵字就換下一個字，不會再做第 4、6 步。例如成員裡有人的帳號剛好是 `ming.`，訊息寫 `@ming.` 會算到那個人，不會再去掉句點算到 `@ming`。這種情況很少，接受這個差別，比對 log 會看得到。

### 例子

下面的例子都來自原始碼的測試，關鍵字是測試裡設的：

| 訊息 | 關鍵字 | 算不算 | 測試位置 |
|---|---|---|---|
| `@User` | `@user` | 算 | `mention_parser_standard_test.go:135` |
| `this is a message for @user.` | `@user` | 算 | `notification_test.go:907` |
| `this is a message for @user:` | `@user` | 算 | `notification_test.go:944` |
| `this is a message for .@user` | `@user` | 算 | `notification_test.go:935` |
| `hello user.@user1` | `@user1` | 算 | `mention_parser_standard_test.go:310` |
| `hello user-@user1` | `@user1` | 算 | `mention_parser_standard_test.go:323` |
| `this is an message for @user.name...` | `@user.name` | 算 | `notification_test.go:1313` |
| `@other @test-two` | `@test` | 不算 | `notification_test.go:1367` |
| `user.period doesn't complicate things` | `user.period` 和 `user` | 只算 `user.period` | `notification_test.go:1076` |
| `this is a message for user:` | `user` | 算 | `notification_test.go:1112` |
| `` `this shouldn't mention @channel at all` `` | `@channel` | 不算 | `notification_test.go:1137` |
| 三個反引號圍起來的區塊裡的 `@channel` | `@channel` | 不算 | `notification_test.go:1142` |
| 前面縮排 4 格的 `@channel` | `@channel` | 不算 | `notification_test.go:1230` |
| `[foo](this "shouldn't mention @channel at all")` | `@channel` | 不算 | `notification_test.go:1235` |
| `*@aaa @bbb @ccc*`、`**…**`、`~~…~~` | `@aaa` 等 | 都算 | `notification_test.go:1147-1178` |
| `### @aaa`、`> @aaa` | `@aaa` | 算 | `notification_test.go:1180-1196` |
| `:smile:` | `smile` | 不算 | `notification_test.go:1198` |
| `smile`、`:smile`、`smile:` | `smile` | 算 | `notification_test.go:1203-1228` |
| `我爱吃番茄炒饭` | `番茄` | 算 | `notification_test.go:1265` |
| `石橋さんが石橋を渡る` | `石橋` | 算 | `notification_test.go:1283` |
| `@HERE`、`!@here!`、`(@here(`、`"@here"`、`.@here.` | `@here` | 算 | `notification_test.go:1447-1487` |
| `` `@here` ``、`:@here:` | `@here` | 不算 | `notification_test.go:1474`、`:1483` |
| 附件的 `text`、`pretext` 寫 `@user2` | `@user2` | 算 | `notification_test.go:1331` |

使用者設定的例子（`notification_test.go:1616-1740`）：帳號 `User`、`mention_keys` 是 `"User,@User,MENTION"` 時，關鍵字是 `user`、`@user`、`mention` 三個。`first_name` 是 `"true"`、名字是 `First` 時，關鍵字是 `@user` 和 `First`。`First` 有大寫，所以訊息要寫 `First` 才算。

下面幾個是照規則推算的，測試裡沒有【推論】：

| 訊息 | 自己的設定 | 算不算 | 原因 |
|---|---|---|---|
| `ming@example.com` | 帳號 `ming` | 不算 | 整串是一個字，切開後是 `ming@example` 和 `com`，都不是 `@ming` |
| `@ming的報告` | 帳號 `ming` | 不算 | 中文是字母，整串 `@ming的報告` 是一個字，`@` 開頭不再切 |
| `@ming，請看` | 帳號 `ming` | 算 | 全形逗號不是字母，是分隔符號 |
| `請小明看一下` | `first_name` 開、名字 `小明` | 算 | 非 ASCII 關鍵字用「包含」比對 |
| `ming please` | `first_name` 開、名字 `Ming` | 不算 | 名字有大寫，伺服器先拿 `ming` 比、再拿原樣 `ming` 比，都不等於 `Ming` |
| `Ming please` | `first_name` 開、名字 `ming` | 算 | 名字全小寫，伺服器先把字轉成小寫 `ming` 再比，比中 |
| `project x 上線了` | `mention_keys` 是 `project x` | 不算 | 含空白的關鍵字永遠比不中，因為字先被空白切開 |

### 對插件的影響

- 判斷「提到你」只需要四份資料：自己的使用者資料（帳號、`first_name`、`notify_props`）、頻道成員資料（`notify_props`）、頻道成員人數、自己當下狀態（看 `@here` 的決定）。
- 發文者的 `use_channel_mentions` 權限插件很難查。【建議】不查，當成有權限。管理員在頻道設定關掉「使用頻道提及」時，插件會多跳。
- 切字要用 Unicode 的字母、數字判斷，和 Go 的 `unicode.IsLetter` 一致。C# 用 `System.Text.Rune` 逐字處理，才不會把 emoji 這類 surrogate pair 拆壞。「非 ASCII」的判斷是「有任何字元大於 0x7F」。
- Markdown 只要處理上面列的幾種節點，不用做完整的 CommonMark。
- `highlight_keys`（只標亮、不通知的關鍵字）不是提到你，不要比對。

---

## 第 2 題：靜音

### 結論

**頻道靜音的欄位和值**：頻道成員的 `notify_props.mark_unread`。`"mention"` 是靜音，`"all"` 是沒靜音（預設）。

- 常數：`server/public/model/channel_member.go:18-19`。預設值：`channel_member.go:242-251`。
- 網頁版判斷靜音的函式只看這一個欄位（`webapp/channels/src/packages/mattermost-redux/src/utils/channel_utils.ts:318-320`）。

**靜音的私訊和群組私訊**：網頁版和桌面版都不跳。

- 網頁版決定跳不跳的函式是 `shouldSkipNotification`（`webapp/channels/src/actions/notification_actions.tsx:253-421`）。靜音檢查在第 280-282 行，排在檢查頻道種類和 `mentions` 之前，對私訊、群組私訊、一般頻道一視同仁。
- 手機推播也一樣，伺服器在靜音時不推（`server/channels/app/notification_push.go:726-729`）。

**靜音頻道裡你追蹤的討論串有新回覆**：網頁版不跳。同一個靜音檢查在處理討論串之前就回傳了（`notification_actions.tsx:280-282` 在 `:392-395` 之前）。連提到你的訊息也不跳。

**網頁版跳通知前的完整檢查順序**（`notification_actions.tsx:263-418`），給插件對照：

| 順序 | 網頁版的檢查 | 插件要不要照做 |
|---|---|---|
| 1 | 自己發的、而且不是 webhook 發的，不跳 | 照做，webhook 的部分見「要決定的事」第 3 題 |
| 2 | 系統訊息不跳，被加進頻道的除外 | 見「要決定的事」第 2 題 |
| 3 | 找不到自己的頻道成員資料，不跳 | 照做 |
| 4 | `force_notification` 為 `true` 時跳過 5、6、7 | 見「要決定的事」第 5 題 |
| 5 | 靜音，不跳 | 照做 |
| 6 | 自己是請勿打擾或不在辦公室，不跳 | 不照做，使用者已經決定（設計文件第 6 節第 8 條） |
| 7 | 桌面通知設定是「不要」「只有提到」時篩選 | 不照做，設計文件第 7 節決定不採用 `desktop` |
| 8 | 正在看那個頻道或討論串，不跳 | 用 3 秒等待加上「看過」事件處理 |

### 對插件的影響

- 判斷靜音只看 `mark_unread == "mention"`，私訊、群組私訊、討論串回覆、提到你一律適用。
- 2026-12-07 規則改成靜音頻道一律不跳，帶 force_notification 的除外。「要決定的事」第 6 題不適用。

---

## 第 3 題：收合回覆

### 結論

**怎麼知道使用者現在開還是關**：照伺服器的 `IsCRTEnabledForUser`（`server/channels/app/channel.go:3081-3095`）：

1. 伺服器設定 `ServiceSettings.CollapsedThreads` 是 `"disabled"`：關。
2. 是 `"always_on"`：開，不看使用者偏好。11.9.1 的預設值就是 `"always_on"`（`server/public/model/config.go:977-979`）。
3. 是 `"default_on"` 或 `"default_off"`：看使用者偏好 `display_settings` / `collapsed_reply_threads`。值是 `"on"` 就開，其他值就關。沒有這筆偏好時，`default_on` 算開，`default_off` 算關。

資料從哪裡拿：

- 伺服器設定：`GET /api/v4/config/client`，登入後回傳完整的用戶端設定，`CollapsedThreads` 是字串（`server/channels/api4/config.go:39`、`:253-264`、`server/config/client.go:146`）。
- 使用者偏好：`GET /api/v4/users/me/preferences/display_settings/name/collapsed_reply_threads`（`server/channels/api4/preference.go:21`）。沒設過會回錯誤【推論：沒查回傳的狀態碼，實作時把查不到當成「沒有這筆偏好」】。也可以用 `GET /api/v4/users/me/preferences/display_settings` 一次拿整類。
- 常數：分類 `display_settings`（`server/public/model/preference.go:54`），名稱 `collapsed_reply_threads`（`preference.go:82`）。
- 網頁版的判斷和伺服器一致（`webapp/channels/src/packages/mattermost-redux/src/selectors/entities/preferences.ts:243-284`）。

**看過討論串時推送的事件**：`thread_read_changed`。網頁版打開討論串、而且討論串有未讀時，呼叫 `PUT /api/v4/users/{user_id}/teams/{team_id}/threads/{thread_id}/read/{timestamp}`，時間用 `Date.now()`，團隊用「目前所在的團隊」（`webapp/channels/src/components/threading/thread_viewer/thread_viewer.tsx:150-171`）。伺服器處理後推送（`server/channels/app/user.go:3195-3203`）：

```json
{
  "event": "thread_read_changed",
  "data": {
    "thread_id": "rrrrrrrrrrrrrrrrrrrrrrrrrr",
    "timestamp": 1765100000000,
    "unread_mentions": 0,
    "unread_replies": 0,
    "previous_unread_mentions": 1,
    "previous_unread_replies": 2,
    "channel_id": "cccccccccccccccccccccccccc"
  },
  "broadcast": { "user_id": "uuuuuuuuuuuuuuuuuuuuuuuuuu", "team_id": "tttttttttttttttttttttttttt", "channel_id": "" },
  "seq": 30
}
```

- `thread_id` 是討論串第一則的識別碼。`data` 裡的值都是一般 JSON 值，不是包 JSON 的字串。
- 私訊裡的討論串，`broadcast.team_id` 是使用者當時所在的團隊，不是空字串。插件要用 `data.thread_id` 找通知，不要用團隊。

`thread_read_changed` 還有三種「一次全部已讀」的形式，`data` 裡沒有 `thread_id`：

| 觸發的操作 | `data` | 範圍 | 根據 |
|---|---|---|---|
| 某團隊「全部標成已讀」 | `{"timestamp": …}` | `broadcast.team_id` 這個團隊的全部討論串 | `channel.go:3502-3509` |
| 私訊、群組私訊「全部標成已讀」 | `{"timestamp": …}` | `broadcast.channel_id` 這個頻道的全部討論串，每個頻道一個事件 | `channel.go:3562-3572` |
| 討論串清單按「全部標成已讀」 | `{}` | `broadcast.team_id` 這個團隊的全部討論串 | `user.go:3027-3035` |
| 沒開收合回覆的用戶端打開頻道 | `{"timestamp": …}` | `broadcast.channel_id` 這個頻道的全部討論串 | `channel.go:3624-3631` |

**查討論串的已讀時間和「是不是追蹤者」**：`GET /api/v4/users/me/teams/{team_id}/threads/{thread_id}`（路由 `server/channels/api4/user.go:111`，處理 `api4/user.go:3764-3804`）。

- `user_id` 可以寫 `me`，伺服器會換成登入的使用者（`server/channels/web/context.go:293`）。
- `team_id` 只檢查格式，不檢查是不是這個討論串的團隊。私訊裡的討論串用使用者加入的任一個團隊即可【推論：處理函式沒用到團隊，`GetThreadForUser` 也沒有】。
- 回 200：自己是追蹤者。回傳的 `last_viewed_at` 就是討論串自己的已讀時間（`server/public/model/thread.go:37-48`）。
- 回 404：自己沒有追蹤。沒有追蹤紀錄（`user.go:2995-3007`），或有紀錄但取消追蹤了（`server/channels/store/sqlstore/thread_store.go:562-565`），都是 404。
- 回傳的物件沒有「是否追蹤」的欄位，靠狀態碼分辨。
- 討論串要有第一則回覆之後才存在（`thread.go:10`）。

補漏時要查很多討論串，可以改用清單：`GET /api/v4/users/me/teams/{team_id}/threads?since={毫秒}&per_page=200`（`api4/user.go:3806-3880`）。

- 只列自己追蹤中的討論串（`thread_store.go:143`）。
- 預設也列私訊、群組私訊的討論串，加 `excludeDirect=true` 才排除（`thread_store.go:148-154`）。所以團隊之間會重複列私訊的討論串，要去重。
- `since` 篩的是「追蹤紀錄更新時間或最後回覆時間不早於 `since`」（`thread_store.go:347-351`）。
- 分頁用 `before`、`after` 帶討論串識別碼（`api4/user.go:3843-3856`）。

**伺服器把收合回覆設成停用時，還記不記追蹤者**：記，只要 `ThreadAutoFollow` 開著。

- 每則討論串回覆，伺服器都會更新追蹤紀錄。條件只看 `ThreadAutoFollow`，不看收合回覆（`server/channels/app/notification.go:244-347`）。
- `ThreadAutoFollow` 預設開（`config.go:973-975`）。收合回覆沒停用時，伺服器規定 `ThreadAutoFollow` 一定要開（`config.go:4997-4999`）。只有在收合回覆停用時，管理員才能把 `ThreadAutoFollow` 關掉。
- 收合回覆停用時：`posted` 不會有 `followers`（`notification.go:97`、`:381`），也不推 `thread_updated`（`notification.go:751`）。打開頻道時，伺服器把那個頻道的討論串一起標成已讀（`channel.go:3595-3601`）。
- 誰會被記成追蹤者（`notification.go:244-347`）：討論串第一則的作者（webhook 發的除外）、回覆的人、回覆或第一則裡被提到的人、頻道成員設定 `channel_auto_follow_threads` 是 `"on"` 的人。被 `@channel` 這類整個頻道的提及提到的人，`notify_props.channel_mention_auto_follow_threads` 是 `"false"` 時不記。之前手動取消追蹤、這次又沒有被直接提到的人，不記回去。

### 對插件的影響

- 收合回覆開著時：
  - 討論串回覆的通知只能被 `thread_read_changed` 收回，`multiple_channels_viewed` 不能用。原因見第 5 題。
  - 判斷「是不是追蹤者」：即時收到時查 `GET .../threads/{thread_id}`，200 就是。`followers` 只能當參考（見第 4 題）。
- `ThreadAutoFollow` 被關掉時，伺服器不會自動記追蹤者。【查不到】怎麼從用戶端得知這個設定：`ThreadAutoFollow` 不在 `server/config/client.go` 的用戶端設定裡（只找到 `CollapsedThreads`）。照設計文件的預設做法：查不到追蹤紀錄時，改成「使用者發過討論串第一則或回覆過」。
- 收合回覆開著、但自己不是追蹤者時，討論串裡的 `@你` 照樣要跳（網頁版只在桌面通知設定是「全部」時檢查追蹤，`notification_actions.tsx:392-395`）。這時查不到討論串的已讀時間。【建議】改用頻道的 `last_viewed_at`。預設設定下，被提到的人會自動追蹤，這種情況很少。

---

## 第 4 題：`posted` 事件

### 結論

伺服器在 `notification.go:689-736` 組 `posted` 事件，在 `server/channels/app/post.go:1010-1042` 加上訊息本身。事件送給頻道裡的每個成員，`broadcast.channel_id` 是訊息所在的頻道。討論串回覆也送給頻道全部成員，不管有沒有追蹤。

| 欄位 | 型別 | 內容 | 根據 |
|---|---|---|---|
| `channel_type` | 字串 | `"O"` 公開、`"P"` 私人、`"D"` 私訊、`"G"` 群組私訊 | `notification.go:691` |
| `channel_display_name` | 字串 | 一般頻道是顯示名稱。私訊是 `@寄件人帳號`。群組私訊是全部成員帳號排序後用 `, ` 接起來，包含自己 | `notification.go:692`、`:1633-1651` |
| `channel_name` | 字串 | 網址裡的頻道名稱 | `notification.go:693` |
| `sender_name` | 字串 | `@寄件人帳號`。系統訊息是翻譯過的「系統」。非私訊的 webhook 訊息、而且主機允許覆寫名稱時，是 `props.override_username` | `notification.go:694`、`:1655-1669` |
| `team_id` | 字串 | 頻道的團隊。私訊和群組私訊是空字串 | `notification.go:695`、`post.go:655-658` |
| `set_online` | 布林 | 發文的人要不要被設成線上 | `notification.go:696` |
| `otherFile` | 字串 `"true"` | 有附檔才出現 | `notification.go:698-699` |
| `image` | 字串 `"true"` | 附檔裡有圖片才出現 | `notification.go:708-713` |
| `post` | **包 JSON 的字串** | 整則訊息，要再解析一次 | `post.go:1030-1042` |
| `mentions` | **包 JSON 的字串** | 只在自己被列入時出現，內容固定是 `["自己的識別碼"]` | `server/channels/app/web_broadcast_hooks.go:45-65` |
| `followers` | **包 JSON 的字串** | 只在自己被列入時出現，內容固定是 `["自己的識別碼"]` | `web_broadcast_hooks.go:67-87` |
| `should_ack` | 布林 | 只給連線時要求回報的用戶端。插件不要開，不會收到 | `web_broadcast_hooks.go:99-146` |

網頁版的型別定義和上表一致（`webapp/platform/client/src/websocket_messages.ts:41-65`）。

**`mentions` 列入自己的情況**（`notification.go:237-350`、`:1058-1151`）：

- 第 1 題規則比中自己。
- 私訊的對方。群組私訊的全部成員。
- 有人把自己加進頻道（`system_add_to_channel`，`props.addedUserId` 是自己）。
- 自己沒開收合回覆，而且 `notify_props.comments` 是 `"any"`（任何回覆），或是 `"root"`（只有自己發的第一則）而回覆的是自己發的討論串。

**`followers` 列入自己的情況**（`notification.go:380-395`、`:1695-1777`）：下面全部成立。

1. 伺服器沒停用收合回覆，自己也開著收合回覆。
2. 自己追蹤這個討論串，而且不是發這則回覆的人（webhook 除外）。
3. 自己的桌面通知設定允許。頻道的 `desktop` 是 `"default"` 時看使用者層級：`desktop` 不是 `"none"`，而且「被提到」或 `desktop_threads` 是 `"all"` 或 `desktop` 是 `"all"`。頻道的 `desktop` 不是 `"default"` 時看頻道層級的同類設定。

**`post` 解開後常用的欄位**（`server/public/model/post.go:128-150`）：`id`、`create_at`、`update_at`、`edit_at`、`delete_at`、`user_id`、`channel_id`、`root_id`（討論串回覆才有，第一則的識別碼）、`message`、`type`、`props`（裡面有 `from_webhook`、`override_username`、`attachments`、`addedUserId`）、`file_ids`。

例子（識別碼是假的）：

```json
{
  "event": "posted",
  "data": {
    "channel_type": "O",
    "channel_display_name": "測試環境",
    "channel_name": "test-env",
    "sender_name": "@ming",
    "team_id": "tttttttttttttttttttttttttt",
    "set_online": true,
    "mentions": "[\"uuuuuuuuuuuuuuuuuuuuuuuuuu\"]",
    "post": "{\"id\":\"pppppppppppppppppppppppppp\",\"create_at\":1765100000000,\"user_id\":\"ssssssssssssssssssssssssss\",\"channel_id\":\"cccccccccccccccccccccccccc\",\"root_id\":\"\",\"message\":\"@hua 請看一下\",\"type\":\"\",\"props\":{}}"
  },
  "broadcast": { "channel_id": "cccccccccccccccccccccccccc", "team_id": "", "user_id": "" },
  "seq": 21
}
```

### 對插件的影響

- `post`、`mentions`、`followers` 要解析兩次：先解外層，再把字串當 JSON 解。
- 寄件人顯示名稱要另外查使用者（第 6 題）。`sender_name` 只能當查不到時的備用。
- 頻道顯示名稱：一般頻道用 `channel_display_name`。私訊、群組私訊的標題用寄件人，不用頻道名稱（設計文件第 5 節的表）。
- 拿 `mentions` 和插件判斷比對時，先排除上面列的私訊、群組私訊、加入頻道、`comments` 那幾種。
- 判斷追蹤不要靠 `followers`。
- 「閱後即焚」訊息（`type` 是 `burn_on_read`）的 `message` 和 `file_ids` 在事件裡被清空（`post.go:1011-1014`），插件看不到內容，也判斷不了有沒有提到你。【查不到】非企業版能不能用這個功能，沒查授權條件。

---

## 第 5 題：其他要處理的事件

| 事件 | 什麼時候推 | `data` | 根據 |
|---|---|---|---|
| `multiple_channels_viewed` | 使用者打開頻道、把頻道或團隊標成已讀 | `channel_times`：物件，「頻道識別碼 → 毫秒」，一般 JSON 物件 | `channel.go:3491-3495`、`:3551-3555`、`:3614-3618` |
| `thread_read_changed` | 看過討論串、把討論串標成已讀 | 見第 3 題 | `user.go:3195-3203` |
| `post_deleted` | 訊息被刪除 | `post`：包 JSON 的字串 | `post.go:3268-3277` |
| `user_updated` | 使用者資料改變，包含 `notify_props` | `user`：一般 JSON 物件，不是字串 | `server/channels/app/user.go:1428-1458` |
| `channel_member_updated` | 頻道成員資料改變，包含頻道的通知設定、靜音 | `channelMember`：包 JSON 的字串 | `channel.go:1604-1614`、`:1633-1641` |
| `preferences_changed` | 偏好新增或修改，包含收合回覆的開關 | `preferences`：包 JSON 的字串，內容是陣列 | `server/channels/app/preference.go:70-76` |
| `preferences_deleted` | 偏好被刪除 | 同上 | `preference.go:112-116` |
| `config_changed` | 伺服器設定改變，包含收合回覆的伺服器設定 | `config`：一般 JSON 物件，就是用戶端設定 | `server/channels/app/platform/service.go:473-481` |
| `thread_follow_changed` | 手動追蹤或取消追蹤 | `thread_id`、`state`（布林）、`reply_count` | `user.go:3037-3063` |

**`channel_viewed` 不存在**：`websocket_message.go` 裡和 viewed 有關的只有 `multiple_channels_viewed`（第 53 行）。網頁版的事件清單也只有這一個（`webapp/platform/client/src/websocket_events.ts:45`）。

**`multiple_channels_viewed` 的細節**：

- 網頁版打開頻道時呼叫 `POST /api/v4/channels/members/me/view`，帶這次的頻道和上一個頻道（`server/channels/api4/channel.go:38`、`channel.go:3636-3656`）。所以 `channel_times` 也會列上一個頻道。
- 網頁版開著某個頻道、視窗在前景時，收到那個頻道的新訊息會馬上呼叫同一支 API（`webapp/channels/src/actions/new_post.ts:119-131`）。所以「正在看的對話」會在幾百毫秒內收到這個事件，3 秒等待夠用【推論：沒實測延遲】。
- 只有這些頻道裡至少一個有未讀時才推。全部都已讀時，伺服器直接回傳、不推（`channel.go:3591-3593`）。
- 每個頻道的時間是「頻道最後一則訊息的時間」和「原本的已讀時間」取比較晚的那個（`server/channels/store/sqlstore/channel_store.go:2211`）。頻道最後一則訊息的時間也包含討論串回覆。
- 團隊「全部標成已讀」時，`channel_times` 列出那個團隊的所有頻道，包含原本就沒未讀的（`channel.go:3465-3470`）。
- 管理員可以用 `ServiceSettings.EnableChannelViewedMessages` 關掉這個事件，預設開（`config.go:703-705`）。用戶端設定裡有這個值（`server/config/client.go:96`）。
- 收到後：`channel_times` 裡的每個頻道，把「訊息時間不晚於那個時間」的通知收回。收合回覆開著時，討論串回覆不收回，要等 `thread_read_changed`。

**`post_deleted` 的細節**：

- 管理員和一般使用者各收到一份，內容一樣，只有管理員那份多一個 `delete_by`（`post.go:3268-3277`）。插件收到同一則訊息的刪除兩次也要能處理。
- 刪掉討論串第一則時，資料庫一起刪掉所有回覆（`server/channels/store/sqlstore/post_store.go:990-994` 的 `WHERE Id = ? OR RootId = ?`），但事件只推第一則。

**`user_updated` 的細節**：伺服器對每個使用者的資料改變都推給所有人，只是別人收到的版本拿掉了 `notify_props`（`user.go:1443-1457`）。插件只處理 `data.user.id` 等於自己的那一個。

**`preferences_changed` 的內容**：陣列裡每筆是 `{"user_id": …, "category": …, "name": …, "value": …}`。看 `category` 是 `display_settings`、`name` 是 `collapsed_reply_threads` 的那筆。

### 對插件的影響

- 設計文件寫 `channel_viewed` 的地方都改成 `multiple_channels_viewed`。
- 刪除討論串第一則時，連那個討論串的回覆通知一起收回。
- 通知設定改變要聽四個事件：`user_updated`（自己）、`channel_member_updated`、`preferences_changed` 和 `preferences_deleted`、`config_changed`。

---

## 第 6 題：REST API

所有 API 都要在標頭帶 `Authorization: Bearer {token}`（`server/public/model/client4.go:932`）。登入後 token 在回應標頭 `Token`（`server/channels/app/login.go:221`）。

| 用途 | API | 一次拿多少、怎麼分頁 | 根據 |
|---|---|---|---|
| 登入 | `POST /api/v4/users/login`，JSON `{"login_id": "...", "password": "..."}` | 每秒 5 次、最多連續 10 次，超過回 429 | `api4/user.go:69`、`:2154-2161` |
| 自己的資料（含 `notify_props`） | `GET /api/v4/users/me` | 一筆 | `api4/user.go:41`、`:344-345` |
| 自己加入的團隊 | `GET /api/v4/users/me/teams` | 全部 | `api4/team.go:38` |
| 所有團隊的頻道，加上私訊和群組私訊 | `GET /api/v4/users/me/channels` | 一支拿全部，伺服器自己分批串流成一個 JSON 陣列 | `api4/channel.go:57`、`:1407-1442`、`channel_store.go:39-44`、`:1220-1265` |
| 只查某團隊的頻道 | `GET /api/v4/users/me/teams/{team_id}/channels` | 全部 | `api4/channel.go:56` |
| 所有頻道的成員資料（`last_viewed_at`、`notify_props`） | `GET /api/v4/users/me/channel_members?page=-1` | 不帶 `page` 時預設第 0 頁、每頁 60、最多 200。`page=-1` 時一次串流全部，格式是一行一個 JSON（NDJSON） | `api4/user.go:104`、`:3567-3644`、`web/params.go:18-20`、`:215-220` |
| 只查某團隊的成員資料 | `GET /api/v4/users/me/teams/{team_id}/channels/members` | 全部，也包含私訊和群組私訊 | `api4/channel.go:93`、`channel_store.go:3169-3178` |
| 單一頻道的成員資料 | `GET /api/v4/channels/{channel_id}/members/me` | 一筆 | `api4/channel.go:94` |
| 某頻道的訊息，新到舊 | `GET /api/v4/channels/{channel_id}/posts?page={n}&per_page=200` | 每頁最多 200，超過自動降成 200 | `api4/post.go:331-338`、`web/params.go:232-238` |
| 某頻道某時間之後有變動的訊息 | `GET /api/v4/channels/{channel_id}/posts?since={毫秒}` | 不分頁，最多 1000 則，見下面的陷阱 | `api4/post.go:313-314`、`post_store.go:1437-1490` |
| 依識別碼查一個使用者 | `GET /api/v4/users/{user_id}` | 一筆 | `api4/user.go:41` |
| 依識別碼查多個使用者 | `POST /api/v4/users/ids`，內容是識別碼陣列 | 一次多筆 | `api4/user.go:32` |
| 自己的狀態 | `GET /api/v4/users/me/status` | 一筆 | `api4/status.go:15` |
| 頻道成員人數 | `GET /api/v4/channels/{channel_id}/stats` | 一筆 | `api4/channel.go:74` |
| 登出 | `POST /api/v4/users/logout` | 撤銷這個 token 的登入。token 已經無效時也不報錯 | `api4/user.go:75`、`:2506-2532` |

**查訊息的細節**：

- `page`／`per_page`：依建立時間由新到舊排，不含已刪除的（`post_store.go:1874-1890`）。也包含討論串回覆（沒帶 `collapsedThreads=true` 時）。
- 回傳是 `{"order": [...], "posts": {識別碼: 訊息}, ...}`。`order` 才是這一頁的訊息。`posts` 裡另外放了這頁回覆的討論串第一則，可能比這一頁舊（`post_store.go:1392-1399`）。逐則處理時要照 `order` 走，不能走 `posts`。
- 用頁碼分頁，查的期間有新訊息進來時，下一頁會有重複的訊息。要用識別碼去重。也可以用 `before={訊息識別碼}` 往舊的方向接著查（`api4/post.go:323-330`）。
- `since` 的陷阱：篩的是 `update_at`（`post_store.go:1467`），所以會撈到最近被編輯、被刪除、被按表情符號的舊訊息。而且最多 1000 則，取哪 1000 則沒有排序（`post_store.go:1468`）。補漏時不要用 `since`，要用 `page`／`per_page` 由新往舊查，查到 `create_at` 不晚於 checkpoint 就停。
- 頻道物件有 `last_post_at`（包含討論串回覆）和 `last_root_post_at`（只算第一則），用來挑要補漏的頻道（`server/public/model/channel.go:94`、`:105`）。

**查使用者的細節**：查別人時，伺服器會拿掉 `notify_props`。主機設定 `PrivacySettings.ShowFullName` 是關的時候，也會拿掉姓和名（`api4/user.go:325-347`、`server/public/model/user.go:696-721`）。所以「姓名 → 暱稱 → 帳號」的順序要能處理姓名是空的。

**錯誤回應的格式**（`server/public/model/utils.go:232-242`）：

```json
{
  "id": "api.user.login.invalid_credentials_email_username",
  "message": "輸入有效的電子郵件地址或使用者名稱與/或密碼。",
  "detailed_error": "",
  "request_id": "xxxxxxxxxxxxxxxxxxxxxxxxxx",
  "status_code": 401
}
```

**`Accept-Language: zh-TW` 時 `message` 是中文**：

- 伺服器處理每個請求時，只依 `Accept-Language` 的第一個語言選翻譯（`server/channels/web/handlers.go:182`、`:418`、`server/public/shared/i18n/i18n.go:264-285`）。不看使用者帳號設的語言。
- 主機帶有 `server/i18n/zh-TW.json`。某個訊息沒有繁中翻譯時，那一則改用英文（`i18n.go:295-304`）。
- `detailed_error` 可能含使用者識別碼這類內部資訊，不要寫進 log 或畫面。

**登入失敗要用 `id` 分辨，不能用狀態碼**。下面三種都是 401：

| 狀況 | `id` | 繁中 `message` | 根據 |
|---|---|---|---|
| 帳號或密碼錯誤 | `api.user.login.invalid_credentials_email_username`（主機設定只開帳號或只開 email 登入時，結尾分別是 `_username`、`_email`） | 「輸入有效的電子郵件地址或使用者名稱與/或密碼。」 | `api4/user.go:2127-2151`、`zh-TW.json:5173-5174` |
| 密碼錯太多次被鎖 | `api.user.check_user_login_attempts.too_many.app_error` | 「您的帳號已經因為嘗試太多次的錯誤密碼而被鎖定。請重設密碼。」 | `server/channels/app/authentication.go:131`、`zh-TW.json:1957-1958` |
| 帳號被停用 | `api.user.login.inactive.app_error` | 「登入失敗，您的帳號已停權。請聯絡系統管理員。」 | `authentication.go:440`、`zh-TW.json:2053-2054` |

- 伺服器把大部分登入錯誤都改寫成「帳號或密碼錯誤」，只保留上表後兩種和少數幾種原樣回傳（`api4/user.go:2094-2125`）。
- 執行中 token 失效時，回 401，`id` 是 `api.context.session_expired.app_error`（`handlers.go:270`），繁中是「無效或逾期的工作階段，請重新登入。」（`zh-TW.json:947-948`）。
- 429（登入太頻繁）的回應內容格式【查不到】，沒查限流元件。插件把 429 當成連不到處理即可。

### 對插件的影響

- 補漏：`GET /users/me/channels` 拿全部頻道，挑 `last_post_at` 晚於 checkpoint 的。再用 `GET /users/me/channel_members?page=-1` 拿 `last_viewed_at` 和 `notify_props`。每個頻道用 `page`／`per_page=200` 往舊查。
- 錯誤處理用 `id` 分辨帳號密碼錯、被鎖、被停用。原因直接用伺服器給的繁中 `message`。

---

## 第 7 題：訊息網址

### 結論

私訊和群組私訊的訊息，用使用者加入的任一個團隊組 `/{團隊名稱}/pl/{訊息識別碼}`，網頁版打得開。

- 網頁版的 `/{團隊}/pl/{訊息識別碼}` 路由在 `webapp/channels/src/components/channel_layout/center_channel/center_channel.tsx:89-97`。
- 打開訊息的程式是 `focusPost`（`webapp/channels/src/components/permalink_view/actions.ts:88-200`）：
  - 團隊用「頻道的團隊，頻道沒有團隊時用網址上的團隊」（`:152`）。私訊和群組私訊沒有團隊，所以用網址上的團隊。
  - 檢查「頻道的團隊和網址的團隊不一樣就報錯」只在頻道有團隊時做（`:173-176`），私訊不會被擋。
  - 私訊和群組私訊要求自己是成員（`:155-160`）。
- 網頁版自己組私訊的訊息網址時，也是用「目前所在的團隊」（`webapp/channels/src/utils/post_utils.ts:706-726`）。
- 網址上的團隊必須是使用者加入的團隊，不然進不了團隊頁面【推論：團隊路由的檢查沒逐行查】。

另外有 `/_redirect/pl/{訊息識別碼}`，網頁版會換成「上次所在的團隊」（`webapp/channels/src/components/root/root.tsx:403-406`）。但上次所在的團隊存在瀏覽器的 localStorage（`webapp/channels/src/components/root/index.ts:46-47`），換一台瀏覽器或清過資料就是空的，會變成壞網址。不要用。

### 對插件的影響

- 一般頻道用頻道自己的團隊名稱，私訊和群組私訊用 `GET /users/me/teams` 的第一個團隊。
- 團隊名稱是 `name`（網址用的），不是 `display_name`。

---

## 第 8 題：系統訊息

### 結論

伺服器判斷系統訊息只看 `type` 是不是以 `system_` 開頭（`server/public/model/post.go:863-865`）。網頁版一樣（`webapp/channels/src/packages/mattermost-redux/src/utils/post_utils.ts:14-16`）。

11.9.1 定義的訊息種類（`server/public/model/post.go:29-66`）：

| 種類 | 是不是系統訊息 | 說明 |
|---|---|---|
| `""` | 否 | 一般訊息 |
| `system_*`（`system_join_channel`、`system_add_to_channel`、`system_header_change` 等 27 種） | 是 | 加入、離開、改頻道設定這類 |
| `slack_attachment` | 否 | 整合程式帶附件的訊息 |
| `me` | 否 | `/me` 指令發的訊息 |
| `reminder` | 否 | 「提醒我」功能由系統機器人發到私訊的提醒 |
| `custom_*` | 否 | 外掛自訂的訊息，例如通話外掛 |
| `burn_on_read` | 否 | 閱後即焚，事件裡看不到內容 |
| `card` | 否 | 【查不到】用途，沒查 |
| `add_bot_teams_channels` | 否 | 【查不到】實際由誰發，沒查 |

**不是 `system_` 開頭、但網頁版也不跳的**：【查不到】網頁版跳通知的判斷裡，除了 `system_` 開頭之外沒有別的種類排除清單（`notification_actions.tsx:263-270`）。所以 `reminder`、`custom_*`、`slack_attachment` 在網頁版都會照一般規則跳。

**`system_` 開頭、但網頁版會跳的**：`system_add_to_channel`，而且 `props.addedUserId` 是自己（`notification_actions.tsx:268`、`webapp/channels/src/packages/mattermost-redux/src/utils/post_utils.ts:30-34`）。伺服器也把被加入的人列進 `mentions`，就算使用者關掉了帳號名稱的提及也一樣（`notification.go:1105-1115`）。

### 對插件的影響

- 判斷系統訊息照設計文件，看 `type` 以 `system_` 開頭。
- `system_add_to_channel` 的例外見「要決定的事」第 2 題。
- `reminder` 是系統機器人發的私訊，照設計文件「機器人傳的私訊照樣算私訊」會跳。和網頁版一致。

---

## 怎麼查的

- 用 `raw.githubusercontent.com` 一個一個讀 tag `v11.9.1` 的原始檔，用 GitHub API 列檔案清單和確認 tag。沒有 clone，也沒有下載壓縮檔。
- 沒有連任何真的 Mattermost 主機，也沒有跑任何程式或測試。標【推論】的地方要在第三階段驗收時順便確認。
