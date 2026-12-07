# RimLLM Framework —— 架構、安全性與測試

[← 回到 README](../README_zh.md) · [English](ARCHITECTURE.md)

## 🛠️ 架構設計

### 1. 統一介面與調度核心（`IChatClient` / `IEmbeddingGenerator` 與 `RimLLMProvider`）

```mermaid
graph TD
    classDef client fill:#e0f2fe,stroke:#0284c7,stroke-width:2px;
    classDef guard fill:#fef3c7,stroke:#d97706,stroke-width:2px;
    classDef core fill:#dcfce7,stroke:#16a34a,stroke-width:2px;
    classDef provider fill:#f3e8ff,stroke:#9333ea,stroke-width:2px;

    Caller["使用端 Mod (呼叫 IChatClient / Embedding / Decision)"]:::client

    subgraph Pipeline["DelegatingChatClient 中介管線層"]
        Normalizer["思考強度正規化 (ReasoningEffort)"]:::guard
        RateLimit["防濫用節流 (Anti-Abuse Throttle)"]:::guard
        BudgetGuard["預算防護守衛 (HardBlock Token Ledger)"]:::guard
        PriorityQueue["優先權與併發佇列 (MaxConcurrentRequests)"]:::guard
    end

    subgraph Dispatch["調度與備援核心"]
        Failover["FailoverChatClient (備援輪替核心)"]:::core
        Ledger[("共用 Token 帳本<br/>(原子保留與結算)")]:::core
        RouterEngine["路由策略 (Priority / Latency / RoundRobin / Cost)"]:::core
    end

    subgraph ThreeServices["三大模型服務與適配器"]
        LLMAdapter["語言模型適配器 (OpenAI SDK / Gemini)"]:::provider
        EmbeddingService["嵌入模型服務 (批次合流)"]:::provider
        DecisionService["決策模型服務 (System One / Gemini)"]:::provider
    end

    Caller --> Normalizer
    Normalizer --> RateLimit
    RateLimit --> BudgetGuard
    BudgetGuard --> PriorityQueue
    PriorityQueue --> Failover

    BudgetGuard -.-> Ledger
    Failover --> RouterEngine
    RouterEngine --> LLMAdapter
    RouterEngine --> EmbeddingService
    RouterEngine --> DecisionService
```

