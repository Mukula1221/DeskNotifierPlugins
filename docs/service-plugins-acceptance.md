# GitLab、Jira、GitHub 插件驗收項目

這一版多三個插件，各負責一種服務。有人請你 review、把單指派給你、提到你、留言，或 pipeline 失敗時，Desk Notifier 會跳通知。

- GitLab 和 GitHub 照你在服務上替每個專案設的通知範圍，再用插件的「要通知的事」挑要哪些。
- Jira 沒有每個專案的通知設定，用「哪些單」和「要通知的事」挑。
- 規則和理由寫在設計文件：[共用](superpowers/specs/2026-12-27-service-plugins-common-design.md)、[GitLab](superpowers/specs/2026-12-27-gitlab-plugin-design.md)、[Jira](superpowers/specs/2026-12-27-jira-plugin-design.md)、[GitHub](superpowers/specs/2026-12-27-github-plugin-design.md)。

自動測試涵蓋：每一種事的標題和開關、新舊兩種格式的回應、離線補漏、不重複通知、在網頁上處理過會變已讀、主機出錯時的說明、換成別人的帳號時重新開始。測試用的是假主機。下面要用真的服務確認，每一項填「通過」或「不通過」。

更新日期：2026-12-28。

## 時間不夠時先測這些

每個插件先做第 1 到 3 項。連得上、收得到留言，就代表主機的回應和插件想的一樣，其他項目多半也會過。

三家裡最需要確認的是舊版 Jira 和 GitHub 的收件匣。這兩個一定要登入才看得到，開發時只對過官方文件。

## 安裝

需要主程式 0.16.0 以上。

