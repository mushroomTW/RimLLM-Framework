using System;
using System.Collections.Generic;
using System.Linq;

namespace RimLLM_Framework.Mod;

/// <summary>
/// 自訂端點網址驗證結果。
/// </summary>
internal enum EndpointValidation
{
    Valid,
    MissingScheme,
    InvalidFormat,
}

/// <summary>
/// 備援鏈單一條目的可用性狀態。
/// </summary>
internal enum FallbackEntryStatus
{
    Ready,
    ProviderDisabled,
    MissingApiKey,
    InvalidEntry,
}

/// <summary>
/// 設定介面的純邏輯防呆驗證與輸入清理工具（不依賴 Unity / RimWorld 執行期，便於單元測試）。
/// </summary>
internal static class SettingsGuard
{
    private const string BearerPrefix = "Bearer ";

    /// <summary>
    /// 清理貼上的 API 金鑰：去除首尾空白、換行符、誤貼的 "Bearer " 前綴與成對引號。
    /// </summary>
    public static string SanitizeApiKey(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string cleaned = raw.Replace("\r", string.Empty, StringComparison.Ordinal)
                            .Replace("\n", string.Empty, StringComparison.Ordinal)
                            .Trim();

        // 剝除成對引號（例如從 .env 或 JSON 直接複製 "sk-..." / 'sk-...'）
        while (cleaned.Length >= 2 &&
               ((cleaned[0] == '"' && cleaned[cleaned.Length - 1] == '"') ||
                (cleaned[0] == '\'' && cleaned[cleaned.Length - 1] == '\'')))
        {
            cleaned = cleaned.Substring(1, cleaned.Length - 2).Trim();
        }

        // 剝除從 HTTP 標頭誤貼的 "Bearer " 前綴（僅在前綴後方仍有實際內容時處理）
        if (cleaned.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rest = cleaned.Substring(BearerPrefix.Length).Trim();
            if (rest.Length > 0)
            {
                cleaned = rest;
            }
        }

        return cleaned;
    }

    /// <summary>
    /// 清理自訂端點網址：移除換行與前後空白。
    /// </summary>
    public static string SanitizeEndpointUrl(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        return raw.Replace("\r", string.Empty, StringComparison.Ordinal)
                  .Replace("\n", string.Empty, StringComparison.Ordinal)
                  .Trim();
    }

    /// <summary>
    /// 驗證自訂端點網址是否包含 http:// 或 https:// 且符合有效 URI 格式（空字串視為使用預設端點，屬合法）。
    /// </summary>
    public static EndpointValidation ValidateEndpointUrl(string? url)
    {
        string trimmed = SanitizeEndpointUrl(url);
        if (string.IsNullOrEmpty(trimmed))
        {
            return EndpointValidation.Valid;
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return EndpointValidation.MissingScheme;
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            return EndpointValidation.InvalidFormat;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return EndpointValidation.InvalidFormat;
        }

        return EndpointValidation.Valid;
    }

    /// <summary>
    /// 依端點驗證結果回傳對應的翻譯鍵；合法時回傳 null。
    /// </summary>
    public static string? GetEndpointValidationMessageKey(EndpointValidation validation) => validation switch
    {
        EndpointValidation.MissingScheme => "RimLLM_EndpointMissingSchemeWarn",
        EndpointValidation.InvalidFormat => "RimLLM_EndpointInvalidWarn",
        _ => null,
    };

    /// <summary>
    /// 驗證端點網址並在格式不合法時輸出對應的翻譯鍵。
    /// </summary>
    public static bool TryGetEndpointErrorKey(string? rawUrl, out string? errorKey)
    {
        errorKey = GetEndpointValidationMessageKey(ValidateEndpointUrl(rawUrl));
        return errorKey != null;
    }