* 框架對外暴露標準的 Microsoft.Extensions.AI 介面。呼叫端只面對 `IChatClient` 或 `IEmbeddingGenerator`，完全不需要知道實際由哪個供應商或模型處理 —— 調度與 Fallback 輪替由 `RimLLMManager` 負責。
* `CreateChatClient` 回傳的是一疊 MEAI `DelegatingChatClient` 中介層——思考強度正規化、防濫用節流、預算保護、優先權佇列——最內層是沿 Fallback 鏈路由的 `FailoverChatClient`。每一層都是 `internal`。使用端會碰到的框架專屬型別只有 `RimLLMProvider`、`RimLLMDecisionClient`、`DecisionAvailability`、`RimLLMChatOptions`、`RimLLMException` 與 `LLMError`，其餘跨越邊界的全是 MEAI 型別。
* `modId` 是純標籤，不是憑證。它是每個 Mod 防濫用節流與遙測歸屬的鍵，不需要任何註冊呼叫。
* 對話、Embedding 與決策門面共用同一份 token 帳本。HardBlock 會以原子方式替進行中的邏輯請求保留 token 估算，並跨越 Fallback 嘗試維持保留；各次嘗試回報時結算實際用量，取消或失敗則釋放剩餘估算。因此並行請求不會同時認領同一份剩餘額度，但單筆實際用量仍可能超過估算，這不是精準消費上限。對話訊息在守衛入口只物化一次，判斷工具續輪時不會先耗盡只能列舉一次的序列。
* 決策呼叫由 `RimLLMDecisionService`（TypeSafeAI SDK，TypeSafe 的 System One wire format）執行，外層是 `RimLLMDecisionClient` 門面。門面會記錄呼叫者、套用防濫用節流與預算守衛，並把供應商回報的輸入／輸出 token 記進同一份帳本；歸屬資訊取自請求開始時的快照，請求途中切換啟用供應商不會把 token 記錯供應商。所有失敗都經共用的 `LLMErrorMapper` 收斂成含 `LLMError` 代碼的 `RimLLMException`。Client 會自動在 base address 後接上 `/v1/systemone`，因此端點填 origin；設定頁依供應商保存模型、端點與金鑰，連線測試會送出真正的一題決策，未啟用的供應商——以及 `https://` 端點缺金鑰——都會在送出前就被拒絕。
* Mod 也能對「不是啟用中那一家的供應商」做決策。`RimLLMDecisionService.ResolveConnection(providerId, modelOverride)` 是解析決策連線的唯一入口：端點、金鑰與模型都取自該供應商自己的設定（經由 `IRimLLMSettings` 的逐供應商存取方法），並在送出前拒絕未啟用的供應商、不存在的供應商 id 與缺金鑰。`EvaluateWithProviderDetailedAsync` 與 `FetchDecisionModelsAsync` 都走這條路，因此「我正在跟誰對話」只在一處決定。`RimLLMDecisionService.GetAvailability()` 把同樣的值組成 `DecisionAvailability` DTO，供唯讀的「玩家有沒有設定？」檢查使用——只回報有沒有金鑰，絕不回報金鑰本身——再由 manager 轉發成 `RimLLMProvider.GetDecisionAvailability()`。`IRimLLMSettings` 上的逐供應商存取方法帶有預設介面實作，因此依舊版編譯、自行實作該介面的外部 Mod 仍能載入，不會撞上 `TypeLoadException`；這些預設實作只回答啟用中供應商，其他供應商一律回空字串——把啟用中供應商的金鑰借給別家，等於把金鑰送到錯誤的主機、用量記到錯誤的帳上。
* Embedding 與決策服務共用一小段備援規則（`ServiceProviderFailover`）：候選是啟用中的供應商，加上玩家設定的備援鏈（設定中的 `EmbeddingFallbackChain` / `DecisionFallbackChain`；介面 `IRimLLMSettings` 提供空清單的預設實作，外部實作者不必改動就能編譯）。`RimLLMEmbeddingService` 失敗時整次呼叫交給下一家；`RimLLMDecisionService.EvaluateDetailedAsync` 同樣處理，而明確指定供應商的 `EvaluateWithProviderDetailedAsync` 不會換家。測試：`ServiceFailoverTests`。
* 自架的決策服務講的是明文 HTTP。TypeSafeAI SDK 直接接受 `http://` 的 base URL，所以 `DecisionEndpointRouting.GetBaseUrl` 把玩家設定的端點原樣交給 SDK（只檢查 scheme 是 `http` 或 `https`），不做任何傳輸層改寫，也不需要代理、隧道或憑證。SDK 以這個 base URL 組出 `/v1/systemone` 與 `/v1/models`。明文端點也代表金鑰可以省略：SDK 直接拒絕空金鑰，因此框架改送佔位值；`https://` 端點缺金鑰時仍以 `InvalidKey` 失敗。兩條規則都依玩家設定的端點推導，而不是看供應商的身分，所以把遠端供應商指到本機服務同樣能運作，不必特別開例外。
* Google Gemini Decision 不講 System One，但問題型別與答案形狀和 Jev 相同，因此多掛一個 `DelegatingHandler` 就能沿用同一個 `JevClient`。`GeminiDecisionsAdapterHandler` 只在端點主機是 `generativelanguage.googleapis.com` 時才會掛上：把 `POST /v1/systemone` 改寫為 `/v1beta/decisions`、`GET /v1/models` 改寫為 `/v1beta/models`，把金鑰從 `Authorization: Bearer` 移到 `x-goog-api-key`，轉換請求內容（`state` → `input`、noul criteria 欄位名稱、choice 的空描述），並在回應補上 SDK 必填的 `model` 與 `input_tokens`／`output_tokens`。錯誤回應原樣放行，`LLMError` 仍由 SDK 的 `JevHttpException` 與共用的 `LLMErrorMapper` 決定。轉換留在傳輸層，公開的決策 API、型別化的 `JevResult` 與用量帳本都不必知道供應商的差異。

### 2. Unity 主執行緒派送器（`RimLLMDispatcher`）

