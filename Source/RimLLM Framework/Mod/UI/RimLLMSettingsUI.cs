using System;
using System.Collections.Generic;
using RimLLM_Framework.Manager.Services;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimLLM_Framework.Mod;

/// <summary>設定畫面進入點與框架布局；分頁渲染委託給各 Drawer。</summary>
public static class RimLLMSettingsUI
{
    private const string ProvidersCategoryId = "Providers";
    internal const string HomePageId = "Home";
    internal const string SetupPageId = "Setup";
    internal const string ChatTestPageId = "ChatTest";
    internal const string DecisionTestPageId = "DecisionTest";
    internal const string EmbeddingPageId = "Embedding";
    internal const string DecisionPageId = "Decision";

    // 全域選單狀態：新玩家一打開就看到首頁的「能不能用」狀態卡
    private static string activeMainCategory = HomePageId;

    /// <summary>「進階設定」群組是否展開。預設折疊，讓新玩家只看到三個常用項目。</summary>
    private static bool _advancedExpanded;

    private const float CategoryButtonHeight = 32f;
    private const float HomeButtonHeight = 46f;
    private const float CategoryButtonGap = 4f;
    private const float GroupHeaderHeight = 30f;
    private static Vector2 _detailScrollPosition = Vector2.zero;
    private static Vector2 _leftScrollPosition = Vector2.zero;

    private const float ScrollBarWidth = 16f;

    private const float DetailBottomPadding = 12f;

    /// <summary>各分頁上一幀實際畫出的內容高度，見 <see cref="ResolveDetailViewHeight"/>。</summary>
    private static readonly Dictionary<string, float> _measuredHeights = [];

    public static void Initialize(RimLLMFrameworkSettings settings)
    {
        ChatTestDrawer.Initialize(settings);
        if (RimLLMDecisionProviderCatalog.TryGet(settings.DecisionProvider, out RimLLMDecisionProvider? activeDecisionProvider))
        {
            DecisionSettingsDrawer.ActiveDecisionSubTab = activeDecisionProvider.Id;
        }
    }

    public static void DoSettingsWindowContents(Rect inRect)
    {
        // 動態尋找並調整 RimWorld 預設的 Mod 設定視窗大小
        var modSettingsWindow = Find.WindowStack.WindowOfType<Dialog_ModSettings>();
        if (modSettingsWindow != null)
        {
            float targetWidth = 1150f;
            float targetHeight = 780f;
            if (Math.Abs(modSettingsWindow.windowRect.width - targetWidth) > 1f || Math.Abs(modSettingsWindow.windowRect.height - targetHeight) > 1f)
            {
                modSettingsWindow.windowRect.width = targetWidth;
                modSettingsWindow.windowRect.height = targetHeight;
                modSettingsWindow.windowRect.x = (UI.screenWidth - targetWidth) / 2f;
                modSettingsWindow.windowRect.y = (UI.screenHeight - targetHeight) / 2f;
            }
        }

        DrawSettingsWindowBody(inRect);
    }

