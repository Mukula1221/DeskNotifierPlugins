# Mail2000：只有 HTML 的信轉成 Markdown 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 只有 HTML 版的信，閱讀畫面顯示粗體、斜體、刪除線、標題、清單、引言、表格和連結，不再只有純文字。

**Architecture:** Mail2000 插件用 MimeKit 的 `HtmlTokenizer` 讀 HTML 標籤，自己建一棵只有元素和文字的樹，再把樹轉成 Markdown 交給主程式。主程式照 Mattermost 用的同一份白名單畫，不用改。清單那一行和系統通知的預覽，用同一次轉換順便產出的純文字。

**Tech Stack:** .NET 10、MailKit／MimeKit 5.0.0、xUnit v3。

**Spec:** `desk-notifier/docs/superpowers/specs/2026-12-07-message-content-design.md` 第 13.3 節的備案（插件用 `HtmlTokenizer` 轉成 Markdown）。使用者 2026-12-17 決定改用這個做法。

## Global Constraints

- 主程式不收 HTML。`ContentFormat` 只有 `PlainText` 和 `Markdown`。
- 主程式的 Markdown：`DisableHtml`、pipe table、刪除線、裸網址三個擴充。單一換行當換行。表格最多 20 欄、200 列，超過用程式碼區塊顯示原文。
- 主程式只把 `http`、`https` 的完整網址當連結。
- 轉換不連網：圖片只留替代文字，`script`、`style` 和隱藏元素不輸出。
- `HtmlToMarkdown` 巢狀最多 256 層，超過丟 `FormatException`。
- Ruling: 轉 Markdown 失敗時退回 MimeKit 的 `HtmlToText`（最多 4096 層），格式 `PlainText`，和 1.0.0 一樣。這也轉不了才不帶內文，log 寫「N 封信的內文轉不出來」。
- 有 `text/html` 就用 `text/html`，沒有才用 `text/plain`，格式 `PlainText`。Gmail 和電子報的純文字版本是程式自動轉的，粗體變成 `*字*`，連結變成一長串網址。
- 插件版本 1.1.0。主程式最低版本不變。

## Rulings

- Ruling: 建樹，不用邊讀 token 邊輸出。表格要等整張讀完才知道是資料表還是排版用的表格。輸入只有前 256 KB，樹的大小有上限。
- Ruling: 資料表的條件：至少 2 列、最多那一列至少 2 欄、不超過 20 欄 200 列、沒有巢狀表格、每格只有一段文字、`role` 不是 `presentation`。不符合的表格攤平成一段一段。
- Ruling: 第一列當表頭。Markdown 的表格一定要有表頭。
- Ruling: 格子裡的換行換成空白。Markdown 表格的格子裡沒辦法換行。
- Ruling: 粗體、斜體、刪除線在文字層級處理，不巢狀輸出。刪除線和粗體斜體同時出現時只留刪除線。標記前後的空白和標點移到標記外面，避免 CommonMark 的規則讓 `**` 原樣露出來，例如 `境**「好了」**` 會露出星號。
- Ruling: 連結裡的字不加粗體斜體。主程式畫連結時本來就不留樣式。
- Ruling: 文字裡的 `http://`、`https://` 網址插件自己包成 `[網址](網址)`。Markdig 的裸網址擴充遇到前面緊接中文字的網址不會轉。網址結束的規則和主程式純文字一樣。
- Ruling: 沒有文字的連結（只有沒替代文字的圖片）整個不輸出。
- Ruling: 隱藏元素：`hidden` 屬性，或 `style` 有 `display:none`、`visibility:hidden`、`mso-hide:all`。
- Ruling: 連續兩個以上的 `<br>` 當成分段。
- Ruling: 預覽用的純文字不含網址，只有連結文字。
- Ruling: 清單和引言最多包 8 層，更深的放在第 8 層，和閱讀畫面一樣。每多一層，裡面每一行都要多加縮排或 `>`，故意做很深的信會讓 Markdown 變成原信的上百倍。
- Ruling: 連結文字開頭看起來是網址（`https://`、`www.`、`bank.example` 這種），網站卻和真正打開的不同時，後面加「（真正的網站）」。網站用 punycode，開頭的 `www.` 拿掉，主程式才不會把它變成連結。真正的網站是連結文字那個網站的子網域時不加。
- Ruling: Markdown 最多 20,000 字，和主程式留下的上限一樣。在區塊之間停，放不下的區塊和後面的都不寫，`IsTruncated` 是 true。第一個區塊就超過時照樣寫，讓主程式截斷。

## Review Focus

- 中文字緊貼粗體、粗體頭尾是標點：畫面上不能露出 `*`。（Task 1 測試 `Bold_NextToChinesePunctuation_KeepsMarkersValid`）
- 原文本來就有 `*`、`#`、`1.`、`|`、`&amp;`：顯示原樣。（Task 1 `MarkdownCharacters_AreEscaped`）
- 網址緊接在中文字後面：可以點。（Task 1 `BareUrl_AfterChinese_BecomesLink`）
- 電子報的巢狀排版表格：攤平成段落，不變成一堆 `|`。（Task 2 `LayoutTables_AreFlattened`）
- 沒關的 `<p>`、`<li>`、`<td>` 和多出來的結束標籤：文字不能不見。（Task 2 `UnclosedTags_KeepAllText`）

---

### Task 1: 段落和行內的轉換

**Files:**
- Create: `src/Mail2000/Rules/HtmlTree.cs`
- Create: `src/Mail2000/Rules/HtmlToMarkdown.cs`（HTML 樹轉成區塊）
- Create: `src/Mail2000/Rules/MarkdownWriter.cs`（區塊寫成 Markdown 和純文字）
- Test: `tests/Mail2000.Tests/HtmlToMarkdownTests.cs`

