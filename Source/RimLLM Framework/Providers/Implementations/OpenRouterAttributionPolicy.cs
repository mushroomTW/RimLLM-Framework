using System;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.Threading.Tasks;
using RimLLM_Framework.Core;

namespace RimLLM_Framework.Providers;

/// <summary>
/// 為 OpenRouter 請求加上應用歸屬標頭，讓 OpenRouter 後台的 App 欄位顯示呼叫端，而不是 Unknown。
/// </summary>
/// <remarks>
/// OpenAI SDK 沒有逐請求設定標頭的選項，<see cref="ClientPipelineOptions.AddPolicy"/> 是它提供的擴充點。
/// 標頭名稱見 https://openrouter.ai/docs/app-attribution（<c>X-Title</c> 僅為向下相容保留）。
/// </remarks>
internal sealed class OpenRouterAttributionPolicy : PipelinePolicy
{
    public static readonly OpenRouterAttributionPolicy Instance = new();

    /// <summary>OpenRouter API 的主機名稱。</summary>
    public const string Host = "openrouter.ai";

    public const string RefererHeader = "HTTP-Referer";
    public const string TitleHeader = "X-OpenRouter-Title";
    public const string CategoriesHeader = "X-OpenRouter-Categories";

    /// <summary>歸屬的 App 都是 RimWorld Mod，一律歸入 OpenRouter 的 game 分類。</summary>
    public const string Categories = "game";

    /// <summary>位址是否指向 OpenRouter。供不經由 OpenRouterProvider 的路徑（embedding、決策）判斷要不要加標頭。</summary>
    public static bool Targets(Uri? uri)
    {
        return uri != null && string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase);
    }

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        ProcessNext(message, pipeline, currentIndex);
    }

    public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Apply(message);
        return ProcessNextAsync(message, pipeline, currentIndex);
    }

    /// <summary>目前請求要送的歸屬標頭；SDK pipeline 與決策 HttpClient 兩條路徑共用，避免各自維護清單。</summary>
    public static (string Name, string Value)[] CurrentHeaders()
    {
        RimLLMAppAttribution attribution = RimLLMAppAttribution.Current ?? RimLLMAppAttribution.Framework;
        return [(RefererHeader, attribution.Url), (TitleHeader, attribution.Title), (CategoriesHeader, Categories)];
    }

    private static void Apply(PipelineMessage message)
    {
        foreach ((string name, string value) in CurrentHeaders())
        {
            message.Request.Headers.Set(name, value);
        }
    }
}