    private static void DrawSettingsWindowBody(Rect inRect)
    {
        float leftWidth = 160f;
        float midWidth = 190f;
        float gap = 8f;
        float height = inRect.height - 10f;

        Rect leftColRect = new(inRect.x, inRect.y, leftWidth, height);
        Widgets.DrawBoxSolid(leftColRect, RimLLMUIStyle.PanelFill);
        DrawLeftCategoryMenu(leftColRect);

        if (activeMainCategory == ProvidersCategoryId)
        {
            Rect midColRect = new(leftColRect.xMax + gap, inRect.y, midWidth, height);
            Widgets.DrawBoxSolid(midColRect, RimLLMUIStyle.PanelFill);
            ProviderSettingsDrawer.DrawMiddleProviderMenu(midColRect);

            Rect rightColRect = new(midColRect.xMax + gap, inRect.y, inRect.width - leftWidth - midWidth - gap * 2f, height);
            DrawRightDetailContent(rightColRect);
        }
        else if (activeMainCategory == EmbeddingPageId)
        {
            Rect midColRect = new(leftColRect.xMax + gap, inRect.y, midWidth, height);
            Widgets.DrawBoxSolid(midColRect, RimLLMUIStyle.PanelFill);
            EmbeddingSettingsDrawer.DrawMiddleEmbeddingMenu(midColRect);

            Rect rightColRect = new(midColRect.xMax + gap, inRect.y, inRect.width - leftWidth - midWidth - gap * 2f, height);
            DrawRightDetailContent(rightColRect);
        }
        else if (activeMainCategory == DecisionPageId)
        {
            Rect midColRect = new(leftColRect.xMax + gap, inRect.y, midWidth, height);
            Widgets.DrawBoxSolid(midColRect, RimLLMUIStyle.PanelFill);
            DecisionSettingsDrawer.DrawMiddleDecisionMenu(midColRect);

            Rect rightColRect = new(midColRect.xMax + gap, inRect.y, inRect.width - leftWidth - midWidth - gap * 2f, height);
            DrawRightDetailContent(rightColRect);
        }
        else
        {
            Rect rightColRect = new(leftColRect.xMax + gap, inRect.y, inRect.width - leftWidth - gap, height);
            DrawRightDetailContent(rightColRect);
        }
    }

    private static void DrawLeftCategoryMenu(Rect rect)
    {
        Rect contentRect = rect.ContractedBy(6f);
        Rect titleRect = new(contentRect.x, contentRect.y, contentRect.width, 20f);
        Text.Font = GameFont.Small;
        Widgets.Label(titleRect, "RimLLM_MainMenu".Translate());

        // 視窗被玩家縮短時，決策模型等較下方的分頁仍要能捲到。
        Rect listRect = new(
            contentRect.x,
            titleRect.yMax + 6f,
            contentRect.width,
            contentRect.height - 26f);
        // 正在看的分頁屬於進階群組時強制展開，否則選中的項目會被折疊藏起來。
        DetailPage? activePage = FindPage(activeMainCategory);
        bool expanded = _advancedExpanded || (activePage != null && activePage.Advanced);

        float viewHeight = GroupHeaderHeight + CategoryButtonGap;
        foreach (DetailPage page in Pages)
        {
            if (page.Advanced && !expanded) continue;
            viewHeight += (page.Id == HomePageId ? HomeButtonHeight : CategoryButtonHeight) + CategoryButtonGap;
        }
        Rect viewRect = new(0f, 0f, listRect.width - ScrollBarWidth, viewHeight);

        Widgets.BeginScrollView(listRect, ref _leftScrollPosition, viewRect);
        Listing_Standard listing = new();
        listing.Begin(viewRect);
        DrawCategoryButtons(listing, onlyAdvanced: false);
        DrawAdvancedGroupHeader(listing, expanded, activePage);
        if (expanded)
        {
            DrawCategoryButtons(listing, onlyAdvanced: true);
        }
        listing.End();
        Widgets.EndScrollView();
    }

    /// <summary>繪製所有分頁按鈕。<paramref name="onlyAdvanced"/> 為 true 時只畫進階分頁，否則只畫一般分頁。</summary>
    private static void DrawCategoryButtons(Listing_Standard listing, bool onlyAdvanced)
    {
        foreach (DetailPage page in Pages)
        {
            if (page.Advanced == onlyAdvanced) DrawCategoryButton(listing, page);
        }
    }

