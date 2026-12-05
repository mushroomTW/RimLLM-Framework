using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TypeSafeAI;
using TypeSafeAI.Json;

namespace RimLLM_Framework.Mod;

internal enum DecisionTestMode
{
    Noul,
    Choice,
    Score,
}

internal sealed class DecisionTestOption
{
    public string Label = "";
    public string Description = "";
}

/// <summary>決策測試頁的表單內容；不依賴 Unity，方便單元測試建出的決策計畫。</summary>
internal sealed class DecisionTestForm
{
    internal const string QuestionId = "q";

    public DecisionTestMode Mode;
    public string State = "";
    public string Question = "";
    public string WhenYes = "";
    public string WhenNo = "";
    public List<DecisionTestOption> Options = [];
    public List<string> Levels = [];

    /// <summary>回傳未通過檢查的翻譯鍵；可以送出時回傳 null。</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(State)) return "RimLLM_DecisionTestNeedState";
        if (string.IsNullOrWhiteSpace(Question)) return "RimLLM_DecisionTestNeedQuestion";
        return Mode switch
        {
            DecisionTestMode.Choice when !HasDistinctLabels() => "RimLLM_DecisionTestNeedOptions",
            DecisionTestMode.Score when FilledLevels().Count < 2 => "RimLLM_DecisionTestNeedLevels",
            _ => null,
        };
    }

    public QuestionSet BuildPlan()
    {
        var plan = new QuestionSet();
        string question = Question.Trim();
        switch (Mode)
        {
            case DecisionTestMode.Noul:
                plan.Noul(question, OptionalContent(WhenYes), OptionalContent(WhenNo), QuestionId);
                break;
            case DecisionTestMode.Choice:
                var criteria = new Dictionary<string, TypeSafeContent?>(StringComparer.Ordinal);
                foreach (DecisionTestOption option in Options)
                {
                    string label = option.Label.Trim();
                    if (label.Length > 0)
                    {
                        criteria[label] = OptionalContent(option.Description);
                    }
                }
                plan.Choice(question, criteria, QuestionId);
                break;
            default:
                plan.Score(question, FilledLevels(), QuestionId);
                break;
        }
        return plan;
    }

    /// <summary>給玩家看的請求預覽：狀態加上 SDK 序列化後的問題，不是逐字的線上格式。</summary>
    public string BuildRequestJson()
    {
        var root = new JsonObject
        {
            ["state"] = State,
            ["questions"] = JsonSerializer.SerializeToNode<IReadOnlyDictionary<string, Question>>(
                BuildPlan(), TypeSafeJsonDefaults.ContentSerializerOptions),
        };
        return ToIndentedJson(root);
    }

    public List<string> FilledLevels()
    {
        return Levels.Select(level => level.Trim()).Where(level => level.Length > 0).ToList();
    }

    public DecisionTestForm Clone()
    {
        return new DecisionTestForm
        {
            Mode = Mode,
            State = State,
            Question = Question,
            WhenYes = WhenYes,
            WhenNo = WhenNo,
            Options = Options.Select(o => new DecisionTestOption { Label = o.Label, Description = o.Description }).ToList(),
            Levels = [.. Levels],
        };
    }

    internal static string ToIndentedJson(JsonNode? node)
    {
        if (node == null) return "null";
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            // 預覽給人讀，中文不要轉成 \uXXXX。
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            node.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private bool HasDistinctLabels()
    {
        List<string> labels = Options.Select(o => o.Label.Trim()).Where(label => label.Length > 0).ToList();
        return labels.Count >= 2 && labels.Distinct(StringComparer.Ordinal).Count() == labels.Count;
    }

    private static TypeSafeContent? OptionalContent(string text)
    {
        return string.IsNullOrWhiteSpace(text) ? null : (TypeSafeContent?)TypeSafeContent.FromText(text.Trim());
    }
}

internal sealed record DecisionTestBar(string Label, double Probability, bool Top);

/// <summary>一次決策的結果快照；在背景執行緒建好，主執行緒只負責畫。</summary>
internal sealed class DecisionTestOutcome
{
    public required DecisionTestMode Mode { get; init; }
    /// <summary>Noul 的「是」機率；Choice／Score 為信心度。</summary>
    public required double Primary { get; init; }
    public double Score { get; init; }
    public int LevelCount { get; init; }
    public string TopLabel { get; init; } = "";
    public required List<DecisionTestBar> Bars { get; init; }
    public required string ResponseJson { get; init; }
    public required string Model { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public long ElapsedMs { get; init; }

    public static DecisionTestOutcome FromResult(DecisionTestForm form, QuestionSetResult result, long elapsedMs)
    {
        Answer answer = result[DecisionTestForm.QuestionId];
        string json = DecisionTestForm.ToIndentedJson(
            JsonSerializer.SerializeToNode(result.Response, TypeSafeJsonDefaults.ContentSerializerOptions));

        double primary;
        double score = 0;
        int levelCount = 0;
        string topLabel = "";
        var bars = new List<DecisionTestBar>();
        switch (form.Mode)
        {
            case DecisionTestMode.Noul:
                primary = answer.AsNoul().Probability;
                break;
            case DecisionTestMode.Choice:
                ChoiceAnswer choice = answer.AsChoice();
                primary = choice.Confidence;
                topLabel = choice.Choice;
                foreach (KeyValuePair<string, double> entry in choice.Ranked())
                {
                    bars.Add(new DecisionTestBar(entry.Key, entry.Value, entry.Key == choice.Choice));
                }
                break;
            default:
                ScoreAnswer rating = answer.AsScore();
                List<string> sentLevels = form.FilledLevels();
                primary = rating.Confidence;
                score = rating.Score;
                levelCount = sentLevels.Count;
                topLabel = rating.MostLikelyLevel < sentLevels.Count ? sentLevels[rating.MostLikelyLevel] : "";
                for (int i = 0; i < sentLevels.Count; i++)
                {
                    bars.Add(new DecisionTestBar($"{i} · {sentLevels[i]}", rating.ProbabilityOf(i), i == rating.MostLikelyLevel));
                }
                break;
        }

        return new DecisionTestOutcome
        {
            Mode = form.Mode,
            Primary = primary,
            Score = score,
            LevelCount = levelCount,
            TopLabel = topLabel,
            Bars = bars,
            ResponseJson = json,
            Model = result.Model ?? "",
            InputTokens = result.Usage?.InputTokens,
            OutputTokens = result.Usage?.OutputTokens,
            ElapsedMs = elapsedMs,
        };
    }
}
