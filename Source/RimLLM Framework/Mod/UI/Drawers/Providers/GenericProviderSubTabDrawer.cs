using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using RimLLM_Framework.Core;
using RimLLM_Framework.Providers;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimLLM_Framework.Mod;

/// <summary>標準 HTTP / API Key 通用供應商的繪製與狀態維護。</summary>
public static class GenericProviderSubTabDrawer
{
    private static RimLLMFrameworkSettings Settings => RimLLMFrameworkMod.Settings;

    public static readonly Dictionary<string, string> FetchStatus = [];
    public static readonly Dictionary<string, bool> Fetching = [];
    public static readonly Dictionary<string, string> TestStatus = [];
    public static readonly Dictionary<string, bool> Testing = [];
    public static readonly Dictionary<string, Vector2> ModelScrollPositions = [];

    /// <summary>各供應商的模型清單搜尋字串。供應商之間互不影響。</summary>
    public static readonly Dictionary<string, string> ModelFilters = [];

    /// <summary>哪幾把金鑰目前是明文顯示。鍵為 providerId + ":" + 索引；預設全部遮罩。</summary>
    public static readonly Dictionary<string, bool> RevealedKeys = [];

    private const float RevealButtonWidth = 40f;

    // 新增或刪除金鑰會讓索引整體位移，須清掉顯示旗標，否則「已顯示」會落到別把金鑰上。
    private static void ResetRevealedKeys(string providerId)
    {
        var stale = RevealedKeys.Where(pair => pair.Key.StartsWith(providerId + ":", StringComparison.Ordinal)).Select(pair => pair.Key).ToList();
        foreach (string key in stale)
        {
            RevealedKeys.Remove(key);
        }
    }

    public static void DrawGenericProviderSettings(Listing_Standard listing, string providerId)
    {
        DrawProviderEnabledToggle(listing, providerId);
        if (!Settings.IsProviderEnabled(providerId)) return;

        DrawApiKeyList(listing, providerId);

        if (ProviderIds.HasCustomEndpoint(providerId))
        {
            DrawEndpointSection(listing, providerId);
        }
        else
        {
            DrawChinaEndpointToggle(listing, providerId);
        }

        DrawModelListSection(listing, providerId);
        DrawFetchModelsButton(listing, providerId);
        listing.Gap(12f);
        DrawProviderCallStats(listing, providerId);
        DrawConnectionTest(listing, providerId);
        listing.GapLine(4f);
    }

    private static void DrawProviderEnabledToggle(Listing_Standard listing, string providerId)
    {
        bool enabled = Settings.IsProviderEnabled(providerId);
        bool prevEnabled = enabled;
        listing.CheckboxLabeled("RimLLM_EnableProvider".Translate(), ref enabled);
        if (enabled == prevEnabled) return;

        if (enabled)
        {
            Settings.SetProviderEnabled(providerId, enabled: true);
            Settings.Write();
            return;
        }

        int affected = SettingsGuard.CountFallbackEntriesForProvider(Settings.FallbackChain, providerId);
        if (affected <= 0)
        {
            Settings.SetProviderEnabled(providerId, enabled: false);
            Settings.Write();
            return;
        }

        bool breaksAll = SettingsGuard.WouldBreakSetupIfDisabled(Settings, Settings.FallbackChain, providerId);
        string confirmMsg = breaksAll
            ? "RimLLM_ConfirmDisableLastProvider".Translate(affected)
            : "RimLLM_ConfirmDisableProviderInChain".Translate(affected);
        RimLLMUIStyle.ConfirmAction(confirmMsg, () =>
        {
            Settings.SetProviderEnabled(providerId, enabled: false);
            Settings.Write();
        });
    }

