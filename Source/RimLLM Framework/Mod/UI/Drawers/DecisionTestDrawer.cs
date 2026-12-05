using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RimLLM_Framework.Core;
using RimLLM_Framework.Manager.Services;
using RimWorld;
using TypeSafeAI;
using UnityEngine;
using Verse;

namespace RimLLM_Framework.Mod;

/// <summary>「試用決策」頁：對任意文字向決策模型提問（是／否、選擇、評分），左欄問題、右欄結果。</summary>
internal static class DecisionTestDrawer
{
    private static RimLLMFrameworkSettings Settings => RimLLMFrameworkMod.Settings;

    private const float RowHeight = 30f;
    private const float ColumnGap = 14f;
    private const float FieldGap = 10f;
    private const float StateHeight = 120f;
    private const float QuestionHeight = 54f;
    private const float CriteriaHeight = 76f;
    private const float JsonHeight = 380f;
    private const float MinColumnHeight = 470f;
    private const float RemoveButtonWidth = 28f;

    private static DecisionTestForm _form = DecisionTestPresets.All[0].Create();
    private static string? _modelOverride;
    private static string? _modelOverrideProvider;
    private static bool _questionJsonView;
    private static bool _resultJsonView;

    private static bool _running;
    private static long _generation;
    private static CancellationTokenSource? _cts;
    private static DecisionTestOutcome? _outcome;
    private static string? _error;

    private static float _contentHeight = MinColumnHeight;
    private static Vector2 _questionJsonScroll;
    private static Vector2 _resultJsonScroll;
    private static string? _requestJsonKey;
    private static string _requestJson = "";

    public static float GetHeight(float width)
    {
        return MinColumnHeight + RowHeight + 8f;
    }

    public static void DrawDecisionTest(Listing_Standard listing)
    {
        HandleRunShortcut();

        DrawTopBar(listing.GetRect(RowHeight));
        listing.Gap(8f);

        // 兩欄高度要畫完才知道，沿用上一幀的量測值（設定頁本身也是這樣量測捲動高度）。
        Rect area = listing.GetRect(_contentHeight);
        float columnWidth = (area.width - ColumnGap) / 2f;
        float leftHeight = DrawQuestionColumn(new Rect(area.x, area.y, columnWidth, area.height));
        DrawResultColumn(new Rect(area.x + columnWidth + ColumnGap, area.y, columnWidth, area.height));
        _contentHeight = Mathf.Max(leftHeight, MinColumnHeight);
    }