    /// <summary>
    /// 檢查多組金鑰清單中是否存在重複的非空金鑰。
    /// </summary>
    public static bool HasDuplicateKeys(IReadOnlyList<string>? keys)
    {
        if (keys == null || keys.Count < 2)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            string cleaned = SanitizeApiKey(key);
            if (string.IsNullOrEmpty(cleaned))
            {
                continue;
            }

            if (!seen.Add(cleaned))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 依常見且具辨識度的金鑰前綴，偵測是否疑似將其他供應商的金鑰誤填至此欄位。
    /// 回傳疑似所屬的供應商名稱；若相符、無法判定或為自訂相容端點則回傳 null。
    /// </summary>
    public static string? DetectMismatchedKeyProvider(string? providerId, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return null;
        }

        // 本機 / 自訂相容端點可能串接任意代理或自訂服務，不強制比對前綴
        if (string.Equals(providerId, ProviderIds.OpenAICompatible, StringComparison.Ordinal) ||
            string.Equals(providerId, ProviderIds.Player2, StringComparison.Ordinal) ||
            string.Equals(providerId, "LocalAPI_OpenAI", StringComparison.Ordinal) ||
            string.Equals(providerId, "LocalAPI_Ollama", StringComparison.Ordinal) ||
            string.Equals(providerId, "Ollama", StringComparison.Ordinal) ||
            string.Equals(providerId, "Unsloth", StringComparison.Ordinal) ||
            string.Equals(providerId, "Local", StringComparison.Ordinal) ||
            string.Equals(providerId, "TypeSafeAI", StringComparison.Ordinal))
        {
            return null;
        }

        string key = SanitizeApiKey(apiKey);
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (key.StartsWith("AIza", StringComparison.Ordinal) && key.Length >= 20)
        {
            return IsSameProvider(providerId, ProviderIds.Gemini, "Google") ? null : "Google Gemini";
        }

        if (key.StartsWith("sk-or-v1-", StringComparison.Ordinal))
        {
            return IsSameProvider(providerId, ProviderIds.OpenRouter) ? null : "OpenRouter";
        }

        if (key.StartsWith("gsk_", StringComparison.Ordinal))
        {
            return IsSameProvider(providerId, ProviderIds.Groq) ? null : "Groq";
        }

        if (key.StartsWith("xai-", StringComparison.Ordinal))
        {
            return IsSameProvider(providerId, ProviderIds.Grok) ? null : "Grok (xAI)";
        }

        if (key.StartsWith("nvapi-", StringComparison.Ordinal))
        {
            return IsSameProvider(providerId, ProviderIds.Nvidia) ? null : "NVIDIA";
        }

        if (key.StartsWith("sk-proj-", StringComparison.Ordinal))
        {
            return IsSameProvider(providerId, ProviderIds.OpenAI) ? null : "OpenAI";
        }

        if (key.StartsWith("sk-ant-", StringComparison.Ordinal))
        {
            return "Anthropic";
        }

        return null;
    }

    private static bool IsSameProvider(string providerId, string expected, string? alias = null) =>
        string.Equals(providerId, expected, StringComparison.Ordinal) ||
        (alias != null && string.Equals(providerId, alias, StringComparison.Ordinal));

    /// <summary>
    /// 檢查備援鏈中的單一條目目前是否可用。
    /// </summary>
    public static FallbackEntryStatus EvaluateFallbackEntry(
        string? entry,
        Func<string, bool> isEnabled,
        Func<string, bool> requiresApiKey,
        Func<string, bool> hasApiKey)
    {
        string? providerId = ProviderIds.ParseProviderId(entry);
        if (providerId == null)
        {
            return FallbackEntryStatus.InvalidEntry;
        }

        if (!isEnabled(providerId))
        {
            return FallbackEntryStatus.ProviderDisabled;
        }

        if (requiresApiKey(providerId) && !hasApiKey(providerId))
        {
            return FallbackEntryStatus.MissingApiKey;
        }

        return FallbackEntryStatus.Ready;
    }