    private static void DrawEndpointSection(Listing_Standard listing, string providerId)
    {
        string defaultEndpoint = providerId == ProviderIds.Player2
            ? Player2Provider.LocalDefaultEndpoint
            : LocalEndpointProbe.LmStudioBaseUrl;
        string? endpoint = Settings.GetEndpoint(providerId, defaultEndpoint);
        listing.Label("RimLLM_ApiEndpoint".Translate());
        string newEndpoint = SettingsGuard.SanitizeEndpointUrl(listing.TextEntry(endpoint));
        if (!string.Equals(newEndpoint, endpoint ?? string.Empty, StringComparison.Ordinal))
        {
            Settings.SetEndpoint(providerId, newEndpoint);
            Settings.Write();
        }
        RimLLMUIStyle.DrawEndpointValidationBanner(listing, newEndpoint);
        if (providerId == ProviderIds.OpenAICompatible)
        {
            DrawLocalDetectionControls(listing, providerId);
        }
        listing.Gap(8f);
    }

    private static void DrawApiKeyList(Listing_Standard listing, string providerId)
    {
        string rawApiKey = Settings.GetApiKey(providerId);
        List<string> keys = LoadApiKeys(rawApiKey);

        listing.Label("RimLLM_ApiKey".Translate());

        int keyToDelete = DrawApiKeyRows(listing, providerId, keys);
        if (keyToDelete != -1)
        {
            HandleApiKeyDeletion(providerId, keys, keyToDelete);
        }

        Rect addKeyRowRect = listing.GetRect(28f);
        Rect addKeyBtnRect = new(addKeyRowRect.x, addKeyRowRect.y, 140f, addKeyRowRect.height);
        if (Widgets.ButtonText(addKeyBtnRect, "RimLLM_AddApiKeyBtn".Translate()))
        {
            keys.Add("");
            ResetRevealedKeys(providerId);
        }
        listing.Gap(8f);

        string newRawKey = string.Join(',', keys);
        if (!string.Equals(newRawKey, rawApiKey, StringComparison.Ordinal))
        {
            Settings.SetApiKey(providerId, newRawKey);
            Settings.Write();
        }

        DrawApiKeyWarnings(listing, providerId, keys);
    }

    private static List<string> LoadApiKeys(string rawApiKey)
    {
        var keys = new List<string>(rawApiKey.Split(RimLLMFrameworkSettings.ApiKeySeparators, StringSplitOptions.None));
        if (keys.Count == 0 || (keys.Count == 1 && string.IsNullOrEmpty(keys[0])))
        {
            return [""];
        }
        return keys;
    }

    private static int DrawApiKeyRows(Listing_Standard listing, string providerId, List<string> keys)
    {
        int keyToDelete = -1;
        for (int i = 0; i < keys.Count; i++)
        {
            Rect rowRect = listing.GetRect(30f);
            bool canDelete = keys.Count > 1 || !string.IsNullOrEmpty(keys[i]);

            float reservedRight = RevealButtonWidth + 8f + (canDelete ? 40f : 0f);
            Rect inputRect = new(rowRect.x, rowRect.y, rowRect.width - reservedRight, rowRect.height);
            Rect revealRect = new(inputRect.xMax + 8f, rowRect.y, RevealButtonWidth, rowRect.height);
            Rect deleteRect = new(rowRect.x + rowRect.width - 32f, rowRect.y, 32f, rowRect.height);

            string revealKey = providerId + ":" + i.ToString(CultureInfo.CurrentCulture);
            bool revealed = RevealedKeys.TryGetValue(revealKey, out bool r) && r;

            keys[i] = SettingsGuard.SanitizeApiKey(RimLLMUIStyle.DrawMaskableKeyField(inputRect, revealRect, keys[i], ref revealed));
            RevealedKeys[revealKey] = revealed;

            if (canDelete && Widgets.ButtonText(deleteRect, "-"))
            {
                keyToDelete = i;
            }
            listing.Gap(4f);
        }
        return keyToDelete;
    }