```mermaid
sequenceDiagram
    autonumber
    participant Worker as 背景執行緒池 (Async Task)
    participant Queue as RimLLMDispatcher (ConcurrentQueue)
    participant Unity as Unity 主執行緒 (每幀 Update)
    participant Game as RimWorld 遊戲世界 (Pawn / Map / UI)

    Worker->>Worker: 收到模型呼叫工具 (Tool Calling)
    Worker->>Queue: Enqueue(工具委派 Action, TaskCompletionSource)
    Note over Worker: await 等待主執行緒執行完成...
    loop Unity 渲染主循環
        Unity->>Queue: Update() 輪詢出列
        Queue-->>Unity: 取得委派任務
        Unity->>Game: 安全讀寫遊戲世界 (Find.CurrentMap / Pawn)
        Game-->>Unity: 傳回遊戲資料
        Unity->>Worker: SetResult() 喚醒背景工作
    end
    Worker->>Worker: 攜帶工具執行結果繼續向 AI 請求
```

* 網路請求在背景執行緒池上非同步執行，但多數 Unity API 與 RimWorld 邏輯並非執行緒安全 —— 從背景執行緒呼叫會造成崩潰或 TPS 掉幀。
* `RimLLMDispatcher` 是 MonoBehaviour 單例，以 `ConcurrentQueue` 收集背景執行緒的回呼，並在 Unity 每幀的 `Update` 中派送回主執行緒。
* 請求日誌快照與遙測 dirty 狀態會在記帳器鎖內更新，再排程背景單寫者。因此持久化不依賴有界 Unity 回呼佇列在關閉前排空；遙測 JSON 序列化本身不使用 Scribe。
* 排隊中的工具會在叫用前檢查取消，等待端可在工具尚未出列時取消等待；工具開始後則由工具本身配合取消。對話測試回呼攜帶請求世代，並在執行回呼時檢查；停止或清空會先使舊更新失效，避免歷史索引被新請求重用後遭到覆寫。

### 3. 串流橋接（`Channel<T>`）

```mermaid
flowchart LR
    Provider["AI 提供商<br/>(網路串流輸出)"] -->|HTTP Chunk| Callback["Executor 回呼<br/>onUpdateReceived"]
    Callback -->|await WriteAsync| Channel["有界 Channel&lt;ChatResponseUpdate&gt;<br/>(固定容量: 64)"]
    Channel -->|ReadAllAsync| Consumer["呼叫端迴圈<br/>await foreach"]
    
    subgraph Backpressure["自然背壓機制 (Backpressure)"]
        Channel -.->|隊列滿 64 筆時阻擋寫入| Callback
        Callback -.->|暫緩網路讀取| Provider
    end
```

* Executor 的串流 API 是回呼形式（`Func<ChatResponseUpdate, Task> onUpdateReceived`），而 MEAI 要的是 `IAsyncEnumerable<ChatResponseUpdate>`。兩者之間以**有界**的 `System.Threading.Channels.Channel<T>`（64 筆 update）橋接，生產端 await `WriteAsync`，因此消費端慢時會把背壓回推到網路讀取，而不是把整段串流緩衝在記憶體。消費端是 `ChannelReader.ReadAllAsync()`。
* update 以**原樣**穿過這座橋——你列舉到的就是供應商產生的那個物件，只有 `ModelId` 被改寫。框架不再自行合成一個收尾 update，因此 `UsageContent`、`FinishReason` 與 `ResponseId` 只在供應商真的送出時才存在。
* `IAsyncEnumerable` 與 `ValueTask` 直接使用 .NET 10 的標準型別，不再使用 BCL 相容套件或 extern alias。
* 一層薄包裝會解開 `ChannelClosedException`，讓生產端的失敗以原始的 `RimLLMException` 呈現給呼叫端。
* Executor 的 fallback token 估算逐塊累加成計數，不暫存串流文字，異常大的串流不會讓記憶體無限成長。
* 串流已有輸出或回報用量時，正常與異常結束都只結算一次。取消、閒置逾時及斷線會保留原本錯誤語意，同時保留已觀察到的消耗；尚未輸出或回報用量就失敗的串流，不會捏造一筆成功用量。直接使用內建 OpenAI 相容 adapter 的串流也會記帳；由 executor 管理的串流仍交給 executor 結算，避免重複。

### 4. 統一的 HTTP 錯誤對照（`LLMErrorMapper`）

