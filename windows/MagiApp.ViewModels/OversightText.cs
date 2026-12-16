using MagiEngine.Model;
using MagiEngine.V6;
using static MagiEngine.V6.OversightCheck;

namespace MagiApp.ViewModels;

/// <summary>人が見落としやすい点（<see cref="OversightCheck"/>）の文。分析タブ②の段（Android 3.727.149・152）。Kotlin <c>AiInput.oversightLines</c>。</summary>
public static class OversightText
{
    public const string Heading = "人が見落としやすい点（決まりの外）";
    public const string None = "連勤・回数の差・土日の休み・1日だけの休み・人数の少ない日・スキルグループの不在に、目立つ偏りはありません";

    public static IReadOnlyList<string> Lines(MagiState st, IReadOnlyList<Finding> found)
    {
        var lines = new List<string>();
        foreach (var f in found)
        {
            int[] staff = f switch
            {
                LongRun r => new[] { r.Staff },
                ShiftSpread r => new[] { r.Most, r.Least },
                FewWeekendsOff r => new[] { r.Staff },
                ScatteredOff r => new[] { r.Staff },
                _ => Array.Empty<int>(),
            };
            if (staff.Any(i => i < 0 || i >= st.StaffList.Count)) continue;
            string Who(int i) => st.StaffList[i].Name;
            string? line = f switch
            {
                LongRun r => $"最長の連勤: {Who(r.Staff)}さん {r.Days}日（{DayText.Range(st.StartDate, r.From, r.From + r.Days - 1)}）。全員の中央値は {r.Median}日",
                ShiftSpread r when r.Shift >= 0 && r.Shift < st.Shifts.Count =>
                    $"{st.Shifts[r.Shift].Kigou} の回数の差: {Who(r.Most)}さん {r.MostCount}回・{Who(r.Least)}さん {r.LeastCount}回（担当できる人の中で）",
                FewWeekendsOff r => $"土日の休みが少ない: {Who(r.Staff)}さん {r.Count}日（全員の中央値 {r.Median}日）",
                ScatteredOff r => $"1日だけの休みが多い: {Who(r.Staff)}さん {r.Count}回（全員の中央値 {r.Median}回）",
                ThinDay r => $"勤務の人数が少ない日: {DayText.Full(st.StartDate, r.Day)} {r.Working}人（日ごとの中央値 {r.Median}人）",
                SkillGap r when r.Skill >= 0 && r.Skill < st.SkillGroups.Count =>
                    $"スキルグループ「{st.SkillGroups[r.Skill].Name}」が誰も勤務していない日: "
                    + string.Join("・", r.Days.Take(5).Select(d => DayText.Short(st.StartDate, d))) + (r.Days.Count > 5 ? " ほか" : "") + $"（{r.Days.Count}日）",
                _ => null,
            };
            if (line is not null) lines.Add(line);
        }
        return lines;
    }
}

public sealed partial class MagiViewModel
{
    /// <summary>人が見落としやすい点（分析タブ）: 今の勤務表から計算する。読み込み前・勤務表が無いときは null。</summary>
    public IReadOnlyList<string>? OversightLines()
    {
        if (_state is not { } st || Ui.Schedule.Count == 0) return null;
        var sched = Ui.Schedule.Select(r => r.ToArray()).ToArray();
        return OversightText.Lines(st, OversightCheck.Find(st, sched));
    }
}