    private static void HandleApiKeyDeletion(string providerId, List<string> keys, int indexToDelete)
    {
        if (string.IsNullOrWhiteSpace(keys[indexToDelete]))
        {
            RemoveApiKeyAt(keys, indexToDelete, providerId);
            return;
        }

        RimLLMUIStyle.ConfirmAction("RimLLM_ConfirmDeleteApiKey".Translate(), () =>
        {
            List<string> latest = LoadApiKeys(Settings.GetApiKey(providerId));
            if (indexToDelete < latest.Count)
            {
                RemoveApiKeyAt(latest, indexToDelete, providerId);
                Settings.SetApiKey(providerId, string.Join(',', latest));
                Settings.Write();
            }
        });
    }

    private static void RemoveApiKeyAt(List<string> keys, int index, string providerId)
    {
        keys.RemoveAt(index);
        if (keys.Count == 0) keys.Add("");
        ResetRevealedKeys(providerId);
    }

    private static void DrawApiKeyWarnings(Listing_Standard listing, string providerId, List<string> keys)
    {
        // 防呆提示：檢查是否疑似誤貼其他供應商金鑰或有重複金鑰
        string? mismatchedProvider = null;
        foreach (string k in keys)
        {
            mismatchedProvider = SettingsGuard.DetectMismatchedKeyProvider(providerId, k);
            if (mismatchedProvider != null) break;
        }
        if (mismatchedProvider != null)
        {
            RimLLMUIStyle.DrawWarningBanner(listing, "RimLLM_ApiKeyMismatchWarn".Translate(mismatchedProvider));
        }
        if (SettingsGuard.HasDuplicateKeys(keys))
        {
            RimLLMUIStyle.DrawWarningBanner(listing, "RimLLM_DuplicateApiKeyWarn".Translate());
        }
    }

    private static void DrawChinaEndpointToggle(Listing_Standard listing, string providerId)
    {
        if (ProviderIds.HasChinaEndpoint(providerId))
        {
            bool isChina = Settings.IsChinaMode(providerId);
            bool oldIsChina = isChina;
            listing.CheckboxLabeled("RimLLM_ChinaEndpointToggle".Translate(), ref isChina);
            if (isChina != oldIsChina)
            {
                Settings.SetChinaMode(providerId, isChina);
                Settings.Write();
            }
        }
        listing.Gap(8f);
    }

    private static void DrawModelListSection(Listing_Standard listing, string providerId)
    {
        listing.Label("RimLLM_AvailableModelsTitle".Translate());

        if (Settings.GetModelCount(providerId) == 0)
        {
            listing.Label("RimLLM_NoCachedModels".Translate());
            return;
        }

        DrawModelSearchRow(listing, providerId);

        List<string> visibleModels = RimLLMUIStyle.FilterModelsCached(
            providerId, Settings.ModelListVersion, ModelFilters[providerId], () => Settings.GetModelList(providerId),
            RimLLMUIStyle.GetModelVendor(providerId));

        Rect scrollRect = listing.GetRect(220f);
        Widgets.DrawMenuSection(scrollRect);

        if (visibleModels.Count == 0)
        {
            using (RimLLMUIStyle.With(TextAnchor.MiddleCenter))
            {
                Widgets.Label(scrollRect, "<color=grey>" + "RimLLM_NoMatchingModels".Translate() + "</color>");
            }
            return;
        }

        DrawModelChipGrid(scrollRect, providerId, visibleModels);
    }