```mermaid
flowchart TD
    Error["HTTP 異常 / 錯誤回應"] --> Mapper["LLMErrorMapper"]
    
    Mapper --> Check401{"401 Unauthorized?"}
    Check401 -- 是 --> InvalidKey["LLMError.InvalidKey<br/>(不重試，立即報錯)"]
    
    Check401 -- 否 --> Check402{"402 Payment Required<br/>或 insufficient_quota?"}
    Check402 -- 是 --> QuotaExceeded["LLMError.QuotaExceeded<br/>(餘額不足，立即切換下一候選)"]
    
    Check402 -- 否 --> Check429{"429 Too Many Requests?"}
    Check429 -- 是 --> Backoff["解析 Retry-After 標頭<br/>指數退避 (2ⁿ × Delay ±20% 抖動)"]
    Backoff --> RetryCandidate{"重試次數未超限?"}
    RetryCandidate -- 是 --> RetryNow["原模型重試"]
    RetryCandidate -- 否 --> SwitchNext["熔斷冷卻，切換下一候選"]
    
    Check429 -- 否 --> Check5xx{"5xx Server Error / 逾時?"}
    Check5xx -- 是 --> SwitchNext
```

* HTTP 狀態碼轉換為 `LLMError` 的規則集中在 `LLMErrorMapper` 一處，由官方 SDK 路徑（`ClientResultException`）與 embedding 服務共用。
* `Retry-After` 的解析也在其中，基於 `RetryConditionHeaderValue`，因此延遲秒數與 HTTP 日期兩種格式在各處行為一致。
* 內建 OpenAI 相容 adapter 轉換 SDK 例外時會保留回應的 `Retry-After` 標頭，讓 Fallback 策略遵守伺服器要求的等待時間。
* 這使得「哪些狀態碼可重試」與「哪些代表 Schema 遭拒應降級」在各處行為完全相同。第三方自訂供應商也能引用同一份對照。

### 5. 容錯的結構化輸出（structured output 與 JSON repair）

```mermaid
flowchart TD
    Type["C# 輸出型別 (T)"] --> Exporter["System.Text.Json<br/>JsonSchemaExporter"]
    Exporter --> Normalizer["RimLLMSchemaBuilder 正規化<br/>• $ref 展開為內嵌<br/>• 巢狀上限 5 層<br/>• 所有欄位設為 required<br/>• 選填以 ['type','null'] 聯集表示"]
    Normalizer --> Request["發送給提供商 (Strict Mode)"]
    
    Request --> Response["取得模型輸出內容"]
    Response --> Validate{"符合 JSON 格式?"}
    Validate -- 是 --> Deserialize["System.Text.Json 反序列化為 T"]
    Validate -- 否 --> Repair["RepairJson 自動修復<br/>• 移除 markdown 圍籬 (```json)<br/>• 補齊未閉合括號<br/>• 去除尾隨逗號<br/>• 保護字串內符號與 think 標籤"]
    Repair --> Deserialize
    Deserialize --> Result["回傳強型別物件 T"]
```

* 開發者經常需要模型回傳特定的 JSON 結構。
* 內建供應商優先使用官方 SDK 的原生結構化輸出，經 `IChatClient` 的 JSON Schema response format 送出（Gemini 經其 OpenAI 相容端點同樣適用）。框架依序列化契約產生的 Schema 形狀檢查 JSON 必填成員是否存在與可空性，包含字典的值，不以反序列化後的 CLR 預設值推斷完整性；忽略或未參與契約的成員不視為必要輸出。
* schema 本身只有一種 OpenAI 相容方言 —— 所有成員都列入 `required`，選填性以 `["integer","null"]` 聯集表達。詳見[架構設計 §6](#6-官方-sdk-與供應商職責)。
* `RepairJson` 回退機制僅在供應商不支援原生 Schema、服務拒絕 Schema，或模型仍回傳格式錯誤內容時啟用。它處理 Markdown 圍籬（如 ` ```json `）、未閉合括號、尾隨逗號與 JSON 區塊擷取。修復時區分 JSON 語法與引號內的字串，保留字串中的逗號、括號及 `<think>…</think>` 原文。

### 6. 官方 SDK 與供應商職責

