using System.Text.Json;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using RimLLM_Framework.Mod;
using TypeSafeAI;

namespace RimLLM_Framework.Tests;

[TestFixture]
public class DecisionTestFormTests
{
    [Test]
    public void Presets_AreValidAndBuildOneQuestionOfTheirMode()
    {
        foreach (DecisionTestPreset preset in DecisionTestPresets.All)
        {
            DecisionTestForm form = preset.Create();
            ClassicAssert.IsNull(form.Validate(), preset.Id);

            QuestionSet plan = form.BuildPlan();
            ClassicAssert.AreEqual(1, plan.Count, preset.Id);
            Question question = plan[DecisionTestForm.QuestionId];
            switch (form.Mode)
            {
                case DecisionTestMode.Noul: ClassicAssert.IsInstanceOf<NoulQuestion>(question, preset.Id); break;
                case DecisionTestMode.Choice: ClassicAssert.IsInstanceOf<ChoiceQuestion>(question, preset.Id); break;
                default: ClassicAssert.IsInstanceOf<ScoreQuestion>(question, preset.Id); break;
            }
        }
    }

    [Test]
    public void Validate_ReportsMissingOrDuplicateInput()
    {
        var form = new DecisionTestForm { Mode = DecisionTestMode.Noul, Question = "q" };
        ClassicAssert.AreEqual("RimLLM_DecisionTestNeedState", form.Validate());

        form.State = "s";
        form.Question = " ";
        ClassicAssert.AreEqual("RimLLM_DecisionTestNeedQuestion", form.Validate());

        form.Question = "q";
        form.Mode = DecisionTestMode.Choice;
        form.Options = [new() { Label = "A" }, new() { Label = " A " }, new() { Label = "" }];
        ClassicAssert.AreEqual("RimLLM_DecisionTestNeedOptions", form.Validate());

        form.Mode = DecisionTestMode.Score;
        form.Levels = ["low", "  "];
        ClassicAssert.AreEqual("RimLLM_DecisionTestNeedLevels", form.Validate());
    }

    [Test]
    public void BuildPlan_SkipsBlankRowsAndTrims()
    {
        var form = new DecisionTestForm
        {
            Mode = DecisionTestMode.Choice,
            State = "s",
            Question = "q",
            Options = [new() { Label = " Fire ", Description = "" }, new() { Label = "" }, new() { Label = "Raid", Description = "d" }],
        };

        var question = (ChoiceQuestion)form.BuildPlan()[DecisionTestForm.QuestionId];

        CollectionAssert.AreEqual(new[] { "Fire", "Raid" }, question.Labels);
        ClassicAssert.IsNull(question.Criteria["Fire"]);
    }

    [Test]
    public void EffectiveModelOverride_DropsModelPickedForAnotherProvider()
    {
        ClassicAssert.AreEqual("m", DecisionTestDrawer.EffectiveModelOverride("m", "OpenRouter", "OpenRouter"));
        ClassicAssert.IsNull(DecisionTestDrawer.EffectiveModelOverride("m", "OpenRouter", "TypeSafe"));
        ClassicAssert.IsNull(DecisionTestDrawer.EffectiveModelOverride(model: null, pickedForProvider: null, "TypeSafe"));
    }

    [Test]
    public void BuildRequestJson_IsIndentedAndKeepsNonAsciiText()
    {
        var form = new DecisionTestForm { Mode = DecisionTestMode.Noul, State = "殖民地", Question = "撤退？" };

        string json = form.BuildRequestJson();

        StringAssert.Contains("殖民地", json);
        StringAssert.Contains("\n", json);
        using JsonDocument doc = JsonDocument.Parse(json);
        ClassicAssert.IsTrue(doc.RootElement.GetProperty("questions").TryGetProperty(DecisionTestForm.QuestionId, out _));
    }
}