    private static void DrawModelChipGrid(Rect scrollRect, string providerId, List<string> visibleModels)
    {
        float contentWidth = scrollRect.width - 16f;
        float chipHeight = 28f;
        float gap = 8f;
        RimLLMUIStyle.ComputeChipLayout(contentWidth, gap, 220f, out int cols, out float chipWidth);

        int rows = Mathf.CeilToInt((float)visibleModels.Count / cols);
        float viewHeight = Mathf.Max(220f, rows * (chipHeight + gap) + gap);
        Rect viewRect = new(0f, 0f, contentWidth, viewHeight);

        if (!ModelScrollPositions.TryGetValue(providerId, out Vector2 scrollPos))
        {
            scrollPos = Vector2.zero;
            ModelScrollPositions[providerId] = scrollPos;
        }

        Widgets.BeginScrollView(scrollRect, ref scrollPos, viewRect);
        ModelScrollPositions[providerId] = scrollPos;

        RimLLMUIStyle.GetVisibleRowRange(scrollPos.y, scrollRect.height, chipHeight + gap, gap, rows, out int firstRow, out int endRow);
        string copyHint = "\n\n" + "RimLLM_ClickToCopy".Translate();

        for (int i = firstRow * cols; i < visibleModels.Count && i < endRow * cols; i++)
        {
            string model = visibleModels[i];
            int col = i % cols;
            int row = i / cols;

            Rect chipRect = new(
                col * (chipWidth + gap) + gap,
                row * (chipHeight + gap) + gap,
                chipWidth,
                chipHeight
            );

            DrawModelChip(chipRect, providerId, model, copyHint);
        }

        Widgets.EndScrollView();
    }

    private static void DrawModelSearchRow(Listing_Standard listing, string providerId)
    {
        string filter = ModelFilters.TryGetValue(providerId, out string? f) ? f : "";
        Rect searchRowRect = listing.GetRect(28f);
        float searchLabelWidth = Text.CalcSize("RimLLM_Search".Translate() + ": ").x;
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
        {
            Widgets.Label(
                new Rect(searchRowRect.x, searchRowRect.y, searchLabelWidth, searchRowRect.height),
                "RimLLM_Search".Translate() + ": ");
        }
        Rect searchFieldRect = new(
            searchRowRect.x + searchLabelWidth + 4f,
            searchRowRect.y,
            searchRowRect.width - searchLabelWidth - 4f,
            searchRowRect.height);
        ModelFilters[providerId] = Widgets.TextField(searchFieldRect, filter);
        listing.Gap(4f);
    }

