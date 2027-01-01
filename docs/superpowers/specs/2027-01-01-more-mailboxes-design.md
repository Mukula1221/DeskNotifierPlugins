# iCloud、Yahoo、Outlook 和 Proton Mail 設計

日期：2027-01-01。接著 [電子郵件插件設計](2027-01-01-email-plugin-design.md) 做，通知規則、移信和垃圾郵件都照那一份，這裡只寫多出來的。

電子郵件插件在「插件」畫面設定一個信箱，有新信時跳通知。Gmail 已經用真的信箱試過，目前正常〔使用者定 1/1〕。這次要做：

- iCloud、Yahoo、Outlook〔使用者定 1/1〕。
- 試試看 Proton Mail〔使用者定 1/1〕。
- 適合拆開的程式就拆成模組，例如登入驗證〔使用者定 1/1〕。
- 拆模組和 Outlook 做完再一次發布〔使用者定 1/1〕。
- 沒有真的 Outlook 可以測，跳過測試，照查到的規格做，並在插件畫面寫明 Outlook 那邊要設定什麼〔使用者定 1/1〕。

標籤的意思：〔使用者定〕是使用者講的或從選項裡選的，〔Claude 定〕是 Claude 補的，〔查過〕附了查的文件或程式，〔沒查〕還沒實際驗證。

## 四家的狀況

| 信箱 | 現在 | 還缺什麼 |
|---|---|---|
| iCloud | 可以選 | 用真的帳號試 |
| Yahoo | 可以選 | 用真的帳號試 |
| Outlook | 可以選，用瀏覽器登入 | 用真的帳號試。使用者要自己在微軟註冊，填程式編號 |
| Proton Mail | 接不了 | 付費方案、Proton 的 Bridge 程式，主程式還要能幫插件連到自己電腦上的程式 |

## Claude 自己補的決定

使用者看過，選了照這份往下做〔Claude 定・使用者看過 1/1〕：

