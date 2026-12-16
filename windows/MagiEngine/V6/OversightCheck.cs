using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 人が見落としやすい点（Android 3.727.149）: 採点の外で、勤務表を人が見たときに気づきにくい偏りを数える。読むだけ・採点に入れない。
/// しきい値は置かず、項目ごとに「いちばん外れた人・日」を全体の中央値と並べて返す（中央値と同じなら返さない）。
/// 勤務＝休以外で、どこかの日に必要人数があるシフト（有給など人数の無いシフトは休みと同じに数える）。Kotlin <c>OversightCheck</c>。
/// </summary>
public static class OversightCheck
{
    public abstract record Finding;
    /// <summary>最長の連勤（From から Days 日）。</summary>
    public sealed record LongRun(int Staff, int Days, int From, int Median) : Finding;
    /// <summary>シフト Shift の回数が担当できる人の中でいちばん多い人と少ない人。</summary>
    public sealed record ShiftSpread(int Shift, int Most, int MostCount, int Least, int LeastCount) : Finding;
    /// <summary>土日の休みがいちばん少ない人。</summary>
    public sealed record FewWeekendsOff(int Staff, int Count, int Median) : Finding;
    /// <summary>前後を勤務に挟まれた 1 日だけの休みがいちばん多い人。</summary>
    public sealed record ScatteredOff(int Staff, int Count, int Median) : Finding;
    /// <summary>勤務の人数がいちばん少ない日。</summary>
    public sealed record ThinDay(int Day, int Working, int Median) : Finding;
    /// <summary>スキルグループ Skill の誰も勤務していない日。</summary>
    public sealed record SkillGap(int Skill, IReadOnlyList<int> Days) : Finding
    {
        public bool Equals(SkillGap? o) => o is not null && Skill == o.Skill && Days.SequenceEqual(o.Days);
        public override int GetHashCode() => HashCode.Combine(Skill, Days.Count);
    }

    public static IReadOnlyList<Finding> Find(MagiState st, int[][] sched)
    {
        var p = ScheduleUtil.CachedProblem(st);
        int s = sched.Length, t = st.DayCount;
        if (s == 0 || t == 0) return Array.Empty<Finding>();
        var work = new bool[st.Shifts.Count];
        for (int k = 0; k < work.Length; k++)
            work[k] = k != p.RestIdx && k < p.Need1.Length && p.Need1[k].Any(v => v > 0);
        bool Works(int i, int j) => j < sched[i].Length && sched[i][j] >= 0 && sched[i][j] < work.Length && work[sched[i][j]];
        var outList = new List<Finding>();

        var runs = new int[s]; var runFrom = new int[s];
        for (int i = 0; i < s; i++)
        {
            int len = 0;
            for (int j = 0; j < t; j++)
            {
                len = Works(i, j) ? len + 1 : 0;
                if (len > runs[i]) { runs[i] = len; runFrom[i] = j - len + 1; }
            }
        }
        { int i = MaxAt(runs); if (runs[i] > Median(runs)) outList.Add(new LongRun(i, runs[i], runFrom[i], Median(runs))); }

        ShiftSpread? best = null;
        for (int k = 0; k < work.Length; k++)
        {
            if (!work[k]) continue;
            var able = Enumerable.Range(0, s).Where(i => i < p.CanDoHas.Length && k < p.CanDoHas[i].Length && p.CanDoHas[i][k]).ToList();
            if (able.Count < 2) continue;
            var cnt = able.ToDictionary(i => i, i => Enumerable.Range(0, t).Count(j => j < sched[i].Length && sched[i][j] == k));
            int most = able[0], least = able[0];
            foreach (var i in able) { if (cnt[i] > cnt[most]) most = i; if (cnt[i] < cnt[least]) least = i; }
            int gap = cnt[most] - cnt[least];
            if (gap > 1 && gap > (best is null ? 0 : best.MostCount - best.LeastCount)) best = new ShiftSpread(k, most, cnt[most], least, cnt[least]);
        }
        if (best is not null) outList.Add(best);

        if (DateOnly.TryParseExact(st.StartDate, "yyyy-MM-dd", out var start))
        {
            var weekend = Enumerable.Range(0, t).Where(j => start.AddDays(j).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday).ToList();
            if (weekend.Count > 0)
            {
                var off = new int[s];
                for (int i = 0; i < s; i++) off[i] = weekend.Count(j => !Works(i, j));
                int i0 = MinAt(off); if (off[i0] < Median(off)) outList.Add(new FewWeekendsOff(i0, off[i0], Median(off)));
            }
        }

        var single = new int[s];
        for (int i = 0; i < s; i++) for (int j = 1; j < t - 1; j++) if (!Works(i, j) && Works(i, j - 1) && Works(i, j + 1)) single[i]++;
        { int i = MaxAt(single); if (single[i] > Median(single)) outList.Add(new ScatteredOff(i, single[i], Median(single))); }

        var per = new int[t];
        for (int j = 0; j < t; j++) for (int i = 0; i < s; i++) if (Works(i, j)) per[j]++;
        { int j = MinAt(per); if (per[j] < Median(per)) outList.Add(new ThinDay(j, per[j], Median(per))); }

        for (int g = 0; g < st.SkillGroups.Count; g++)
        {
            var members = Enumerable.Range(0, s).Where(i => i < st.StaffList.Count && st.StaffList[i].SkillIdx == g).ToList();
            if (members.Count == 0) continue;
            var gaps = Enumerable.Range(0, t).Where(j => !members.Any(i => Works(i, j))).ToList();
            if (gaps.Count > 0) outList.Add(new SkillGap(g, gaps));
        }
        return outList;
    }

    /// <summary>下側の中央値（整数）。</summary>
    private static int Median(int[] a) { var b = (int[])a.Clone(); Array.Sort(b); return b[(b.Length - 1) / 2]; }
    /// <summary>最大値の位置（同じなら先頭）。</summary>
    private static int MaxAt(int[] a) { int m = 0; for (int i = 1; i < a.Length; i++) if (a[i] > a[m]) m = i; return m; }
    /// <summary>最小値の位置（同じなら先頭）。</summary>
    private static int MinAt(int[] a) { int m = 0; for (int i = 1; i < a.Length; i++) if (a[i] < a[m]) m = i; return m; }
}