    private static void DrawModelChip(Rect chipRect, string providerId, string model, string copyHint)
    {
        Widgets.DrawBoxSolid(chipRect, RimLLMUIStyle.ChipFill);
        Widgets.DrawBox(chipRect, 1);

        if (Mouse.IsOver(chipRect))
        {
            Widgets.DrawHighlight(chipRect);
            TooltipHandler.TipRegion(chipRect, model + copyHint);
        }

        if (Widgets.ButtonInvisible(chipRect))
        {
            ShowModelChipMenu(providerId, model);
        }

        Rect textRect = chipRect.ContractedBy(4f);
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Tiny, wordWrap: false))
        {
            // 置中加硬切最難讀：改為左對齊並以省略號收尾，完整名稱留在 tooltip。
            Widgets.Label(textRect, "<color=silver>" + RimLLMUIStyle.TruncateCached(model, textRect.width) + "</color>");
        }
    }

    private static void ShowModelChipMenu(string providerId, string capturedModel)
    {
        var options = new List<FloatMenuOption>
        {
            new("RimLLM_ClickToCopyMenu".Translate(), () =>
            {
                GUIUtility.systemCopyBuffer = capturedModel;
                Messages.Message("RimLLM_CopiedToClipboard".Translate(capturedModel), MessageTypeDefOf.TaskCompletion, historical: false);
            }),
            new("RimLLM_AddToFallbackMenu".Translate(), () =>
            {
                string entry = $"{providerId}:{capturedModel}";
                var chain = Settings.FallbackChain;
                if (chain.Contains(entry))
                {
                    Messages.Message("RimLLM_MsgModelExists".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                }
                else
                {
                    chain.Add(entry);
                    Settings.FallbackChain = chain;
                    Settings.Write();
                    Messages.Message("RimLLM_MsgModelAdded".Translate(entry), MessageTypeDefOf.PositiveEvent, historical: false);
                }
            })
        };
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private static void DrawFetchModelsButton(Listing_Standard listing, string providerId)
    {
        DrawBusyActionRow(
            listing,
            Fetching.TryGetValue(providerId, out bool f) && f,
            "RimLLM_Fetching".Translate(),
            "RimLLM_FetchModelsBtn".Translate(),
            FetchStatus.TryGetValue(providerId, out string? m) ? m : "RimLLM_FetchStatusNotRun".Translate().ToString(),
            () => StartFetchModels(providerId));
    }

    /// <summary>「按鈕 + 右側狀態訊息」的共用列；忙碌時按鈕換成靜態標籤，避免重複觸發。Embedding 分頁共用，僅按鈕寬度不同。</summary>
    internal static void DrawBusyActionRow(
        Listing_Standard listing, bool busy, string busyLabel, string buttonLabel, string statusText, Action onClick,
        float buttonWidth = 180f)
    {
        Rect rowRect = listing.GetRect(60f);
        Rect btnRect = new(rowRect.x, rowRect.y + 15f, buttonWidth, 30f);
        float statusOffset = buttonWidth + 10f;
        Rect msgRect = new(rowRect.x + statusOffset, rowRect.y, rowRect.width - statusOffset, 60f);

        if (busy)
        {
            Widgets.Label(btnRect, busyLabel);
        }
        else if (Widgets.ButtonText(btnRect, buttonLabel))
        {
            onClick();
        }

        if (busy)
        {
            return;
        }

        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
        {
            Widgets.Label(msgRect, statusText);
        }
    }

    private static void DrawProviderCallStats(Listing_Standard listing, string providerId)
    {
        listing.Label($"<b>{"RimLLM_ProviderCallStatsTitle".Translate()}</b>");
        int successCount = 0;
        int failureCount = 0;
        long apiTotalTokens = 0;
        long apiCachedTokens = 0;
        if (RimLLMProvider.TryGetManager(out var managerInstance) &&
            managerInstance.UsageTracker.ProviderStatistics.TryGetValue(providerId, out var stats))
        {
            successCount = stats.SuccessCount;
            failureCount = stats.FailureCount;
            (apiTotalTokens, apiCachedTokens) = stats.PromptTokenSnapshot;
        }
        int totalCalls = successCount + failureCount;
        float successRate = totalCalls > 0 ? (successCount * 100f) / totalCalls : 100f;

        listing.Label("RimLLM_ProviderTotalCallsLabel".Translate(totalCalls));
        listing.Label("RimLLM_ProviderSuccessCallsLabel".Translate(successCount, failureCount));
        listing.Label("RimLLM_ProviderSuccessRateLabel".Translate(successRate.ToString("F1", CultureInfo.InvariantCulture)));

        RimLLMUIStyle.DrawRatioBar(
            listing.GetRect(20f),
            totalCalls > 0 ? (float)successCount / totalCalls : 0f,
            totalCalls > 0 ? RimLLMUIStyle.BarTrackDanger : RimLLMUIStyle.BarTrack,
            RimLLMUIStyle.BarFillSuccess,
            totalCalls > 0 ? string.Create(CultureInfo.CurrentCulture, $"{successRate:F1}%") : "100.0% (N/A)");
        listing.Gap(12f);

        if (apiTotalTokens > 0)
        {
            float apiCacheRate = (apiCachedTokens * 100f) / apiTotalTokens;
            listing.Label("RimLLM_ProviderApiCacheRateLabel".Translate(apiCacheRate.ToString("F1", CultureInfo.InvariantCulture), apiCachedTokens, apiTotalTokens));

            RimLLMUIStyle.DrawRatioBar(
                listing.GetRect(20f),
                (float)apiCachedTokens / apiTotalTokens,
                RimLLMUIStyle.BarTrack,
                RimLLMUIStyle.BarFillCache,
                string.Create(CultureInfo.CurrentCulture, $"{apiCacheRate:F1}%"));
            listing.Gap(12f);
        }
    }

    private static void DrawConnectionTest(Listing_Standard listing, string providerId)
    {
        listing.Label("RimLLM_ConnectionTestTitle".Translate());
        string status = TestStatus.TryGetValue(providerId, out string? s) ? s : "RimLLM_TestStatusNotRun".Translate().ToString();
        DrawBusyActionRow(
            listing,
            Testing.TryGetValue(providerId, out bool val) && val,
            "RimLLM_Testing".Translate(),
            "RimLLM_TestConnectionBtn".Translate(),
            "RimLLM_TestResult".Translate(status),
            () => StartTest(providerId));
    }

    private static void StartFetchModels(string providerId)
    {
        RunProviderOperation(
            providerId,
            Fetching,
            FetchStatus,
            "RimLLM_Fetching".Translate(),
            async () =>
            {
                var catalog = await RimLLMProvider.Manager.FetchProviderModelCatalogAsync(providerId).ConfigureAwait(false);
                var models = catalog.Models;
                // 寫入設定必須回到主線程，因此以延遲委派形式交還。
                return () =>
                {
                    if (models == null || models.Count == 0)
                    {
                        return "RimLLM_FetchSuccessEmpty".Translate();
                    }
                    Settings.SetModelList(providerId, models);
                    Settings.SetProviderContextWindows(providerId, catalog.ContextWindows);
                    Settings.SetProviderVisionSupport(providerId, catalog.VisionSupport);
                    Settings.SetProviderOutputLimits(providerId, catalog.OutputLimits);
                    Settings.Write();
                    return "RimLLM_FetchSuccessCount".Translate(models.Count);
                };
            },
            ex =>
            {
                string detail = RimLLMLog.SanitizeForLog(ex.Message, 220) ?? string.Empty;
                return () => "RimLLM_FetchFailed".Translate() + " (" + detail + ")";
            });
    }

    private static void StartTest(string providerId)
    {
        // 沒有預設測試模型：用玩家在模型設置分頁為這家選的模型測試，還沒選就提示先選。
        // 外部供應商的測試由它自己決定用哪個模型，不在這裡擋。
        if (ProviderIds.BuiltIn.Contains(providerId, StringComparer.Ordinal) &&
            string.IsNullOrEmpty(OpenAIProvider.GetChosenModel(Settings, providerId)))
        {
            TestStatus[providerId] = "RimLLM_TestNeedModel".Translate();
            return;
        }

        RunProviderOperation(
            providerId,
            Testing,
            TestStatus,
            "RimLLM_Testing".Translate(),
            async () =>
            {
                TestResult result = await RimLLMProvider.TestProviderAsync(providerId).ConfigureAwait(false);
                return () => result.Success
                    ? "RimLLM_TestStatusSuccess".Translate(result.LatencyMs, result.Model).ToString()
                    : "RimLLM_TestStatusFailed".Translate(result.ErrorMessage).ToString();
            },
            ex =>
            {
                string detail = RimLLMLog.SanitizeForLog(ex.Message, 220) ?? string.Empty;
                return () => "RimLLM_TestStatusError".Translate(detail);
            });
    }

    /// <summary>「抓模型清單」與「連線測試」共用的背景操作外殼；operation 於背景執行緒執行，回傳在主線程執行、產生狀態字串的委派，讓收尾能安全寫入設定。</summary>
    private static void RunProviderOperation(
        string providerId,
        Dictionary<string, bool> busyFlags,
        Dictionary<string, string> statusMessages,
        string busyLabel,
        Func<Task<Func<string>>> operation,
        Func<Exception, Func<string>> describeError)
    {
        // 免金鑰的供應商不需要金鑰（本地相容介面；Player2 本機 App 模式，雲端模式仍需 p2Key，
        // 因此判斷需代入實際端點）；其餘供應商未填金鑰時不必真的送出請求。
        if (ProviderIds.HasCustomEndpoint(providerId) &&
            SettingsGuard.TryGetEndpointErrorKey(Settings.GetEndpoint(providerId, defaultVal: null), out string? endpointErrorKey))
        {
            statusMessages[providerId] = endpointErrorKey!.Translate();
            return;
        }

        if (ProviderIds.RequiresApiKey(providerId, Settings.GetEndpoint(providerId, defaultVal: null)) && string.IsNullOrEmpty(Settings.GetApiKey(providerId)))
        {
            statusMessages[providerId] = "RimLLM_EnterApiKey".Translate();
            return;
        }

        busyFlags[providerId] = true;
        statusMessages[providerId] = busyLabel;

        _ = Task.Run(async () =>
        {
            Func<string> applyResult;
            try
            {
                applyResult = await operation().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                applyResult = describeError(ex);
            }

            RimLLMDispatcher.EnqueueOnMainThread(() =>
            {
                busyFlags[providerId] = false;
                statusMessages[providerId] = applyResult();
            });
        });
    }

    /// <summary>OpenAI 相容本機服務的探測候選。供應商分頁與「連接 AI」精靈共用。</summary>
    internal static readonly LocalEndpointProbe.Target[] LocalTargets =
    [
        new() { Name = "LM Studio", BaseUrl = LocalEndpointProbe.LmStudioBaseUrl, TestUrl = LocalEndpointProbe.LmStudioV1ModelsUrl },
        new() { Name = "Ollama", BaseUrl = LocalEndpointProbe.OllamaBaseUrl, TestUrl = LocalEndpointProbe.OllamaV1ModelsUrl },
        new() { Name = "Ollama (Raw)", BaseUrl = LocalEndpointProbe.OllamaBaseUrl, TestUrl = LocalEndpointProbe.OllamaApiTagsUrl },
        new() { Name = "LocalAI/vLLM (8080)", BaseUrl = LocalEndpointProbe.LocalAI8080BaseUrl, TestUrl = LocalEndpointProbe.LocalAI8080V1ModelsUrl },
        new() { Name = "LocalAI/vLLM (8000)", BaseUrl = LocalEndpointProbe.LocalAI8000BaseUrl, TestUrl = LocalEndpointProbe.LocalAI8000V1ModelsUrl }
    ];

    private static bool IsDetectingLocal { get; set; } = false;
    private static string DetectStatusMsg { get; set; } = "";

    private static void DrawLocalDetectionControls(Listing_Standard listing, string providerId)
    {
        Rect detectRect = listing.GetRect(30f);
        Rect detectBtnRect = new(detectRect.x, detectRect.y, 250f, detectRect.height);
        Rect detectStatusRect = new(detectRect.x + 260f, detectRect.y, detectRect.width - 260f, detectRect.height);

        if (IsDetectingLocal)
        {
            Color oldColor = GUI.color;
            GUI.color = Color.gray;
            Widgets.ButtonText(detectBtnRect, "RimLLM_DetectingLocal".Translate(), active: false);
            GUI.color = oldColor;
        }
        else
        {
            if (Widgets.ButtonText(detectBtnRect, "RimLLM_DetectLocalBtn".Translate()))
            {
                StartDetectLocalEndpoint(providerId);
            }
        }

        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
        {
            Widgets.Label(detectStatusRect, DetectStatusMsg);
        }

        listing.Gap(4f);
    }

    private static void StartDetectLocalEndpoint(string providerId = ProviderIds.OpenAICompatible)
    {
        IsDetectingLocal = true;
        DetectStatusMsg = "RimLLM_DetectingLocal".Translate();
        string? endpointBefore = Settings.GetEndpoint(providerId, defaultVal: null);

        LocalEndpointProbe.StartDetect(
            LocalTargets,
            hit =>
            {
                if (string.Equals(Settings.GetEndpoint(providerId, defaultVal: null), endpointBefore, StringComparison.Ordinal))
                {
                    Settings.SetEndpoint(providerId, hit.BaseUrl);
                    Settings.Write();
                }
                IsDetectingLocal = false;
                DetectStatusMsg = "RimLLM_DetectSuccess".Translate(hit.Name, hit.BaseUrl);
            },
            () =>
            {
                IsDetectingLocal = false;
                DetectStatusMsg = "RimLLM_DetectFailed".Translate();
            });
    }
}