**Interfaces:**
- Produces: `internal static partial class HtmlToMarkdown { public static ConvertedHtml Convert(string html); }`，`internal sealed record ConvertedHtml(string Markdown, string PlainText);`。巢狀超過 256 層丟 `FormatException`。

- [x] **Step 1: 寫失敗的測試**（`Convert(html).Markdown` 和 `.PlainText` 的完整字串）
  - `Paragraphs_AreSeparatedByBlankLines`：`<p>甲</p><div>乙</div>` → `甲\n\n乙`
  - `Whitespace_IsCollapsed`：`<p>  a\n  b&nbsp; c </p>` → `a b c`
  - `Emphasis_BecomesMarkdown`：`<b>粗</b><i>斜</i><s>刪</s>` 各自變 `**粗**`、`*斜*`、`~~刪~~`（中間夾文字）
  - `Bold_NextToChinesePunctuation_KeepsMarkersValid`：`測試<b>「好了」</b>喔` → `測試「**好了**」喔`
  - `MarkdownCharacters_AreEscaped`：`<p>1. *a* #b |c| &amp;amp;</p>` 的輸出用 Markdig（測試專案加 Markdig 參考）解析後文字等於原文
  - `Link_KeepsTextAndUrl`：`<a href="https://a.example/x(1)">說明</a>` → `[說明](https://a.example/x%281%29)`，PlainText 是 `說明`
  - `NonHttpLink_IsText`：`mailto:`、`javascript:`、`#top` 只留文字
  - `BareUrl_AfterChinese_BecomesLink`：`請至https://a.example/f。` → `請至[https://a.example/f](https://a.example/f)。`
  - `Image_LeavesAltTextOnly`：不出現 `src` 的網址
  - `ScriptsStylesAndHiddenElements_AreDropped`：`script`、`style`、`hidden`、`display:none`、`mso-hide:all`
  - `LineBreaks`：一個 `<br>` 換行，兩個 `<br>` 分段
  - `TooDeep_Throws`：257 層 `<div>` 丟 `FormatException`，256 層不丟
- [x] **Step 2: 跑測試確認失敗**：`dotnet test tests/Mail2000.Tests --filter FullyQualifiedName~HtmlToMarkdownTests`，預期編譯失敗
- [x] **Step 3: 實作 `HtmlTree.Parse(string html)`**：`HtmlTokenizer` 讀 token，void 元素不進堆疊，`p`、`li`、`td`／`th`、`tr` 照 HTML 規則自動關閉，結束標籤找不到對應的開始標籤就忽略
- [x] **Step 4: 實作 `HtmlToMarkdown.Convert`** 的段落和行內部分
- [x] **Step 5: 跑測試確認通過**
- [x] **Step 6: Commit**

### Task 2: 區塊和表格

**Files:**
- Modify: `src/Mail2000/Rules/HtmlToMarkdown.cs`
- Test: `tests/Mail2000.Tests/HtmlToMarkdownTests.cs`

- [x] **Step 1: 寫失敗的測試**
  - `Headings`：`<h2>標題</h2>` → `## 標題`
  - `Lists_NestAndNumber`：`<ol start="3"><li>甲<ul><li>乙</li></ul></li><li>丙</li></ol>` → `3. 甲\n   - 乙\n4. 丙`
  - `Blockquote`、`Pre_BecomesCodeFence`、`Hr_BecomesRule`
  - `DataTable_BecomesPipeTable`：兩列兩欄，第一列當表頭，`|` 被跳脫，`colspan` 補空格
  - `LayoutTables_AreFlattened`：巢狀表格、只有一欄、`role="presentation"`、格子裡有清單
  - `UnclosedTags_KeepAllText`：`<p>甲<p>乙<ul><li>丙<li>丁</ul><table><tr><td>戊<td>己</table></div></span>庚`
- [x] **Step 2: 跑測試確認失敗**
- [x] **Step 3: 實作**
- [x] **Step 4: 跑測試確認通過**
- [x] **Step 5: Commit**

### Task 3: 接進 Mail2000、升版

**Files:**
- Modify: `src/Mail2000/Rules/MailContent.cs`（HTML 用 `HtmlToMarkdown`，格式 `Markdown`）
- Modify: `src/Mail2000/Rules/MailNotifications.cs`（`WithContent(NotificationItem item, MessageContent content, string plainText)`，預覽用 `plainText`）
- Modify: `src/Mail2000/MailPoller.cs`
- Modify: `src/Mail2000/Mail2000.csproj`（1.1.0）、`src/Mail2000/CHANGELOG.md`
- Test: `tests/Mail2000.Tests/MailPollerTests.cs`、`tests/Mail2000.Tests/MailNotificationsTests.cs`

**Interfaces:**
- Produces: `MailContent.Create` 回傳 `MailBody?`，`internal sealed record MailBody(MessageContent Content, string PlainText);`

- [x] **Step 1: 改測試**：`HtmlMail_BecomesText_WithoutScriptsOrImages` 改成 `HtmlMail_BecomesMarkdown_WithoutScriptsOrImages`，預期 `Format` 是 `Markdown`、有 `**好了**` 和 `[說明](https://docs.example.com/guide)`，預覽那一行沒有 `*` 和網址。純文字信的 `Format` 還是 `PlainText`。
- [x] **Step 2: 跑測試確認失敗**
- [x] **Step 3: 實作**
- [x] **Step 4: 跑 Mail2000 全部測試確認通過**：`dotnet test tests/Mail2000.Tests`
- [x] **Step 5: Commit**