    private static void HandleRunShortcut()
    {
        Event e = Event.current;
        if (e.type == EventType.KeyDown && e.control
            && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
        {
            e.Use();
            if (!_running) StartRun();
        }
    }

    private static void DrawTopBar(Rect bar)
    {
        float x = bar.x;
        DrawModeTab(ref x, bar, DecisionTestMode.Noul, "RimLLM_DecisionTestModeNoul", "noul");
        DrawModeTab(ref x, bar, DecisionTestMode.Choice, "RimLLM_DecisionTestModeChoice", "choice");
        DrawModeTab(ref x, bar, DecisionTestMode.Score, "RimLLM_DecisionTestModeScore", "score");

        Rect modelRect = new(bar.xMax - 280f, bar.y, 280f, bar.height);
        Rect examplesRect = new(modelRect.x - 8f - 120f, bar.y, 120f, bar.height);
        if (Widgets.ButtonText(examplesRect, "RimLLM_DecisionTestExamples".Translate() + " ▾"))
        {
            OpenExamplesMenu();
        }
        if (Widgets.ButtonText(modelRect, ModelButtonLabel()))
        {
            OpenModelMenu();
        }
    }

    private static void DrawModeTab(ref float x, Rect bar, DecisionTestMode mode, string labelKey, string wireName)
    {
        Rect rect = new(x, bar.y, 130f, bar.height);
        x += rect.width + 4f;
        RimLLMUIStyle.DrawSelectableFrame(rect, _form.Mode == mode);
        using (RimLLMUIStyle.With(TextAnchor.MiddleCenter, wordWrap: false))
        {
            Widgets.Label(rect, labelKey.Translate().ToString() + "  <color=#888888>" + wireName + "</color>");
        }
        if (Widgets.ButtonInvisible(rect) && _form.Mode != mode)
        {
            _form.Mode = mode;
            EnsureMinimumRows();
            ClearResult();
        }
    }

    private static void EnsureMinimumRows()
    {
        while (_form.Options.Count < 2) _form.Options.Add(new DecisionTestOption());
        while (_form.Levels.Count < 2) _form.Levels.Add("");
    }

    private static void OpenExamplesMenu()
    {
        var options = new List<FloatMenuOption>();
        foreach (DecisionTestMode mode in new[] { DecisionTestMode.Noul, DecisionTestMode.Choice, DecisionTestMode.Score })
        {
            string modeName = ModeLabel(mode);
            foreach (DecisionTestPreset preset in DecisionTestPresets.ForMode(mode))
            {
                DecisionTestPreset captured = preset;
                options.Add(new FloatMenuOption(
                    $"[{modeName}] " + $"RimLLM_DecisionPreset_{preset.Id}".Translate(),
                    () =>
                    {
                        _form = captured.Create();
                        EnsureMinimumRows();
                        ClearResult();
                    }));
            }
        }
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private static string ModelButtonLabel()
    {
        string? pinned = EffectiveModelOverride(_modelOverride, _modelOverrideProvider, Settings.DecisionProvider);
        if (!string.IsNullOrEmpty(pinned)) return pinned;
        string current = Settings.GetDecisionModel(Settings.DecisionProvider);
        return string.IsNullOrWhiteSpace(current)
            ? "RimLLM_DecisionTestModelNone".Translate().ToString()
            : "RimLLM_DecisionTestModelDefault".Translate(current).ToString();
    }

    private static void OpenModelMenu()
    {
        var options = new List<FloatMenuOption>
        {
            new("RimLLM_DecisionTestModelDefault".Translate(
                Settings.GetDecisionModel(Settings.DecisionProvider)), () => _modelOverride = null),
        };
        List<string> models = Settings.GetModelList(RimLLMDecisionService.GetModelListKey(Settings.DecisionProvider));
        foreach (string model in models)
        {
            string captured = model;
            options.Add(new FloatMenuOption(captured, () =>
            {
                _modelOverride = captured;
                _modelOverrideProvider = Settings.DecisionProvider;
            }));
        }
        if (models.Count == 0)
        {
            options.Add(new FloatMenuOption("RimLLM_DecisionNoModelList".Translate(), action: null));
        }
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private static float DrawQuestionColumn(Rect column)
    {
        float y = DrawColumnHeader(column, "RimLLM_DecisionTestQuestionHeader", "RimLLM_DecisionTestForm", ref _questionJsonView);
        if (_questionJsonView)
        {
            Rect jsonRect = new(column.x, y, column.width, JsonHeight);
            DrawJsonBlock(jsonRect, GetRequestJson(), ref _questionJsonScroll);
            y = jsonRect.yMax;
        }
        else
        {
            y = DrawForm(column.x, y, column.width);
        }

        y += FieldGap;
        DrawRunRow(new Rect(column.x, y, column.width, RowHeight));
        return y + RowHeight - column.y;
    }

    private static float DrawColumnHeader(Rect column, string titleKey, string firstViewKey, ref bool secondView)
    {
        Rect row = new(column.x, column.y, column.width, 26f);
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Tiny))
        {
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(row, titleKey.Translate());
            GUI.color = Color.white;
        }

        Rect jsonRect = new(row.xMax - 70f, row.y, 70f, row.height);
        Rect firstRect = new(jsonRect.x - 74f, row.y, 70f, row.height);
        if (DrawToggleButton(firstRect, firstViewKey.Translate(), !secondView)) secondView = false;
        if (DrawToggleButton(jsonRect, "JSON", secondView)) secondView = true;
        return row.yMax + 6f;
    }

    private static bool DrawToggleButton(Rect rect, string label, bool selected)
    {
        RimLLMUIStyle.DrawSelectableFrame(rect, selected);
        using (RimLLMUIStyle.With(TextAnchor.MiddleCenter, GameFont.Tiny))
        {
            Widgets.Label(rect, label);
        }
        return Widgets.ButtonInvisible(rect);
    }

    private static float DrawForm(float x, float y, float width)
    {
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft))
        {
            Widgets.Label(new Rect(x, y, width, 26f), $"RimLLM_DecisionTestMode{_form.Mode}Desc".Translate());
        }
        y += 30f;