1. Outlook 用「瀏覽器登入」，不用「在網頁輸入一組代碼」的方式。〔理由：不用打代碼，而且微軟[建議公司封鎖代碼登入](https://learn.microsoft.com/en-us/entra/identity/conditional-access/policy-block-authentication-flows)〕
2. 登入後照樣用 IMAP 收信，不用微軟自己的 Graph API。〔理由：收信、移信、垃圾郵件的程式全部沿用。Graph 要另外寫一套〕
3. 長期有效的登入資料只有主程式拿得到，插件只拿到約一小時有效的通行碼。〔理由：插件出問題時，外洩的東西很快就失效〕
4. 「帳號」那一格保留，登入時帶給微軟。〔理由：收信時本來就要帳號，密碼也跟著帳號走〕
5. 在瀏覽器登入最多等 5 分鐘，通行碼到期前 5 分鐘換新的。兩個數字寫成程式裡的常數，不做成設定。〔理由：一般使用者不需要改〕
6. Outlook 的選項叫「Outlook」，Outlook.com、Hotmail、Live 和公司的 Microsoft 365 都選這個。〔理由：登入的地方一樣〕
7. 公司的 Microsoft 365 不另外處理。管理員核准過就能用，沒核准的話微軟的網頁會說。〔理由：只有公司自己能開放〕
8. 先做 Outlook，Proton Mail 放最後，而且要先確定有付費帳號可以試。〔理由：主程式要為它多開一條連線，沒有人能試就不該加〕
9. Proton Mail 的 `Labels` 底下都不查。〔理由：貼了標籤的信在收件匣或資料夾裡已經有一份〕
10. Bridge 自己產生的憑證不檢查，只限連到自己電腦的時候。〔理由：那份憑證沒有人擔保，一定驗不過，而且資料不會離開電腦〕
11. 選了電子郵件插件時，清單上方也有「打開網頁」。做法是每個信箱服務的選項可以帶一個網址。〔理由：第一版留下來的，要改主程式，所以一起做〕
12. 插件拆成「每家信箱一個檔案」，不拆成每家一個插件。〔理由：使用者已經選了一個插件〕

做的時候補的，使用者還沒看過〔Claude 定〕：

19. 多一格「程式編號」，由使用者自己在微軟註冊後填。〔理由：沒有人註冊好編號可以給大家用，不填誰都登入不了。以後有了，放在那一格的預設值，其他人就不用填〕
20. 註冊和打開 IMAP 的步驟，直接列在設定畫面那兩格的下面，一項一步。〔理由：使用者要求寫在插件畫面〕
21. 登入失敗只有一種說明，請使用者確認帳號一樣，而且打開了 IMAP。〔理由：主機只說登入失敗，分不出是哪一種〕
22. 帳號是微軟自己的網域（`outlook`、`hotmail`、`live`、`msn`）時，通知的「打開網頁」打開個人版，其他的打開公司版。清單上方的一律打開個人版。〔理由：那裡只知道選了 Outlook，不知道帳號〕
23. 換新的通行碼時網路斷掉，30 秒後再試。到過期還換不到，才顯示連不上。〔理由：過期之後主機會說登入失敗，不能因為沒網路就叫使用者重新登入〕
24. 拿到超過 1 分鐘的通行碼被主機拒絕時，先換一份新的再試。新的也被拒絕，才請使用者重新登入。〔理由：電腦睡醒時，插件可能拿過期的通行碼去登入〕
25. 登入成功但主機打不開信箱時，顯示「連不上」並一直重試，說明寫請確認帳號和 IMAP。〔理由：有人回報主機[登入成功後才說沒有連上信箱](https://learn.microsoft.com/en-us/answers/questions/5673167/imap-oauth-regression-user-is-authenticated-but-no)，而且時好時壞，所以不能停下來〕

還沒實際驗證：

13. 〔沒查〕個人的 Outlook.com 帳號用新註冊的程式登入後，IMAP 收不收那個通行碼。微軟的文件說可以，論壇有人說試不成功。
14. 〔沒查〕Outlook 的資料夾有沒有標記號，中文信箱的「刪除的郵件」「垃圾郵件」在 IMAP 裡叫什麼。
15. 〔沒查〕微軟給的登入資料有多長。Windows 認證管理員一筆最多 2,560 bytes〔查過：`deskkit` 的 `WindowsSecretStore.cs`〕，超過時分段存。
16. 〔沒查〕註冊用的微軟目錄多久沒人登入會被停用。微軟論壇上說大約 200 天，沒找到官方文件。停用的話，所有人的 Outlook 都登入不了。
17. 〔沒查〕iCloud 登入之後有沒有「移動」指令。沒有的話，會走第一版已經做好的「複製，找到了才刪」。
18. 〔沒查〕Proton Mail 的全部行為。這台電腦沒有裝 Bridge。

## iCloud 和 Yahoo

選了就能用。2027-01-01 沒有登入，只問主機支援什麼〔查過〕：

| | iCloud | Yahoo | Outlook |
|---|---|---|---|
| 可以用密碼登入 | 可以 | 可以 | 不行，主機直接關掉 |
| 有「移動」指令 | 登入前沒有列出來 | 有 | 有 |
| 會標出垃圾桶和垃圾郵件 | 登入前沒有列出來 | 有 | 沒有列出來 |

- Yahoo 有些帳號[沒有產生應用程式密碼的選項](https://tw.help.yahoo.com/kb/SLN15241.html)，客服也沒辦法開〔查過〕。這種帳號接不了。剛申請的帳號[通常要等兩週左右](https://support.microsoft.com/en-us/support/known-issues/how-to-add-a-yahoo-imap-account-to-outlook-desktop-without-an-app-password)，這是 2023 年的說明〔查過，沒有更新的資料〕。
- 留著 Yahoo，設定畫面寫明有些帳號沒有這個選項，版本說明寫還沒實測〔使用者定 1/1〕。
- Yahoo 不做瀏覽器登入。讀信的權限[要向 Yahoo 申請](https://senders.yahooinc.com/developer/developer-access/)，不能自己在後台打開，換通行碼時還要帶密鑰，公開的程式藏不住〔查過〕。〔Claude 定：Yahoo 沒有核准就做不了〕
- 用真的帳號試過之後，資料夾名稱或登入方式不對就改。沒有帳號可以試的那一家，版本說明寫「還沒用真的信箱測過」。

## Outlook

### 為什麼要先註冊

微軟不收密碼，只收「使用者在微軟的網頁登入，同意某個程式讀信」之後發的通行碼〔查過：[Outlook.com 的設定說明](https://support.microsoft.com/en-us/office/pop-imap-and-smtp-settings-for-outlook-com-d088b986-291d-42b8-9564-9c414e2aa040)〕。「某個程式」要先[在微軟註冊](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app)，拿到一組程式編號。

- 現在由每個使用者自己註冊，把編號填在設定畫面。以後有註冊好的編號，放在預設值，其他使用者就不用註冊。
- 編號不是密碼，可以放在公開的 repo。桌面程式[不能有密鑰](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow)，所以不會產生密鑰〔查過〕。
- 註冊要有 Azure 帳號。免費，但是要用手機和信用卡或金融卡確認身分，卡上可能先出現一筆 1 美元的預授權〔查過：[Azure 免費帳號的說明](https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account)〕。
- 別人登入時，同意畫面會寫「未驗證」，不會出現註冊者的網域〔查過：[發行者網域的說明](https://learn.microsoft.com/en-us/entra/identity-platform/howto-configure-publisher-domain)〕。要變成已驗證，得加入微軟的合作夥伴計畫，先不做。
- 不借用 Thunderbird 這類程式的編號。同意畫面會寫成別的程式，微軟或對方隨時可以擋掉。

### 設定畫面

```
信箱服務            [ Outlook              ▼ ]
程式編號            [                        ]
                    1. 用個人的 Microsoft 帳號登入 entra.microsoft.com。說沒有目錄的話，先申請 Azure 免費帳號。
                    2. 選「應用程式註冊」→「新增註冊」，名稱填 Desk Notifier。
                    3. 「支援的帳戶類型」選「任何 Entra ID 租戶 + 個人 Microsoft 帳戶」。
                    4. 「重新導向 URI」選「公用用戶端/原生」，填 http://localhost，按「註冊」。
                    5. 把「應用程式 (用戶端) 識別碼」貼到這裡。
帳號                [ ming@example.com       ]
Microsoft 帳號      [ 用瀏覽器登入 ]
                    1. 打開 Outlook 網頁版的「設定」→「郵件」→「轉寄和 IMAP」。
                    2. 打開「允許裝置和應用程式使用 IMAP」，按「儲存」。
                    3. 回到這裡按「用瀏覽器登入」，登入後同意讓 Desk Notifier 讀信。
多久查一次          [ 每 1 分鐘            ▼ ]
```

按了「用瀏覽器登入」之後：

| 狀態 | 畫面 |
|---|---|
| 等使用者在瀏覽器登入 | 「等你在瀏覽器登入…」和「取消」 |
| 登入好了 | 「已登入」和「重新登入」，按「儲存並啟用」才存起來 |
| 使用者關掉瀏覽器，或超過 5 分鐘 | 「沒有完成登入，請再按一次」 |
| 在微軟的網頁按了不同意 | 「沒有同意讓 Desk Notifier 讀信」 |

- Outlook.com 的 IMAP [預設關閉](https://support.microsoft.com/en-us/office/pop-imap-and-smtp-settings-for-outlook-com-d088b986-291d-42b8-9564-9c414e2aa040)〔查過〕，所以步驟寫在按鈕下面。名稱照[中文說明頁](https://support.microsoft.com/zh-tw/office/pop-imap-and-smtp-settings-for-outlook-com-d088b986-291d-42b8-9564-9c414e2aa040)和[中文註冊說明](https://learn.microsoft.com/zh-tw/entra/identity-platform/quickstart-register-app)〔查過〕，沒有打開真的畫面對過〔沒查〕。
- 換了帳號就要重新登入，和換帳號要重新輸入密碼一樣。

### 登入的過程

```
你            主程式                    瀏覽器（微軟的網頁）      插件
│ 按「用瀏覽器登入」                     │                         │
│────────────→│ 在自己電腦上開一個暫時的 port                     │
│             │ 打開微軟的登入網頁 ─────→│                         │
│ 輸入帳密、按同意 ─────────────────────→│                         │
│             │←── 把一次性的代碼送回那個 port                     │
│             │ 關掉 port，用代碼跟微軟換登入資料                  │
│             │ 存進認證管理員或鑰匙圈                             │
│             │ 一小時有效的通行碼 ──────────────────────────────→│ 用通行碼收信
│             │ 快到期時換新的，再交一次 ────────────────────────→│
```

- 密碼只打在微軟的網頁上，主程式和插件都看不到。
- 暫時的 port 只收自己電腦的連線，收到代碼或時間到就關掉。代碼要配上這次登入產生的驗證值才換得到東西（PKCE 和 `state`），別的程式搶到代碼也沒用。
- 別的程式連到這個 port 時不理它，繼續等瀏覽器。
- 登入資料 [90 天沒用就會失效](https://learn.microsoft.com/en-us/entra/identity-platform/refresh-tokens)，每次用都會拿到新的一份〔查過〕。Desk Notifier 平常開著就不會過期。
- 改了微軟的密碼，或在微軟帳號裡拿掉 Desk Notifier 之後，插件顯示「需要重新登入」，和現在密碼錯誤時一樣。
- 匯出設定時不包含登入資料，和密碼一樣。

### 收信

| | Outlook |
|---|---|
| 主機 | `outlook.office365.com`，port 993 |
| 要的權限 | `https://outlook.office.com/IMAP.AccessAsUser.All`，加上 `offline_access` 才不用每小時登入一次〔[查過](https://learn.microsoft.com/en-us/exchange/client-developer/legacy-protocols/how-to-authenticate-an-imap-pop-smtp-application-by-using-oauth)〕 |
| 打開網頁 | `https://outlook.live.com/mail/`，公司帳號是 `https://outlook.office.com/mail/` |
| 刪除通知時移信 | 一個資料夾一個指令，和 Gmail 一樣 |

- IMAP 沒有「只能讀」的權限，微軟的同意畫面會寫可以讀寫信件。插件還是只讀，打開開關才會改已讀或移信。
- 「其他」信箱填了 Outlook 的主機時，說「請在「信箱服務」選 Outlook」。

## Proton Mail

Proton 的信在伺服器上是加密的，收信軟體要透過 Proton 的 Bridge。Bridge 是裝在自己電腦上的程式，負責解密，再讓收信軟體連到 `127.0.0.1`，也就是自己這台電腦。

- Bridge [只有付費方案能用](https://proton.me/support/imap-smtp-and-pop3-setup)〔查過〕。免費帳號接不了。
- Bridge 要一直開著，關掉就收不到通知。
- 插件關在沙箱裡，連不到自己電腦上的程式〔查過：`desk-notifier` 的 `docs/writing-plugins.md`〕。要放行整個沙箱的話，Windows 得用[系統管理員的指令](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/troubleshooting-uwp-firewall)，而且插件就能連到電腦上所有的服務。

做法是由主程式連到 Bridge，再把資料轉給插件：

```
插件（沙箱裡）⇄ 主程式 ⇄ 127.0.0.1:1143（Bridge）⇄ Proton
```

- 主程式只連 `127.0.0.1`，只連設定畫面上那一格填的 port。插件不能自己指定別的。
- 設定畫面：帳號、Bridge 密碼（Bridge 產生的，不是 Proton 的密碼）、Bridge 的 port（預設 1143〔查過：[Bridge 的程式](https://github.com/ProtonMail/proton-bridge/blob/master/internal/vault/types_settings.go)〕）。
- Bridge 有「移動」指令，也會標出垃圾桶和垃圾郵件〔查過：[Bridge 用的收信程式](https://github.com/ProtonMail/gluon)〕，移信和垃圾郵件的開關都能沿用。
- 「打開網頁」打開 `https://mail.proton.me`。
- 連不上時說「連不到 Proton Mail Bridge，請確認 Bridge 有打開」。

不走的路：

- 直接連 Proton 的伺服器。Proton 沒有公開給別人用的介面，要自己處理解密，Proton 一改就壞。
- 忽略沙箱直接執行。其他插件的保護也會跟著變弱。

## 拆成哪些模組

| 模組 | 放在哪裡 | 負責什麼 | 誰會用 |
|---|---|---|---|
| 瀏覽器登入 | DeskKit（三個程式共用的工具） | 打開瀏覽器、收回代碼、換成登入資料、快到期時換新。不認識微軟，也不認識信箱 | 現在是 Outlook。以後別的插件或程式要「用某某帳號登入」時直接用 |
| 登入資料保管 | 主程式 | 存登入資料，只把短期的通行碼交給插件 | 所有用瀏覽器登入的插件 |
| 信箱的登入方式 | 收信插件共用的資料夾 | 用密碼登入、用通行碼登入，兩種做法 | Mail2000 和電子郵件插件 |
| 每家信箱 | 電子郵件插件 | 一家一個檔案：主機、網址、資料夾名稱、登入失敗時怎麼說。Gmail 的分頁和網址也在 Gmail 那一個檔案 | 電子郵件插件 |
| 連到自己電腦上的程式 | 主程式 | 幫插件連到使用者填的那個 port | 只有 Proton Mail，做的時候才加 |

不拆的：收信、移信、轉換內容，第一版已經是兩個插件共用。再拆細的話，改一個行為要動好幾個地方。

瀏覽器登入放在 DeskKit 而不是插件裡，原因是沙箱裡的插件不能開 port，也不能打開瀏覽器。

## 程式怎麼改

- **`deskkit`（0.13.0）**：新的瀏覽器登入。密碼欄位多一個屬性，說明「這一格用瀏覽器登入」，表單畫成按鈕。底下還是密碼欄位，所以綁定帳號、匯出時拿掉、移除插件時刪掉都沿用現在的程式。
- **`desk-notifier`（1.11.0）**：登入資料保管，執行中把新的通行碼交給插件。選項可以帶網址，清單上方的「打開網頁」會用到。`docs/writing-plugins.md` 補上寫法，`SECURITY.md` 補上登入資料怎麼保管。做 Proton Mail 時，`SECURITY.md` 裡「連不到這台電腦上的服務」那一句也要改。
- **`desk-notifier-plugins`**：拆模組，加 Outlook。Mail2000 的行為和版本不變。有 Outlook 的那一版要主程式 1.11.0 以上。
- 不加新的套件。MailKit 支援用通行碼登入和接別人開好的連線〔查過：套件附的說明檔〕。微軟的登入套件（MSAL）不用，只有微軟能用，而且[過程是公開的標準](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow)。

## 順序

1. 0.1.0 先不推也不發布，Outlook 做完再一起發布成 1.0.0〔使用者定 1/1〕。
2. 插件拆模組，行為不變。有 iCloud、Yahoo 帳號的話同時試。
3. DeskKit 的瀏覽器登入，和用它做的測試小工具。
4. 主程式、Outlook。沒有真的帳號，跳過用小工具確認那一步〔使用者定 1/1〕。小工具留著，之後有人有帳號可以跑。
5. 發布之後，有帳號的人照驗收步驟測，第 13 到 15 條在那時候確認。
6. 有付費的 Proton 帳號才做 Proton Mail。

## 測試和驗收

自動測試：

- 瀏覽器登入用假的登入網站：成功、不同意、時間到、取消、驗證值不對、別的程式先連進來。每一種之後 port 都有關掉。
- 登入資料不會寫進 log、設定檔、匯出檔，也不會交給插件。
- 通行碼到期前換新，插件重新連線時用的是新的。換不到時顯示「需要重新登入」，網路斷掉時照現在的規則重試。
- 換了帳號之後，拿不到舊的登入資料。
- Mail2000 插件原本的 311 個測試全部照樣通過。
- 假主機裝成 Outlook：只收通行碼、沒有標記號、有「移動」指令。
- Proton Mail：插件只連得到設定裡那個 port，別的 port 和別的主機都連不到。

有真的 Outlook 帳號的人驗收，步驟在 `docs/email-plugin-acceptance.md` 第 17 到 24 項：

1. 登入、收一封有附件的信，通知和內容都對。
2. 開著超過一小時，之後的新信照樣跳。
3. 關掉 Desk Notifier 再打開，不用重新登入。
4. 刪除通知再復原，信移到「刪除的郵件」再回來。
5. 在微軟帳號裡拿掉 Desk Notifier，插件顯示「需要重新登入」。

## 已知限制

- **公司的 Microsoft 365 多半要管理員核准。** 微軟現在的預設是一般使用者不能自己同意讀信的權限〔查過：[同意規則的說明](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/manage-app-consent-policies)，列了 `IMAP.AccessAsUser.All`〕。個人的 Outlook.com 不受這條影響，要用小工具確認〔沒查〕。
- Outlook 分成「焦點」和「其他」的信，IMAP 看不出來，兩邊都會跳〔沒查：主機列出來的功能裡沒有相關的〕。
- 註冊用的微軟目錄被停用時，用那個編號的人都登入不了，要再註冊一次。註冊的人偶爾登入微軟的管理網頁就不會碰到。

## 附錄：在微軟註冊 Desk Notifier

設定畫面上有一樣的步驟。大約 10 分鐘〔沒查：沒有實際走過，畫面文字可能不同〕。

1. 用個人的 Microsoft 帳號打開 `https://entra.microsoft.com`。說沒有目錄的話，先[建立 Azure 免費帳號](https://azure.microsoft.com/pricing/purchase-options/azure-account)。
2. 左邊選「Entra ID」→「App registrations」→「New registration」。
3. 名稱填 `Desk Notifier`。別人登入時看得到這個名稱。
4. 「Supported account types」選「Any Entra ID Tenant + Personal Microsoft accounts」。選錯的話，個人的 Outlook.com 登入不了。
5. 「Redirect URI」的種類選「Public client/native」，網址填 `http://localhost`。
6. 按「Register」，複製「Application (client) ID」那一串，貼到設定畫面的「程式編號」。不用產生密鑰。

不要用公司的帳號註冊。註冊之後[不能搬到別的目錄](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app)〔查過〕，離開公司就管不到了。
