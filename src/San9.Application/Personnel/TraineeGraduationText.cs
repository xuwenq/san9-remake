using San9.Core.Simulation;

namespace San9.Application.Personnel;

/// <summary>
/// The graduation biography (RE-0149 §完成与正式人物: 生成含方针、能力提升、熟练度与事件史等的列传摘要). Facts come from
/// <see cref="TraineeGraduationSummary"/>; the words are display data, so they live here and never in the record.
/// Kept deliberately plain: the original prints a short paragraph, not a narrative.
/// </summary>
internal static class TraineeGraduationText
{
    /// <summary>Qualitative descriptions of the three training policies.</summary>
    private static readonly string[] Policies = ["随师兼习文武", "从师严训，勤苦不辍", "随师潜研兵法"];

    internal static string Describe(TraineeGraduationSummary summary, IEnumerable<int> mastered)
    {
        var text = new System.Text.StringBuilder("自军中拔擢，");
        text.Append(Policies[Math.Clamp(summary.Policy, 0, Policies.Length - 1)]).Append('。');
        text.Append(OfficerBiographyText.Strengths(summary.Abilities));
        string tactics = OfficerBiographyText.Tactics(mastered.Order());
        if (tactics.Length > 0) text.Append(tactics);
        else if (summary.Tactics > 0) text.Append("曾习兵法，出师后随军效力。");
        if (summary.History.Contains(5)) text.Append("师长见其有进，留而再加磨砺。");
        return text.ToString();
    }
}