        y = DrawFieldTitle(x, y, width, "RimLLM_DecisionTestState", "RimLLM_DecisionTestStateHint");
        _form.State = Widgets.TextArea(new Rect(x, y, width, StateHeight), _form.State, readOnly: false);
        y += StateHeight + FieldGap;

        y = DrawFieldTitle(x, y, width, "RimLLM_DecisionTestQuestion", "RimLLM_DecisionTestQuestionHint");
        _form.Question = Widgets.TextArea(new Rect(x, y, width, QuestionHeight), _form.Question, readOnly: false);
        y += QuestionHeight + FieldGap;

        return _form.Mode switch
        {
            DecisionTestMode.Noul => DrawNoulCriteria(x, y, width),
            DecisionTestMode.Choice => DrawChoiceOptions(x, y, width),
            _ => DrawScoreLevels(x, y, width),
        };
    }

    private static float DrawFieldTitle(float x, float y, float width, string titleKey, string hintKey)
    {
        Widgets.Label(new Rect(x, y, width, 24f), titleKey.Translate());
        y += 22f;
        using (RimLLMUIStyle.With(font: GameFont.Tiny))
        {
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(new Rect(x, y, width, 20f), hintKey.Translate());
            GUI.color = Color.white;
        }
        return y + 22f;
    }

    private static float DrawNoulCriteria(float x, float y, float width)
    {
        y = DrawFieldTitle(x, y, width, "RimLLM_DecisionTestCriteria", "RimLLM_DecisionTestCriteriaHint");
        float half = (width - 10f) / 2f;
        _form.WhenYes = DrawCriteriaBox(new Rect(x, y, half, CriteriaHeight), "RimLLM_DecisionTestWhenYes", RimLLMUIStyle.StatusGreen, _form.WhenYes);
        _form.WhenNo = DrawCriteriaBox(new Rect(x + half + 10f, y, half, CriteriaHeight), "RimLLM_DecisionTestWhenNo", RimLLMUIStyle.Danger, _form.WhenNo);
        return y + 20f + CriteriaHeight;
    }

    private static string DrawCriteriaBox(Rect rect, string labelKey, Color color, string value)
    {
        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Tiny))
        {
            GUI.color = color;
            Widgets.Label(new Rect(rect.x, rect.y, rect.width, 20f), "● " + labelKey.Translate());
            GUI.color = Color.white;
        }
        Rect boxRect = new(rect.x, rect.y + 20f, rect.width, rect.height);
        string result = Widgets.TextArea(boxRect, value, readOnly: false);
        GUI.color = color;
        Widgets.DrawBox(boxRect, 1);
        GUI.color = Color.white;
        return result;
    }

    private static float DrawChoiceOptions(float x, float y, float width)
    {
        y = DrawFieldTitle(x, y, width, "RimLLM_DecisionTestOptions", "RimLLM_DecisionTestOptionsHint");
        float labelWidth = Mathf.Floor(width * 0.32f);
        float descWidth = width - labelWidth - RemoveButtonWidth - 12f;
        using (RimLLMUIStyle.With(font: GameFont.Tiny))
        {
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(new Rect(x, y, labelWidth, 18f), "RimLLM_DecisionTestOptionLabel".Translate());
            Widgets.Label(new Rect(x + labelWidth + 6f, y, descWidth, 18f), "RimLLM_DecisionTestOptionDesc".Translate());
            GUI.color = Color.white;
        }
        y += 20f;

        int removeIndex = -1;
        for (int i = 0; i < _form.Options.Count; i++)
        {
            DecisionTestOption option = _form.Options[i];
            option.Label = Widgets.TextField(new Rect(x, y, labelWidth, 28f), option.Label);
            option.Description = Widgets.TextField(new Rect(x + labelWidth + 6f, y, descWidth, 28f), option.Description);
            if (Widgets.ButtonText(new Rect(x + width - RemoveButtonWidth, y, RemoveButtonWidth, 28f), "×")) removeIndex = i;
            y += 32f;
        }
        if (removeIndex >= 0) _form.Options.RemoveAt(removeIndex);

        if (Widgets.ButtonText(new Rect(x, y, 150f, 26f), "RimLLM_DecisionTestAddOption".Translate()))
        {
            _form.Options.Add(new DecisionTestOption());
        }
        return y + 26f;
    }

    private static float DrawScoreLevels(float x, float y, float width)
    {
        y = DrawFieldTitle(x, y, width, "RimLLM_DecisionTestLevels", "RimLLM_DecisionTestLevelsHint");
        const float indexWidth = 24f;
        float descWidth = width - indexWidth - RemoveButtonWidth - 12f;

        int removeIndex = -1;
        for (int i = 0; i < _form.Levels.Count; i++)
        {
            using (RimLLMUIStyle.With(TextAnchor.MiddleCenter))
            {
                GUI.color = RimLLMUIStyle.Muted;
                Widgets.Label(new Rect(x, y, indexWidth, 28f), i.ToString(CultureInfo.InvariantCulture));
                GUI.color = Color.white;
            }
            _form.Levels[i] = Widgets.TextField(new Rect(x + indexWidth + 6f, y, descWidth, 28f), _form.Levels[i]);
            if (Widgets.ButtonText(new Rect(x + width - RemoveButtonWidth, y, RemoveButtonWidth, 28f), "×")) removeIndex = i;
            y += 32f;
        }
        if (removeIndex >= 0) _form.Levels.RemoveAt(removeIndex);

        if (Widgets.ButtonText(new Rect(x, y, 150f, 26f), "RimLLM_DecisionTestAddLevel".Translate()))
        {
            _form.Levels.Add("");
        }
        return y + 26f;
    }

    private static void DrawRunRow(Rect row)
    {
        Rect buttonRect = new(row.xMax - 200f, row.y, 200f, row.height);
        if (_running)
        {
            GUI.color = new Color(0.95f, 0.35f, 0.35f);
            if (Widgets.ButtonText(buttonRect, "RimLLM_ChatStop".Translate())) CancelRun();
            GUI.color = Color.white;
        }
        else if (Widgets.ButtonText(buttonRect, "RimLLM_DecisionTestRun".Translate() + "  (Ctrl+Enter)"))
        {
            StartRun();
        }
    }

    private static void DrawResultColumn(Rect column)
    {
        float y = DrawColumnHeader(column, "RimLLM_DecisionTestResultHeader", "RimLLM_DecisionTestPreview", ref _resultJsonView);
        Rect box = new(column.x, y, column.width, column.yMax - y);
        Widgets.DrawMenuSection(box);
        Rect inner = box.ContractedBy(12f);

        if (_running)
        {
            int dotCount = 1 + (int)(Time.realtimeSinceStartup * 2.5f) % 3;
            DrawCentered(inner, "RimLLM_DecisionTestRunning".Translate() + new string('.', dotCount), null);
        }
        else if (_error != null)
        {
            GUI.color = RimLLMUIStyle.Danger;
            Widgets.Label(inner, _error);
            GUI.color = Color.white;
        }
        else if (_outcome == null)
        {
            DrawCentered(inner, "RimLLM_DecisionTestEmpty".Translate(), "RimLLM_DecisionTestEmptyHint".Translate());
        }
        else if (_resultJsonView)
        {
            DrawJsonBlock(inner, _outcome.ResponseJson, ref _resultJsonScroll);
        }
        else
        {
            DrawOutcome(inner, _outcome);
        }
    }

    private static void DrawCentered(Rect rect, string title, string? hint)
    {
        using (RimLLMUIStyle.With(TextAnchor.MiddleCenter))
        {
            Widgets.Label(new Rect(rect.x, rect.center.y - 26f, rect.width, 26f), title);
        }
        if (hint == null) return;
        using (RimLLMUIStyle.With(TextAnchor.MiddleCenter, GameFont.Tiny))
        {
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(new Rect(rect.x, rect.center.y + 2f, rect.width, 22f), hint);
            GUI.color = Color.white;
        }
    }

    private static void DrawOutcome(Rect rect, DecisionTestOutcome outcome)
    {
        float y = rect.y;
        string headline;
        string detail;
        Color headlineColor = RimLLMUIStyle.Gold;
        List<DecisionTestBar> bars = outcome.Bars;
        switch (outcome.Mode)
        {
            case DecisionTestMode.Noul:
                bool yes = outcome.Primary >= 0.5;
                headline = (yes ? "RimLLM_DecisionTestYes" : "RimLLM_DecisionTestNo").Translate();
                headlineColor = yes ? RimLLMUIStyle.StatusGreen : RimLLMUIStyle.Danger;
                detail = "RimLLM_DecisionTestYesProbability".Translate(((float)outcome.Primary).ToStringPercent("F1"));
                bars =
                [
                    new("RimLLM_DecisionTestYes".Translate(), outcome.Primary, yes),
                    new("RimLLM_DecisionTestNo".Translate(), 1 - outcome.Primary, !yes),
                ];
                break;
            case DecisionTestMode.Choice:
                headline = outcome.TopLabel;
                detail = "RimLLM_DecisionTestConfidence".Translate(((float)outcome.Primary).ToStringPercent("F1"));
                break;
            default:
                headline = "RimLLM_DecisionTestScoreValue".Translate(outcome.Score.ToString("F2", CultureInfo.InvariantCulture), outcome.LevelCount - 1);
                detail = outcome.TopLabel + " · " + "RimLLM_DecisionTestConfidence".Translate(((float)outcome.Primary).ToStringPercent("F1"));
                break;
        }

        using (RimLLMUIStyle.With(TextAnchor.MiddleLeft, GameFont.Medium))
        {
            GUI.color = headlineColor;
            Widgets.Label(new Rect(rect.x, y, rect.width, 34f), headline);
            GUI.color = Color.white;
        }
        y += 36f;
        Widgets.Label(new Rect(rect.x, y, rect.width, 24f), detail);
        y += 32f;

        foreach (DecisionTestBar bar in bars)
        {
            Rect barRect = new(rect.x, y, rect.width, 24f);
            RimLLMUIStyle.DrawRatioBar(
                barRect,
                Mathf.Clamp01((float)bar.Probability),
                RimLLMUIStyle.BarTrack,
                bar.Top ? RimLLMUIStyle.BarFillSuccess : RimLLMUIStyle.BarFillCache,
                $"{bar.Label}   {((float)bar.Probability).ToStringPercent("F1")}");
            y += 30f;
        }

        using (RimLLMUIStyle.With(TextAnchor.LowerLeft, GameFont.Tiny))
        {
            GUI.color = RimLLMUIStyle.Muted;
            Widgets.Label(
                new Rect(rect.x, rect.yMax - 20f, rect.width, 20f),
                "RimLLM_DecisionTestMeta".Translate(
                    outcome.Model,
                    outcome.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?",
                    outcome.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "?",
                    outcome.ElapsedMs));
            GUI.color = Color.white;
        }
    }

    private static void DrawJsonBlock(Rect rect, string json, ref Vector2 scroll)
    {
        Rect copyRect = new(rect.xMax - 110f, rect.y, 110f, 24f);
        if (Widgets.ButtonText(copyRect, "RimLLM_DecisionTestCopyJson".Translate()))
        {
            GUIUtility.systemCopyBuffer = json;
            Messages.Message("RimLLM_CopiedToClipboard".Translate("JSON"), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        Rect outRect = new(rect.x, copyRect.yMax + 4f, rect.width, rect.yMax - copyRect.yMax - 4f);
        Widgets.DrawBoxSolid(outRect, RimLLMUIStyle.PanelFill);
        using (RimLLMUIStyle.With(TextAnchor.UpperLeft, GameFont.Tiny))
        {
            float viewWidth = outRect.width - 20f;
            float viewHeight = Mathf.Max(outRect.height, Text.CalcHeight(json, viewWidth) + 8f);
            Widgets.BeginScrollView(outRect, ref scroll, new Rect(0f, 0f, viewWidth, viewHeight));
            Widgets.Label(new Rect(4f, 4f, viewWidth - 4f, viewHeight), json);
            Widgets.EndScrollView();
        }
    }

    private static string GetRequestJson()
    {
        string key = string.Join("\u001f",
            _form.Mode, _form.State, _form.Question, _form.WhenYes, _form.WhenNo,
            string.Join("\u001e", _form.Options.ConvertAll(o => o.Label + "\u001d" + o.Description)),
            string.Join("\u001e", _form.Levels));
        if (key == _requestJsonKey) return _requestJson;

        _requestJsonKey = key;
        try
        {
            _requestJson = _form.BuildRequestJson();
        }
        catch (Exception ex)
        {
            // 表單還沒填完（例如評分少於兩級）時 SDK 會拒絕建題，預覽改顯示原因。
            _requestJson = ex.Message;
        }
        return _requestJson;
    }

    private static string ModeLabel(DecisionTestMode mode)
    {
        return $"RimLLM_DecisionTestMode{mode}".Translate();
    }

    private static void ClearResult()
    {
        if (_running) CancelRun();
        _outcome = null;
        _error = null;
    }

    private static void StartRun()
    {
        string? invalidKey = _form.Validate();
        if (invalidKey != null)
        {
            _outcome = null;
            _error = invalidKey.Translate();
            return;
        }

        DecisionTestForm snapshot = _form.Clone();
        QuestionSet plan = snapshot.BuildPlan();
        string? model = EffectiveModelOverride(_modelOverride, _modelOverrideProvider, Settings.DecisionProvider);

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;
        long generation = ++_generation;
        _running = true;
        _outcome = null;
        _error = null;

        _ = Task.Run(async () =>
        {
            DecisionTestOutcome? outcome = null;
            string? failure = null;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                QuestionSetResult result = await RimLLMProvider
                    .CreateDecisionService(ServiceConsumerList.DebugChatModId)
                    .EvaluateAsync(snapshot.State.Trim(), plan, model, cts.Token)
                    .ConfigureAwait(false);
                outcome = DecisionTestOutcome.FromResult(snapshot, result, stopwatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = RimLLMLog.SanitizeForLog(ex.Message, 300) ?? string.Empty;
            }

            CompleteRun(generation, outcome, failure);
        }, cts.Token);
    }

    /// <summary>手動選的模型只對當時的供應商有效；玩家換了決策供應商就回到預設模型。</summary>
    internal static string? EffectiveModelOverride(string? model, string? pickedForProvider, string currentProvider)
    {
        return string.Equals(pickedForProvider, currentProvider, StringComparison.Ordinal) ? model : null;
    }

    private static void CompleteRun(long generation, DecisionTestOutcome? outcome, string? failure)
    {
        RimLLMDispatcher.EnqueueOnMainThread(() =>
        {
            if (generation != _generation) return;
            _running = false;
            _outcome = outcome;
            _error = failure == null ? null : "RimLLM_DecisionTestFailed".Translate(failure).ToString();
        });
    }

    private static void CancelRun()
    {
        _cts?.Cancel();
        _generation++;
        _running = false;
        _error = "RimLLM_DecisionTestCancelled".Translate();
    }
}