* **所有供應商共用一套 SDK。** 內建供應商全都走 `OpenAI` SDK `2.15.0` 與 Microsoft.Extensions.AI `10.11.0`（Abstractions 與 OpenAI 轉接層 `11.0.1`）的 `IChatClient`，沒有直接打 HTTP 的對話路徑，也沒有第二套 SDK。OpenAI、Grok、OpenRouter 走 Responses API（不存回應，`store=false`），端點或模型不支援時退回 Chat Completions；其餘供應商走 Chat Completions。Gemini 走 Google 官方的 OpenAI 相容端點。共用層只依賴 `IChatClient`、`LLMProviderCapabilities` 與 `ILLMProvider`。
* **僅支援 RimWorld 1.7／.NET 10。** 三個專案統一使用 `net10.0`，SDK 與 MEAI 透過正常 NuGet 資產選擇載入。
* **MEAI.Abstractions 使用 .NET 10 資產。** 不再強制 netstandard 資產或隨包附帶舊 BCL；`ShippedAssembliesTargetNet10` 驗證正式產物。
* **結構化輸出的 schema** 由 `System.Text.Json` 的 `JsonSchemaExporter` 產生，再由 `RimLLMSchemaBuilder` 正規化成每家供應商都接受的子集：`$ref` 展開成內嵌（循環在 CLR 型別層級截斷）、巢狀最多 5 層（OpenAI strict 模式的上限；總共 100 個屬性的上限尚未檢查）、所有成員都列入 `required`，選填性以 `["type","null"]` 聯集表達，並保留 `[Description]`。Nullable 值型別作為集合元素或字典值時，也會保留相同的可空聯集。
* **結構化輸出型別的規則**：schema 產生與反序列化共用同一份 System.Text.Json 契約，因此不要在這些型別上掛自訂 `JsonConverter`。從 Newtonsoft 遷移的 Mod 必須把 `[JsonProperty("x")]` 改成 `[JsonPropertyName("x")]`，並改用 System.Text.Json 的 `[JsonIgnore]`；舊屬性會被無聲忽略。

#### 自製元件與 SDK 的分工

下列元件都是刻意保留的設計，並非重複實作 SDK。新增或移除自製元件時一併更新此表。

| 自製元件 | 建構在哪個 SDK 功能上 | 為什麼需要自製部分 |
| --- | --- | --- |
| `RimLLMFailoverChatClient` | MEAI `FailoverChatClient` | 基底類別負責呼叫、串流承諾與嘗試上限，本類別只決定下一個候選，並記錄健康帳本與用量 |
| `RimLLMGuardChatClient` | MEAI `DelegatingChatClient` | 防濫用節流與每日預算，SDK 無對應功能 |
| `RimLLMRequestQueueChatClient` | MEAI `DelegatingChatClient` | 優先權佇列與並行限流，SDK 無對應功能 |
| `RimLLMOptionsNormalizingChatClient` | MEAI `DelegatingChatClient` | 套用玩家設定的預設思考強度 |
| `OpenAIProvider.CreateOpenAiChatClient` | OpenAI `ChatClient`、`AsIChatClient()` | 唯一的 `ChatClient` 建立點：重試交給備援層（`RetryPolicy` 為 0），網路逾時放寬到 180 秒 |
| `RimLLMSchemaBuilder` | BCL `JsonSchemaExporter` | 刻意不用 MEAI `AIJsonUtilities.CreateJsonSchema`，要正規化成各供應商都接受的 schema 子集 |
| 思考強度方言（`ApplyReasoningPatch`） | OpenAI SDK `Patch` | MEAI 的 `Reasoning` 只會序列化成 OpenAI 的 `reasoning_effort`，表達不了其他家的方言 |
| `LLMErrorMapper.FromClientResultException` | System.ClientModel `ClientResultException` | 把 SDK 例外對照成框架的錯誤分類，所有 SDK 錯誤只在這裡轉換 |

評估過、決定**不**改用的 SDK 功能：

* **MEAI `LoggingChatClient`**：`RimLLMLog` 記的是框架內部事件（換候選、重試延遲、工具剝除、節流），從 IChatClient 外層看不到；完整提示詞日誌也違背預設關閉詳細日誌的決定。
* **`DistributedCachingChatClient`**：對話回應刻意不快取。

直接使用 `HttpClient` 的地方，由 `BannedSymbols.txt`（RS0030）把關，每處都以 `// SDK 豁免：` 註明理由。

---

## 🔐 安全性說明

```mermaid
graph LR
    subgraph Storage["1. 本地儲存層"]
        DPAPI["OS 憑證保護金鑰<br/>(Windows DPAPI / Keychain / Secret Service)"]
        AES["AES-256 對稱加密<br/>(只接受 v3: 密文)"]
    end

    subgraph Transit["2. 傳輸與網路層"]
        Header["HTTP Authorization Header<br/>(絕不透過 URL 查詢參數外洩)"]
        Sanitize["日誌脫敏 (SanitizeForLog)<br/>(遮蔽金鑰與敏感 JSON 屬性)"]
    end

    subgraph UI["3. 玩家介面層"]
        Mask["金鑰輸入框動態遮罩<br/>(防截圖 / 直播串流外洩)"]
    end

    subgraph Guard["4. 預算與防濫用層"]
        Ledger["原子 Token 帳本<br/>(在途請求預留與結算)"]
        Throttle["防濫用冷卻煞車<br/>(防第三方 Mod 無限死迴圈)"]
    end

    Storage --> Transit
    Transit --> UI
    UI --> Guard
```

