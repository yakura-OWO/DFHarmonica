<p align="center">
  <img src="DFHarmonica/Assets/AppIcon.png" width="96" alt="DFHarmonica 圖示">
</p>

<h1 align="center">DFHarmonica</h1>

<p align="center">《三角洲行動》口琴的音遊式按鍵提示工具</p>

<p align="center"><b>繁體中文</b> | <a href="README.md">English</a></p>

DFHarmonica 會在遊戲的口琴面板正上方疊一個透明懸浮窗，依 MIDI 歌曲顯示瀑布式按鍵提示，演奏仍然由你自己完成。

> **本程式不會模擬任何鍵盤或滑鼠輸入**，不讀取或修改遊戲記憶體，也沒有遙測、上傳或下載功能。

## 功能

- **瀑布提示**：8 欄對準遊戲面板的 `Z X C V B N M ,`，方塊上的滑鼠圖示標出要按住的鍵
- **MIDI 匯入**：自動挑選旋律聲部、把和弦收斂成單音，並移調到口琴音域，也可以手動調整
- **配樂**：用同一個 MIDI 播放，可選全部聲部、只播伴奏、只播旋律或關閉，會跟著速度、移調與暫停
- **讀鍵（選用，預設關閉）**：按鍵回饋、判定、跟練模式（按對才繼續）與按鍵音效
- **播放控制**：進度條跳轉，速度 0.5×–1.5×
- **曲庫**：匯入的 MIDI 會保留在程式內，可隨時載入或刪除
- **外觀**：淺色／深色模式、四組配色主題、可切換的自訂背景圖，懸浮窗與面板的透明度都能調整
- **語言**：繁體中文與英文，預設跟隨 Windows 顯示語言
- **全域熱鍵**：遊戲在前景時也能操作，按鍵可自訂

## 系統需求