    private static void DrawAdvancedGroupHeader(Listing_Standard listing, bool expanded, DetailPage? activePage)
    {
        listing.Gap(CategoryButtonGap);
        Rect rect = listing.GetRect(GroupHeaderHeight - CategoryButtonGap);
        Widgets.DrawLineHorizontal(rect.x, rect.y, rect.width);
        if (Mouse.IsOver(rect)) Widgets.DrawHighlight(rect);
        if (Widgets.ButtonInvisible(rect))
        {
            _advancedExpanded = !expanded;
            // 收起群組時若正停在進階分頁，回到首頁，免得選中的項目消失在折疊裡。
            if (!_advancedExpanded && activePage != null && activePage.Advanced)
            {
                OpenPage(HomePageId);
            }
        }

        string arrow = expanded ? "▼" : "▶";
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Tiny))
        {
            Color oldColor = GUI.color;
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(new Rect(rect.x + 4f, rect.y, rect.width - 4f, rect.height), $"{arrow} {"RimLLM_MenuAdvancedGroup".Translate()}");
            GUI.color = oldColor;
        }
    }

    private static void DrawCategoryButton(Listing_Standard listing, DetailPage page)
    {
        bool isHome = page.Id == HomePageId;
        Rect btnRect = listing.GetRect(isHome ? HomeButtonHeight : CategoryButtonHeight);
        listing.Gap(CategoryButtonGap);
        bool selected = activeMainCategory == page.Id;
        RimLLMUIStyle.DrawNavSelection(btnRect, selected);

        if (Widgets.ButtonInvisible(btnRect))
        {
            OpenPage(page.Id);
        }

        string label = page.MenuLabelKey.Translate();
        string text = selected
            ? $"<color=#{ColorUtility.ToHtmlStringRGB(RimLLMUIStyle.Gold)}>{label}</color>"
            : $"<color=silver>{label}</color>";
        if (!isHome)
        {
            using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
            {
                Widgets.Label(new Rect(btnRect.x + 10f, btnRect.y, btnRect.width - 10f, btnRect.height), text);
            }
            return;
        }

        bool ready = SetupStatus.Current(out _) == SetupState.Ready;
        Color statusColor = ready ? RimLLMUIStyle.StatusGreen : RimLLMUIStyle.Danger;
        string status = (ready ? "RimLLM_MenuHomeReady" : "RimLLM_MenuHomeNotReady").Translate();
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
        {
            Widgets.Label(new Rect(btnRect.x + 10f, btnRect.y + 2f, btnRect.width - 10f, 24f), text);
        }
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Tiny))
        {
            Widgets.Label(new Rect(btnRect.x + 10f, btnRect.y + 24f, btnRect.width - 10f, 18f),
                $"<color=#{ColorUtility.ToHtmlStringRGB(statusColor)}>● {status}</color>");
        }
    }

    /// <summary>切換到指定分頁並捲回頂端。首頁與精靈的按鈕用它跳頁。</summary>
    internal static void OpenPage(string pageId)
    {
        activeMainCategory = pageId;
        _detailScrollPosition = Vector2.zero;
    }

    /// <summary>跳到 Embedding 頁；已啟用某家時直接選中那一家，免得玩家在中欄找。</summary>
    internal static void OpenEmbeddingPage()
    {
        string active = RimLLMFrameworkMod.Settings.EmbeddingProvider;
        if (active != RimLLMFrameworkSettings.DisabledProvider)
        {
            EmbeddingSettingsDrawer.ActiveEmbeddingSubTab = active;
        }
        OpenPage(EmbeddingPageId);
    }

    /// <summary>跳到決策模型頁；已啟用某家時直接選中那一家。</summary>
    internal static void OpenDecisionPage()
    {
        if (RimLLMDecisionProviderCatalog.TryGet(RimLLMFrameworkMod.Settings.DecisionProvider, out RimLLMDecisionProvider? provider))
        {
            DecisionSettingsDrawer.ActiveDecisionSubTab = provider.Id;
        }
        OpenPage(DecisionPageId);
    }

    private static void DrawRightDetailContent(Rect rect)
    {
        Rect contentRect = rect.ContractedBy(8f);
        Rect titleRect = new(contentRect.x, contentRect.y, contentRect.width, 24f);
        DetailPage? page = FindPage(activeMainCategory);
        string titleText = page != null ? page.Title() : string.Empty;

        Widgets.Label(titleRect, $"<size=16><color=#{ColorUtility.ToHtmlStringRGB(RimLLMUIStyle.Gold)}>{titleText}</color></size>");

        Rect detailRect = new(contentRect.x, titleRect.yMax + 8f, contentRect.width, contentRect.height - 36f);

        // 扣掉捲軸寬度，否則垂直捲軸出現時內容被擠出右緣，還會多冒出一條水平捲軸。
        float viewWidth = detailRect.width - ScrollBarWidth;
        Rect viewRect = new(0f, 0f, viewWidth, ResolveDetailViewHeight(viewWidth, detailRect.height));
        Widgets.BeginScrollView(detailRect, ref _detailScrollPosition, viewRect);
        Listing_Standard listing = new();
        // 內容超出 viewRect 時，Listing 預設會換到右側新欄（被裁掉看不到），
        // 且 CurHeight 會從新欄重新計算，量測高度永遠長不上去；限制單欄才能正確捲動。
        listing.maxOneColumn = true;
        listing.Begin(viewRect);

        page?.Draw(listing);

        // CurHeight 必須在 End() 之前讀取；End() 之後該值不再代表本次繪製的內容高度。
        _measuredHeights[GetDetailPageKey()] = listing.CurHeight;

        listing.End();
        Widgets.EndScrollView();
    }

    /// <summary>決定捲動內容的高度：優先採用上一幀實際畫出的高度，只有該分頁第一次繪製時才退回各 Drawer 的估計值（手調的估計值會與實際內容漂移）。</summary>
    private static float ResolveDetailViewHeight(float width, float visibleHeight)
    {
        float height = _measuredHeights.TryGetValue(GetDetailPageKey(), out float measured)
            ? measured + DetailBottomPadding
            : GetDetailViewHeight(width);

        return Mathf.Max(height, visibleHeight);
    }

    /// <summary>量測值的鍵；供應商分頁各家內容長度不同，須連子分頁一起入鍵。</summary>
    private static string GetDetailPageKey()
    {
        if (activeMainCategory == ProvidersCategoryId)
            return ProvidersCategoryId + "/" + ProviderSettingsDrawer.ActiveProviderSubTab;
        if (activeMainCategory == EmbeddingPageId)
            return EmbeddingPageId + "/" + EmbeddingSettingsDrawer.ActiveEmbeddingSubTab;
        if (activeMainCategory == DecisionPageId)
            return DecisionPageId + "/" + DecisionSettingsDrawer.ActiveDecisionSubTab;
        return activeMainCategory;
    }

    private static float GetDetailViewHeight(float width)
    {
        DetailPage? page = FindPage(activeMainCategory);
        return page != null ? page.EstimateHeight(width) : 280f;
    }

    /// <summary>一個一級分頁的完整定義：選單標籤、標題、繪製與首幀高度估計；集中定義，新增分頁不必同步修改多處。</summary>
    private sealed class DetailPage
    {
        public required string Id;
        public required string MenuLabelKey;
        public required Func<string> Title;
        public required Action<Listing_Standard> Draw;
        public required Func<float, float> EstimateHeight;
        /// <summary>屬於「進階設定」群組：預設折疊，新玩家不必看。</summary>
        public bool Advanced;
    }

    private static readonly DetailPage[] Pages =
    [
        new() {
            Id = HomePageId,
            MenuLabelKey = "RimLLM_TabHome",
            Title = () => "RimLLM_TitleHome".Translate(),
            Draw = HomeDrawer.DrawHome,
            EstimateHeight = HomeDrawer.GetHeight
        },
        new() {
            Id = SetupPageId,
            MenuLabelKey = "RimLLM_TabSetup",
            Title = () => "RimLLM_TitleSetup".Translate(),
            Draw = SetupWizardDrawer.DrawSetupWizard,
            EstimateHeight = SetupWizardDrawer.GetHeight
        },
        new() {
            Id = ChatTestPageId,
            MenuLabelKey = "RimLLM_TabChatTest",
            Title = () => "RimLLM_ChatTitle".Translate(),
            Draw = ChatTestDrawer.DrawChatTestSettings,
            EstimateHeight = ChatTestDrawer.GetHeight
        },
        new() {
            Id = DecisionTestPageId,
            MenuLabelKey = "RimLLM_TabDecisionTest",
            Title = () => "RimLLM_DecisionTestTitle".Translate(),
            Draw = DecisionTestDrawer.DrawDecisionTest,
            EstimateHeight = DecisionTestDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = ProvidersCategoryId,
            MenuLabelKey = "RimLLM_TabProviders",
            Title = () =>
            {
                string tabName = ProviderSettingsDrawer.ActiveProviderSubTab;
                if (tabName == ProviderIds.OpenAICompatible)
                {
                    tabName += "RimLLM_LocalCompatibleMode".Translate();
                }
                return "RimLLM_TitleProviderSettings".Translate(tabName);
            },
            Draw = ProviderSettingsDrawer.DrawRightDetailContent,
            EstimateHeight = ProviderSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = EmbeddingPageId,
            MenuLabelKey = "RimLLM_TabEmbedding",
            Title = () =>
            {
                string tabName = EmbeddingSettingsDrawer.GetProviderDisplayName(EmbeddingSettingsDrawer.ActiveEmbeddingSubTab);
                return "RimLLM_TitleEmbeddingSettings".Translate(tabName);
            },
            Draw = EmbeddingSettingsDrawer.DrawRightDetailContent,
            EstimateHeight = EmbeddingSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = DecisionPageId,
            MenuLabelKey = "RimLLM_TabDecision",
            Title = () =>
            {
                string tabName = DecisionSettingsDrawer.GetProviderDisplayName(
                    DecisionSettingsDrawer.ActiveDecisionSubTab);
                return "RimLLM_TitleDecisionSettings".Translate(tabName);
            },
            Draw = DecisionSettingsDrawer.DrawRightDetailContent,
            EstimateHeight = DecisionSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Models",
            MenuLabelKey = "RimLLM_TabModels",
            Title = () => "RimLLM_TitleModels".Translate(),
            Draw = ModelSettingsDrawer.DrawModelSettings,
            EstimateHeight = ModelSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Fallback",
            MenuLabelKey = "RimLLM_TabFallback",
            Title = () => "RimLLM_TitleFallback".Translate(),
            Draw = FallbackSettingsDrawer.DrawFallbackSettings,
            EstimateHeight = FallbackSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "GlobalConfig",
            MenuLabelKey = "RimLLM_TabGlobalConfig",
            Title = () => "RimLLM_TitleGlobalConfig".Translate(),
            Draw = GlobalConfigDrawer.DrawGlobalConfigSettings,
            EstimateHeight = GlobalConfigDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Budget",
            MenuLabelKey = "RimLLM_TabBudget",
            Title = () => "RimLLM_TitleBudget".Translate(),
            Draw = BudgetSettingsDrawer.DrawBudgetSettings,
            EstimateHeight = BudgetSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Compat",
            MenuLabelKey = "RimLLM_TabCompat",
            Title = () => "RimLLM_TitleCompat".Translate(),
            Draw = CompatSettingsDrawer.DrawCompatSettings,
            EstimateHeight = CompatSettingsDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Consumers",
            MenuLabelKey = "RimLLM_TabConsumers",
            Title = () => "RimLLM_TitleConsumers".Translate(),
            Draw = ServiceConsumersDrawer.DrawServiceConsumers,
            EstimateHeight = ServiceConsumersDrawer.GetHeight
        },
        new() {
            Advanced = true,
            Id = "Debug",
            MenuLabelKey = "RimLLM_TabDebug",
            Title = () => "RimLLM_TitleDebug".Translate(),
            Draw = DebugSettingsDrawer.DrawDebugSettings,
            EstimateHeight = DebugSettingsDrawer.GetHeight
        }
    ];

    private static DetailPage? FindPage(string categoryId)
    {
        foreach (DetailPage page in Pages)
        {
            if (page.Id == categoryId) return page;
        }
        return null;
    }
}