為避免誤解，以下誠實說明每項安全機制實際防護的範圍：

* **API 金鑰加密使用 OS 每使用者保護金鑰。** 新資料使用 AES-256 與隨機儲存金鑰，該金鑰由目前使用者的 OS 保護機制包裝。僅支援 `v3:` 密文，不再保留固定種子或裝置衍生的舊格式解密路徑。這能防止其他使用者或其他機器直接解密複製的設定，但**無法**防禦以相同使用者身分或在同一 RimWorld 行程內執行的程式碼（包含其他 Mod），因為框架必須使用金鑰才能提供請求服務。
* **`modId` 是歸屬標籤，不是身份驗證。** 每 Mod 節流仍用來維持合作型 Mod 之間的公平性；另外加上「每 Mod 視窗上限十倍」的共享安全上限，每個實際供應商呼叫（包含工具迴圈續輪）都會計入，避免輪換標籤建立無限供應商請求。同一個 RimWorld 行程內的 Mod 仍沒有隔離，請勿把 SDK 當成惡意 Mod 沙盒。
* **金鑰不會進入請求 URL。** 所有供應商都以 HTTP Header 傳遞金鑰。診斷預覽經過 `SanitizeForLog` 並限制長度，涵蓋已知金鑰前綴，以及 Header、URL 和帶引號 JSON 欄位中的金鑰／授權賦值；這是文字遮罩，不能保證辨識第三方文字裡所有任意形式的秘密。診斷匯出中的裝置識別碼也會遮罩。
* **重新整理模型清單時也會連到 models.dev。** 除了供應商本身，重新整理時還會下載公開的 `https://models.dev/api.json` 來補齊上下文上限。這是一般的 GET 請求，不帶 API 金鑰或任何玩家資料；下載失敗時重新整理照常成功，只記一筆警告。
* **供應商輸出視為不受信任的 UI 輸入。** ChatTest 只保留框架自行產生的灰色思考色彩標籤；供應商回應中的 raw HTML 標籤會以文字顯示，再交給 Markdown/Unity IMGUI。

---

儲存保護依平台選擇：Windows 以目前使用者的 DPAPI 包裝隨機 256-bit 金鑰；macOS 經 Security.framework 的 SecItem API 存入 generic-password 項目；Linux 經 libsecret 使用工作階段 Secret Service。macOS／Linux 的 `RimLLM_EncryptionKey.dat` 只保存隨機 `keyring:` 項目識別碼，不包含儲存金鑰。相同使用者的鑰匙圈內移動引用檔仍可讀取；只將設定複製給其他使用者或機器，不會一併取得秘密。

Linux 需要 `libsecret-1.so.0`、工作階段 D-Bus 與已解鎖的 Secret Service 提供者，例如 GNOME Keyring 或相容的 KWallet 設定；若遊戲受沙箱限制，必須允許存取該服務。libsecret 操作超過十秒會取消。macOS 需要可用的登入鑰匙圈，並允許 RimWorld 存取對應項目。服務缺席、鎖定或拒絕存取時會明確失敗，不退回明文金鑰檔。

每個設定目錄的獨占鎖負責協調多個程序；新的 DPAPI 資料或鑰匙圈引用經過 flush 的暫存檔與原子重新命名後才發佈。已存在的引用若找不到秘密，會拒絕讀取，不會偷偷重建成不同金鑰。備份加密設定時，必須保留引用檔及其 OS 保護的秘密。`SecureKeyStoreTests` 涵蓋僅含引用的檔案、重新載入、損毀、服務不可用、秘密遺失及並行建立；另以 Linux 整合程式驗證真正的 libsecret／D-Bus／GNOME Keyring 工作階段與兩個程序。macOS 原生呼叫仍需在實機驗證。

