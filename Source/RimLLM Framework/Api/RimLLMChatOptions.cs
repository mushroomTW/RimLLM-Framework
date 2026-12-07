using System;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.AI;

namespace RimLLM_Framework;

/// <summary>
/// RimLLM 框架專屬選項（繼承 MEAI ChatOptions）。
/// 純 MEAI 使用者不需知道此型別；不設定時全部使用框架預設值。
///
/// 本類別的每個屬性都只是 <see cref="ChatOptions.AdditionalProperties"/> 的糖衣讀寫，
/// 自身不持有任何欄位。框架內部一律透過 AdditionalProperties 取值，因此
/// 呼叫端用 <see cref="RimLLMChatOptions"/> 或直接對純 ChatOptions 塞鍵，效果完全相同。
/// </summary>
public class RimLLMChatOptions : ChatOptions
{
    internal const string DisableReasoningKey = "rimllm_disable_reasoning";
    internal const string PriorityKey = "rimllm_priority";
    internal const string MinFallbackLevelKey = "rimllm_min_fallback_level";
    internal const string CachedContextKey = "rimllm_cached_context";

    /// <summary>
    /// 結構化輸出的目標型別。由 RimLLMClientExtensions 標註，路由層據此依供應商方言產生原生 schema。
    /// </summary>
    internal const string ResponseTypeKey = "rimllm_response_type";

    /// <summary>請求優先權。數值越高，在全域請求佇列中越先執行。</summary>
    public int Priority
    {
        get => GetPriority(this);
        set => WriteAdditional(PriorityKey, value);
    }

    /// <summary>最低相容模型等級（High/Medium/Low 或 3/2/1），供 Fallback 決定降級下限。</summary>
    public string? MinFallbackLevel
    {
        get => GetMinFallbackLevel(this);
        set => WriteAdditional(MinFallbackLevelKey, value);
    }

    /// <summary>可重複使用的大型穩定上下文（如世界觀規則、輸出 Schema）。會併入系統訊息，讓具備服務端 prompt caching 的供應商能重複利用相同前綴。</summary>
    public string? CachedContext
    {
        get => GetCachedContext(this);
        set => WriteAdditional(CachedContextKey, value);
    }

    internal const string StrictModelKey = "rimllm_strict_model";

    /// <summary>
    /// 嚴格釘選 <see cref="ChatOptions.ModelId"/>：指定的模型失敗時直接擲出錯誤，不改走備援鏈的其餘候選。
    /// 預設為 false，指定模型只是排到鏈首。只在指定了具體模型（非 <see cref="FallbackModelId"/>）時有意義；
    /// 該模型不可用（供應商停用、無金鑰、低於最低等級）時擲出 <see cref="LLMError.ModelNotFound"/>；
    /// 未指定具體模型（空值或 <see cref="FallbackModelId"/>）卻開啟此選項同樣擲出，不會靜默走備援鏈。
    /// 用於連線測試這類「選定哪個就只測哪個」的場景，一般呼叫端不應開啟，否則失去備援。
    /// </summary>
    public bool StrictModel
    {
        get => GetStrictModel(this);
        set => WriteAdditional(StrictModelKey, value);
    }

    internal static bool GetStrictModel(ChatOptions? options) =>
        ReadAdditional(options, StrictModelKey, fallback: false);

    /// <summary>關閉思考（對應舊 LLMReasoningEffort.None；Auto 以不設定 Reasoning 表達）。</summary>
    public bool DisableReasoning
    {
        get => GetDisableReasoning(this);
        set => WriteAdditional(DisableReasoningKey, value);
    }

    internal const string ReasoningContextKey = "rimllm_reasoning_context";

    /// <summary>跨回合保留多少推理內容；null 代表不送，由服務端決定。</summary>
    public RimLLMReasoningContext? ReasoningContext
    {
        get => GetReasoningContext(this);
        set => WriteAdditional(ReasoningContextKey, value);
    }

    internal static RimLLMReasoningContext? GetReasoningContext(ChatOptions? options) =>
        ReadAdditional<RimLLMReasoningContext?>(options, ReasoningContextKey, fallback: null);

    /// <summary>
    /// 備援鏈的模型別名。呼叫端把 <see cref="ChatOptions.ModelId"/> 設為此值（大小寫不限），
    /// 等同不指定模型：走玩家設定的整條備援鏈，不釘選任何候選。
    /// 對外而言備援鏈就是一個叫 fallback 的模型；回應的 ModelId 仍是實際回答者的
    /// "Provider:Model"，可據此得知最後是誰回答的。
    /// </summary>
    public const string FallbackModelId = "fallback";

    /// <summary>是否為備援鏈別名（大小寫不限）。路由層據此跳過釘選，直接走整條鏈。</summary>
    public static bool IsFallbackModelId([AllowNull] string modelId)
    {
        return string.Equals(modelId, FallbackModelId, StringComparison.OrdinalIgnoreCase);
    }

    private void WriteAdditional(string key, object? value)
    {
        if (AdditionalProperties == null)
        {
            AdditionalProperties = [];
        }
        AdditionalProperties[key] = value;
    }

    internal static T ReadAdditional<T>(ChatOptions? options, string key, T fallback)
    {
        return options?.AdditionalProperties != null &&
               options.AdditionalProperties.TryGetValue(key, out object? value) &&
               value is T typed
            ? typed
            : fallback;
    }

    internal static int GetPriority(ChatOptions? options) =>
        ReadAdditional(options, PriorityKey, 0);

    internal static string? GetMinFallbackLevel(ChatOptions? options) =>
        ReadAdditional<string?>(options, MinFallbackLevelKey, fallback: null);

    internal static string? GetCachedContext(ChatOptions? options) =>
        ReadAdditional<string?>(options, CachedContextKey, fallback: null);

    internal static bool GetDisableReasoning(ChatOptions? options) =>
        ReadAdditional(options, DisableReasoningKey, fallback: false);

    internal const string PromptCacheKeyKey = "rimllm_prompt_cache_key";

    internal static string? GetPromptCacheKey(ChatOptions? options) =>
        ReadAdditional<string?>(options, PromptCacheKeyKey, fallback: null);

    internal static System.Type? GetResponseType(ChatOptions? options) =>
        ReadAdditional<System.Type?>(options, ResponseTypeKey, fallback: null);

}