1. 到 GitHub Actions 那次執行頁面最下面的「Artifacts」，下載三個插件檔。要自己打包的話，在 `desk-notifier-plugins` 的根目錄執行，需要 .NET 10 SDK：

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/GitLab/GitLab.csproj --output artifacts
   ```

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Jira/Jira.csproj --output artifacts
   ```

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/GitHub/GitHub.csproj --output artifacts
   ```

   做出 `artifacts` 裡的 `GitLab-1.0.0.dnplugin`、`Jira-1.0.0.dnplugin`、`GitHub-1.0.0.dnplugin`。

2. 到 Desk Notifier 的「設定」，捲到最下面，打開「開發者」的「允許從檔案安裝沒有簽章的插件」，按「允許」。
3. 到「插件」畫面按「從檔案安裝…」，三個檔各裝一次。都裝好後按畫面上方的「重新啟動」。
4. 在左欄點要測的插件，填好設定，按「測試連線」，再按「儲存並啟用」。

第一次啟用只記住現在的位置，啟用之前的事不會跳。插件每 1 分鐘查一次，所以下面每一項等 1 到 2 分鐘才會跳。

## GitLab

準備：

- 一個測試專案，和另一個帳號（同事幫忙，或自己的第二個帳號）。
- 在 GitLab 的 Edit profile → Access → Personal access tokens 建一把 token，權限勾 `read_api`。

1. **連線**
   - 做：填網址和 token，按「測試連線」。再把 token 改錯一個字，按一次。網址後面多貼專案的路徑，再按一次。
   - 預期：第一次成功。第二次寫「Token 不對或已經過期，請重新輸入」。第三次成功。
   - 結果：

2. **請你 review**
   - 做：對方開一個 MR，Reviewer 選你。點那一則的「打開網頁」。
   - 預期：只跳一則「GitLab：王小明 請你 review web!12」，不會另外跳「開了 web!12」。內文第一行是 MR 的標題。網頁開到那個 MR。
   - 結果：

3. **留言和提到你**
   - 做：對方在那個 MR 留一則言，再留一則有 `@你的帳號` 的。
   - 預期：跳兩則，一則「在 web!12 留言」，一則「在 web!12 提到你」。第二行是留言的開頭，閱讀畫面看得到整則留言。
   - 結果：

4. **在 GitLab 處理完會變已讀**
   - 做：到 GitLab 的 To-Do List，把「請你 review」那一項標成完成。
   - 預期：Desk Notifier 的那一則變成已讀，其他的不變。
   - 結果：

5. **照專案的通知設定**
   - 做：在 GitLab 專案的鈴鐺選 Watch，對方開一個跟你無關的 issue。再改成 Participate，等 10 分鐘，對方再開一個。
   - 預期：第一個跳「開了 web#34」，第二個不跳。
   - 結果：

6. **關掉一種**
   - 做：在插件的「要通知的事」取消「留言」，按「儲存」。對方再留一則言。測完勾回來。
   - 預期：不跳。
   - 結果：

7. **不通知某個專案**
   - 做：「專案」選「除了勾選的專案」，按「載入清單」，勾那個專案，按「儲存」。對方再請你 review 一個 MR。測完改回「全部」。
   - 預期：清單照群組分層。不跳。
   - 結果：

8. **Pipeline**
   - 做：推一個會讓 pipeline 失敗的 commit，再推一個修好的。
   - 預期：先跳「web 的 pipeline 失敗」，再跳「web 的 pipeline 修好了」。
   - 結果：

9. **關掉時漏掉的**
   - 做：結束 Desk Notifier，請對方留兩三則言，再打開。
   - 預期：漏掉的補進清單，時間是對方留言的時間。
   - 結果：

## Jira

準備：

- 自己的帳號，和一位可以改單的同事。
- 不要故意打錯密碼。錯太多次，Jira 會要求輸入驗證碼。
- Jira 11 以後預設不能用帳號密碼。先在 Jira 的個人資料 → Personal Access Tokens 建一把 token，第 1 項的「登入方式」改選「Token」。
- 雲端版的「登入方式」選「雲端版」，填 Email 和 API token。token 有沒有選 scopes 都可以，有選的話要勾 `read:jira-work` 和 `read:jira-user`。

1. **連線**
   - 做：填網址，「登入方式」選「帳號密碼」，填帳號密碼，按「測試連線」。再把「登入方式」改成「雲端版」，隨便填，按一次。
   - 預期：第一次成功。第二次寫「這台是自己架的 Jira，登入方式請改選「帳號密碼」」，8.14 以後的版本後面會多「或「Token」」。
   - 結果：

2. **指派給你**
   - 做：同事把一張單指派給你。點那一則的「打開網頁」。
   - 預期：跳「Jira：王小明 把 SHOP-123 指派給你」，內文是單的標題。網頁開到那張單。
   - 結果：

3. **留言和提到你**
   - 做：同事在那張單留言。再到一張跟你無關的單留言，內容 `@你`。
   - 預期：跳兩則，一則「在 SHOP-123 留言」，一則「在 SHOP-456 提到你」。
   - 結果：

4. **改狀態順便留言**
   - 做：同事改狀態，在跳出來的視窗順便留言。
   - 預期：只跳一則，標題是「把 SHOP-123 改成「已完成」」，第二行是留言的開頭。
   - 結果：

5. **開關**
   - 做：同事改優先度，再改修復版本。然後在插件勾「修復版本、Sprint 改變」，按「儲存」，同事再改一次修復版本。
   - 預期：優先度會跳。第一次改修復版本不跳，第二次會跳。
   - 結果：

6. **自己做過的事**
   - 做：自己在那張單留言。
   - 預期：不跳，那張單之前的通知變成已讀。
   - 結果：

7. **只通知某個專案**
   - 做：「專案」選「只有勾選的專案」，按「載入清單」，勾另一個專案，按「儲存」。同事再到原本那張單留言。測完改回「全部」。
   - 預期：不跳。
   - 結果：

8. **排版**
   - 做：同事留一則言，裡面有清單、粗體、表格和程式碼。在 Desk Notifier 點開那一則。
   - 預期：閱讀畫面的排版和 Jira 上差不多，沒有露出 `*粗體*`、`{code}` 這種符號。
   - 結果：

9. **關掉時漏掉的**
   - 做：結束 Desk Notifier，請同事改兩三張你的單，再打開。
   - 預期：漏掉的補進清單。
   - 結果：

## GitHub

準備：

- 一個測試 repo，和另一個 GitHub 帳號。
- 到 GitHub 的 Settings → Notifications，Watching 和 Participating 都要打開「On GitHub」。只開 Email 的話，插件什麼都收不到。同一頁 System 底下的 Actions 也選「On GitHub」，第 7 項才會跳。
- 在測試 repo 右上角按 Watch，選 All Activity。GitHub 不會自動 Watch 新的 repo，自己開的也一樣。
- 在 GitHub 的 Settings → Developer settings → Personal access tokens → Tokens (classic) 建一把 token，權限勾 `notifications`。測試 repo 是私人的話，再勾 `repo`。

1. **連線**
   - 做：填 token，按「測試連線」。有 `github_pat_` 開頭的 token 的話，也貼上去按一次。換回正確的 token，「Repo」選「只有勾選的 repo」，按「載入清單」。測完改回「全部」。
   - 預期：第一次成功。第二次寫「GitHub 的通知只能用 classic token，這把是 fine-grained token」。清單列得出自己的和組織的 repo，照擁有者分層。
   - 結果：

2. **請你 review**
   - 做：對方開一個 PR，Reviewers 選你。點那一則的「打開網頁」。
   - 預期：只跳一則「GitHub：octocat 請你 review web#12」，內文第一行是 PR 的標題。網頁開到那個 PR。
   - 結果：

3. **留言**
   - 做：對方在同一個 PR 留兩則言。
   - 預期：跳兩則「octocat 在 web#12 留言」，不是「請你 review」。
   - 結果：

4. **在 GitHub 讀過會變已讀**
   - 做：在 GitHub 網頁打開那個 PR。
   - 預期：Desk Notifier 裡那個 PR 的通知都變成已讀。
   - 結果：

5. **照 repo 的 Watch 設定**
   - 做：repo 的 Watch 選 All Activity，對方開一個跟你無關的 issue。改成 Participating and @mentions，對方再開一個。
   - 預期：第一個跳，第二個不跳。
   - 結果：

6. **只通知我參與的**
   - 做：repo 的 Watch 選 All Activity。插件的「通知範圍」選「只通知我參與的」，按「儲存」。對方再開一個 issue。測完改回來。
   - 預期：不跳。
   - 結果：

7. **Actions 失敗**
   - 做：推一個會讓 Actions 失敗的 commit。
   - 預期：跳「web 的 Actions 失敗」，內文是 workflow 的名稱和分支。
   - 結果：

8. **已讀同步**
   - 做：打開「已讀狀態同步到 GitHub」，按「儲存」。對方在一個 PR 留兩則言。在 Desk Notifier 只看第一則，等 1 分鐘，看 GitHub 的收件匣。再看第二則，等 1 分鐘，再看一次。
   - 預期：只看一則時，收件匣的那個 PR 還是未讀。兩則都看過後變成已讀。
   - 結果：

9. **看不到內容的私人 repo**
   - 做：換成只勾 `notifications` 的 token。對方在私人 repo 開一個 PR 請你 review，再留一則言。
   - 預期：先跳「有人請你 review web#12」，再跳「web#12 有新動靜」。
   - 結果：

10. **關掉時漏掉的**
    - 做：結束 Desk Notifier，請對方留兩三則言，再打開。
    - 預期：漏掉的補進清單。
    - 結果：

## 跟通知信重複時

GitLab 和 Jira 也會寄信到 Mail2000 時，同一件事會跳兩次。在信箱設一條過濾規則，把那些信放進一個資料夾，再到 Mail2000 連線的「不用跳通知的資料夾」勾那個資料夾。

## 不通過時

把這兩樣告訴維護者：

- 「插件」畫面上，那個插件的狀態文字。
- `%LOCALAPPDATA%\DeskNotifier\logs` 裡最新的 log，貼那段時間的幾行。這三個插件不會把 token、密碼、單的標題和留言的內容寫進 log，但是看得到專案和單的編號。