僅支援 `v3:` 密文。無版本前綴／v1／v2 格式、硬體 salt 注入、固定種子與遷移 helper 均已移除，舊的 CustomSalt 與 InitializeKeyAndIv API 也已刪除。未知前綴會在存取金鑰儲存前回傳 `null`；遙測歷史解密失敗時會嘗試從 `.bak` 復原，兩份資料都無法解密時則保留密文與備份，以便之後恢復。這些保護不能隔離以相同 OS 使用者身分或在 RimWorld 行程內執行的程式碼。

## 🧪 單元測試與驗證

專案在 `Source/RimLLM Framework.Tests`（與主專案並列的獨立專案）附有完整的單元測試套件，涵蓋 AES 加解密、模型 Fallback、JSON Schema 產生（正規化）與修復、HTTP 錯誤對照、`Retry-After` 解析、`ChatOptions` 複製、串流重試、預算控制、決策供應商清單不變量（識別碼唯一、端點為合法 origin、遠端供應商一律 HTTPS、明文 HTTP 只限迴圈位址、必要供應商與 fallback 行為），以及決策錯誤映射（以反射重建每一種 Jev SDK 例外型別，驗證都收斂成正確 `LLMError` 的 `RimLLMException`，並覆蓋未啟用供應商與缺金鑰的前置拒絕）。

決策供應商選用另有專屬測試（`DecisionProviderSelectionTests`）。它透過一個內部接縫把 `HttpMessageHandler` 工廠換成假的處理器，因此能驗證實際使用的是哪一家的端點與金鑰、用量記到誰帳上，以及缺金鑰、供應商 id 不存在、未啟用供應商與每日預算超限是否都在請求送出前就被拒絕；同時驗證 `GetDecisionAvailability` 不會外洩金鑰、指定供應商做完決策後玩家設定完全未變，以及依舊版介面編譯（未覆寫新的逐供應商存取方法）的設定實作者無法借用啟用中供應商的金鑰去呼叫別家供應商。

本機架設另有第二組測試（`DecisionLocalEndpointTests`）。它使用同一個接縫：測試驗證明文端點送上線時是 `http://host:port/v1/systemone`、明文端點沒有金鑰時會送出佔位值而不是失敗、`https://` 端點仍走 HTTPS 且缺金鑰時仍以 `InvalidKey` 拒絕，以及 base URL 在預設埠、IPv6 位址與區網主機下都保持完整。

Gemini Decision 另有專屬測試（`GeminiDecisionTests`），走同一個接縫，假端點依 Google Decisions API 文件的格式回應。測試驗證請求送到 `/v1beta/decisions`、帶 `x-goog-api-key` 且沒有 `Authorization` 標頭；內容使用 `input`、`true_description`／`false_description`、choice 空描述，JSON state 以文字送出；Gemini 的答案與 `total_*` usage 能解析成型別化的 `JevResult`；模型清單只保留決策模型；401 仍對應 `InvalidKey`；貼上的 `/v1beta` 路徑會縮回 origin。另外也固定金鑰規則：Gemini 決策金鑰留空時送出對話的 Gemini 金鑰並回報 `HasKey`、明確填寫的決策金鑰優先，其他決策供應商不沿用對話金鑰。

審查回歸測試另涵蓋 Embedding 超額阻擋與呼叫端取消、部分串流結算、較長的 `Retry-After`、能力查詢不影響 RoundRobin 輪替、一次性訊息序列、工具排隊取消、過期聊天回呼、帶引號的日誌秘密、JSON 必填成員、字典值及 Nullable 集合 Schema。HTTP 行為以假傳輸測試，不需呼叫付費供應商。

### 建置與執行環境

使用 .NET 10 SDK。`global.json` 選擇相容的 10.0 SDK，`Source/Directory.Build.props` 統一三個專案的 `net10.0` 與 C# 14 設定。RimWorld 1.7 API 參考組件改由 `Krafs.Rimworld.Ref` NuGet 套件（版本 `1.7.5013-unstable`）提供，因此 Mod 可在無本機遊戲安裝的情況下建置；Harmony 3.0 與測試執行期所需遊戲 DLL 仍取自本機遊戲／工作坊。遊戲組件不隨框架散布。

預設路徑適用於放在 `RimWorld/Mods` 裡的工作樹。其他位置請設定 `-p:RimWorldDir="<遊戲根目錄>"` 或 `RIMWORLD_DIR`。Harmony 預設取自工作坊 2009463077 的 `1.7/Assemblies/0Harmony.dll`；可覆寫 `HarmonyDll`，或 `WorkshopDir`／`WORKSHOP_DIR`。參考組件缺少時，建置會提供明確錯誤。