    /// <summary>
    /// 依據目前設定評估備援鏈條目的可用性。
    /// </summary>
    public static FallbackEntryStatus EvaluateFallbackEntry(RimLLMFrameworkSettings settings, string? entry) =>
        EvaluateFallbackEntry(
            entry,
            isEnabled: id => settings.IsProviderEnabled(id),
            requiresApiKey: id => ProviderIds.RequiresApiKey(id, settings.GetEndpoint(id, defaultVal: null)),
            hasApiKey: id => !string.IsNullOrWhiteSpace(settings.GetApiKey(id)));

    /// <summary>
    /// 計算備援鏈中屬於指定供應商的條目數量。
    /// </summary>
    public static int CountFallbackEntriesForProvider(IReadOnlyList<string>? chain, string? providerId)
    {
        if (chain == null || string.IsNullOrEmpty(providerId))
        {
            return 0;
        }

        return chain.Count(entry => string.Equals(ProviderIds.ParseProviderId(entry), providerId, StringComparison.Ordinal));
    }

    /// <summary>
    /// 判斷停用指定供應商後，備援鏈是否會完全沒有其他可用條目。
    /// </summary>
    public static bool WouldBreakSetupIfDisabled(
        IReadOnlyList<string>? chain,
        string? providerId,
        Func<string, bool> isProviderUsable)
    {
        if (chain == null || string.IsNullOrEmpty(providerId))
        {
            return false;
        }

        bool hasAffected = false;
        bool hasOtherUsable = false;
        foreach (string entry in chain)
        {
            string? entryProvider = ProviderIds.ParseProviderId(entry);
            if (entryProvider == null)
            {
                continue;
            }

            if (string.Equals(entryProvider, providerId, StringComparison.Ordinal))
            {
                hasAffected = true;
            }
            else if (isProviderUsable(entryProvider))
            {
                hasOtherUsable = true;
            }
        }

        return hasAffected && !hasOtherUsable;
    }

    /// <summary>
    /// 依據目前設定判斷停用指定供應商後，備援鏈是否會完全沒有其他可用條目。
    /// </summary>
    public static bool WouldBreakSetupIfDisabled(
        RimLLMFrameworkSettings settings,
        IReadOnlyList<string>? chain,
        string? providerId) =>
        WouldBreakSetupIfDisabled(
            chain,
            providerId,
            id => EvaluateFallbackEntry(settings, id) == FallbackEntryStatus.Ready);

    /// <summary>
    /// 判斷移除備援鏈中指定索引的條目後，是否會讓備援鏈清空或失去最後一個可用條目。
    /// </summary>
    public static bool WouldBreakSetupIfEntryRemoved(
        IReadOnlyList<string>? chain,
        int indexToRemove,
        Func<string, bool> isEntryUsable)
    {
        if (chain == null || indexToRemove < 0 || indexToRemove >= chain.Count)
        {
            return false;
        }

        if (chain.Count <= 1)
        {
            return true;
        }

        if (!isEntryUsable(chain[indexToRemove]))
        {
            return false;
        }

        for (int i = 0; i < chain.Count; i++)
        {
            if (i != indexToRemove && isEntryUsable(chain[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 依據目前設定判斷移除備援鏈中指定索引的條目後，是否會讓 AI 失去最後一個可用模型。
    /// </summary>
    public static bool WouldBreakSetupIfEntryRemoved(
        RimLLMFrameworkSettings settings,
        IReadOnlyList<string>? chain,
        int indexToRemove) =>
        WouldBreakSetupIfEntryRemoved(
            chain,
            indexToRemove,
            entry => EvaluateFallbackEntry(settings, entry) == FallbackEntryStatus.Ready);

    /// <summary>
    /// 檢查相容接管所指定的固定模型是否仍存在於目前的備援鏈中（未指定固定模型視為有效）。
    /// </summary>
    public static bool IsPinnedModelInFallbackChain(IReadOnlyList<string>? chain, string? pinnedModel)
    {
        if (string.IsNullOrEmpty(pinnedModel))
        {
            return true;
        }

        if (chain == null)
        {
            return false;
        }

        return chain.Contains(pinnedModel, StringComparer.Ordinal);
    }
}