- Windows x64
- 遊戲設為**無邊框視窗**（獨佔全螢幕會蓋住懸浮窗）
- 依使用的版本而定：
  - `win-x64`：需要 [.NET 10 桌面執行階段](https://dotnet.microsoft.com/download/dotnet/10.0)
  - `win-x64-standalone`：單一 exe，不用另外安裝

## 快速開始

1. 到 [Releases](https://github.com/yakura-OWO/Delta-Force_-harmonica_GUI/releases) 下載 zip 並解壓縮。如果還沒有可下載的版本，請參考[從原始碼編譯](#從原始碼編譯)。
2. 執行 `DFHarmonica.exe`。
3. 到「曲庫」頁匯入 MIDI，或把 `.mid` 檔拖進視窗。
4. 在遊戲中拿出口琴。懸浮窗沒對齊時，按「對齊遊戲面板」，再用「調整版面」（F7）微調。
5. 按 **F8** 開始。

想使用判定、跟練或按鍵音效時，請打開「啟用讀鍵」。遊戲在前景時如果讀不到按鍵，請按「以管理員身分重新啟動」再試一次。

## 遊戲鍵位

| 鍵 | Z | X | C | V | B | N | M | , |
|---|---|---|---|---|---|---|---|---|
| 音 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 高音 1 |

| 按住 | 效果 |
|---|---|
| 滑鼠左鍵 | 降八度 |
| 滑鼠右鍵 | 升八度 |
| 滑鼠中鍵 | 升半音 |

同一個音有多種按法時，提示會選滑鼠鍵最少的那種。判定以音高為準，其他按法也算對。

## 預設熱鍵

可在設定頁修改。

| 功能 | 熱鍵 |
|---|---|
| 開始／暫停 | F8 |
| 重來 | F9 |
| 顯示／隱藏懸浮窗 | F10 |
| 調整版面（拖曳、縮放懸浮窗） | F7 |

## 隱私與安全

- **網路**：程式沒有遙測、上傳或下載功能。設定檔中的最近曲目與背景圖，只採用路徑位於程式曲庫、圖庫資料夾內的項目；上次開啟的資料夾必須在本機磁碟上。使用網路分享、網路磁碟或導向它們的連結上的檔案時，Windows 可能會連線。
- **輸入**：不會替你按任何鍵。
- **讀鍵**：預設關閉。開啟後只用 `GetAsyncKeyState` 讀取 `Z X C V B N M ,` 和滑鼠三個鍵目前是否按下，讀鍵是全域的：其他程式在前景時也會讀取，不玩的時候請關閉。本程式的主視窗在前景時不讀取。執行期間只在記憶體中保留目前的按鍵狀態和按下次數，不保存按鍵歷史，也不寫入檔案。全域熱鍵則是透過 `RegisterHotKey` 註冊。
- **本機資料**：都放在程式資料夾內，程式不會把它傳到別處。
  - `settings.json`：語言、介面與熱鍵設定、最近播放順序、目前背景圖路徑、上次開啟的資料夾路徑
  - `Songs\`：匯入的 MIDI 複本
  - `Backgrounds\`：匯入的背景圖複本
- 程式資料夾不能寫入時，`settings.json`、`Songs` 和 `Backgrounds` 會改放在 `%LocalAppData%\DFHarmonica\`。
- 在程式內刪除曲目或背景圖，是請 Windows 把程式內的複本移到資源回收筒，不影響你的原檔。在沒有資源回收筒的磁碟上，Windows 可能直接永久刪除複本。
- **移除**：刪除程式資料夾；如果 `%LocalAppData%\DFHarmonica\` 存在，也一併刪除。這是一般的刪除，不是安全抹除。

## 已知限制

- Windows 顯示語言不是中文時預設使用英文；所有中文顯示語言（包含簡體中文）都預設使用繁體中文。
- 自動對齊依 16:9 畫面量測，只對齊主螢幕。其他比例或遊戲介面縮放可能需要手動微調。
- 讀鍵是否可用，可能受遊戲權限或反作弊影響，無法保證在所有環境都有效。
- 配樂使用 Windows 內建的 MIDI 合成器，音色與延遲取決於系統。
- 不支援 format 2 與 SMPTE 時間格式的 MIDI，也不讀取超過 16 MB 的檔案。
- 同一時間只能執行一份程式，再開一次只會顯示提示後結束。
- 和弦只保留最高音。旋律不在音符最多的聲部時，請手動切換聲部。

## 關於 AI 協作

本專案的程式碼是在 AI 的協助下完成的：由作者提出需求、測試與決定功能方向，AI 負責撰寫程式碼。如果發現問題，歡迎回報。

## 免責聲明

本專案是玩家自製的非官方工具，與《三角洲行動》及其開發、營運商沒有任何關係。使用第三方工具是否符合遊戲規範，請自行判斷並承擔風險。MIDI 歌曲的著作權屬於原權利人，請勿散布你沒有權利分享的檔案。

## 從原始碼編譯

需求：Windows、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```bash
git clone https://github.com/yakura-OWO/Delta-Force_-harmonica_GUI.git
```

```bash
cd Delta-Force_-harmonica_GUI
```

```bash
dotnet run --project DFHarmonica
```

### 產生可分享的版本

小型版本（對方需要安裝 .NET 10 桌面執行階段）：

```bash
powershell -ExecutionPolicy Bypass -File publish.ps1
```

單一 exe 版本（內含執行階段，檔案較大）：

```bash
powershell -ExecutionPolicy Bypass -File publish.ps1 -SelfContained
```

zip 會輸出到 `dist\`。腳本會從原始碼重新編譯，舊的 `dist\DFHarmonica` 不會刪除，而是改名成 `DFHarmonica.old-<時間>` 備份資料夾保留；打包前檢查輸出裡沒有設定檔、曲庫、背景圖、`.pdb`，也沒有打包那台電腦的使用者資料夾或專案路徑。這是針對這幾項的檢查，不保證輸出裡沒有任何個人資訊。**請分享 `dist\` 裡的 zip，不要直接打包 `bin\` 或 `obj\`**，那些資料夾含有你自己的設定、曲庫與本機路徑。

## 專案結構

| 路徑 | 內容 |
|---|---|
| `DFHarmonica/Core/` | MIDI 解析、鍵位對照、單音化與自動移調、播放與判定、曲庫、設定 |
| `DFHarmonica/Audio/` | 配樂與按鍵音效 |
| `DFHarmonica/Interop/` | Win32 呼叫、全域熱鍵、唯讀按鍵輪詢 |
| `DFHarmonica/Overlay/` | 透明懸浮窗、遊戲面板對齊、瀑布繪製 |
| `DFHarmonica/Theme/` | 深淺色模式、配色主題、控制項樣式 |
| `samples/test_twinkle.mid` | 測試用 MIDI |

## 授權

本專案以 [MIT 授權](LICENSE)釋出。使用的第三方元件請見 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