```powershell
dotnet build "Source/RimLLM Framework.slnx"
dotnet test "Source/RimLLM Framework.Tests/RimLLM Framework.Tests.csproj"
dotnet build "Source/RimLLM Framework/RimLLM Framework.csproj" -c Release
dotnet build "Source/RimLLM Framework.InGameTests/RimLLM Framework.InGameTests.csproj"
```

只有 Release 會寫入玩家使用的 `Assemblies/`；Debug 與 NUnit 建置輸出至專案的 `bin/`。NUnit 會驗證出貨組件使用 .NET 10 資產，且不含舊 polyfill。System.Text.Json、非同步串流、ValueTask 與 Channels 等 BCL 由遊戲提供。SDK 套件改由 NuGet 正常選擇相容資產；未提供 `net10.0` 資產的套件可使用相容的較早 .NET 資產。

### C# 撰寫慣例

原始碼採用 C# 14 支援的穩定寫法：檔案範圍 namespace、目標型別建構、精確型別匹配的集合運算式、using 宣告與模式比對，並由 .editorconfig 保存慣例，供後續開發沿用。既有公開 SDK 簽章與序列化資料形狀維持相容；可取消的 Dispatcher 以新增多載提供，保留原簽章。串流佇列中介層使用帶 EnumeratorCancellation 的 async iterator 與 await foreach，由編譯器管理取消 token 合併及列舉器釋放；並行名額橫跨整段列舉，包含兩次 update 間的等待。QueuedStreamingTests 驗證延遲啟動、yield 期間持有名額、提早停止後釋放資源，以及方法與列舉端 token 不同時任一端均可取消。這些修改用於改善維護性，未量測前不宣稱效能提升。

### 遊戲內整合測試（SmashPhil DevTools）

`Source/RimLLM Framework.InGameTests` 是開發用伴隨模組，不在方案內，也不隨正式版出貨。非靜態的 `MainMenu` fixtures 驗證啟動設定／Manager 接線、Dispatcher pump、出貨 DLL 的型別載入與 Debug 動作反射、已安裝模組的相容攔截、原生工具／Schema 建立，以及語系注入。獨立單元測試維持使用 NUnit。

DevTools 嵌入伴隨模組，`DevTools.dll` 與 `RimLLM Framework.InGameTests.dll` 都從其 `Mod/Assemblies/` 載入。相依只有 Core、Harmony 與 RimLLM Framework；沒有獨立的 DevTools packageId，也不需要 Laboratory。SDK 參考與 MIT 授權放在 `Source/Libs/DevTools`；可用 `DevToolsDll` 指定其他相容的本機組建。

先儲存進度並關閉 RimWorld，再使用 PowerShell 7 執行：

```powershell
pwsh -File "Source/RimLLM Framework.InGameTests/launch-tests.ps1"
pwsh -File "Source/RimLLM Framework.InGameTests/launch-tests.ps1" -Where "class == StartupTests"
```

啟動器會建置 Release 與測試 DLL、在 `Mods/` 建立開發用 junction，再使用新的 `TestResults/devtools/<時間戳>/Config/ModsConfig.xml` 與 `-savedatafolder` 啟動遊戲，保留玩家設定與存檔。執行鎖避免多次啟動器共用伴隨模組的日誌設定。`-AdditionalMods` 可加入相容目標的 packageId，但目標必須支援 1.7，且要一併加入它自己的相依。`-SkipBuild` 僅適用於已重新建置的組件。

底層參數是 `--pid GreenMushroom.RimLLMFramework.InGameTests --test --where "namespace == RimLLM_Framework.InGameTests" --exit`。執行資料夾內包含 `Test.log`、`test-report.md`、`stdout.log` 與 `stderr.log`；DevTools 日誌位置由伴隨模組自動產生的 `Configs/UnitTestConfig.xml` 明確指定。其他啟動診斷見 Player.log。啟動器要求有案例結果，且本輪含 `Test runner finished. Result: Passed`，不能只以退出碼 0 判定通過。逾時、中斷與零案例執行都不算驗證成功。

沒有啟用任何相容目標時，兩個相容案例標記為 **Skipped**。部分缺席的目標／方法與未載入語言會記錄為 `[RimLLM.InGameTests] skipped:` 前置條件，不算額外執行案例；需要另以對應模組／語言組合驗證。玩家發行包不得包含測試伴隨模組、DevTools DLL 或自動產生的開發設定。
