using System.Text.Json;

namespace MagiEngine.Model;

/// <summary>
/// MAGI shift-scheduling problem state.
///
/// Field names and semantics mirror the Kotlin/Android app's <c>MagiState</c> exactly
/// (which itself mirrors the Web app's <c>state</c> object), so JSON exported from the
/// Android version round-trips through this C# port without conversion.
///
///  - Shifts[k]      : a shift type. Need1/Need2 = default per-day required count
///                      for pattern P1/P2 ("" = no requirement).
///  - Groups[g]       : a staff group (skill class). Kigou = symbol used in constraints.
///  - StaffList[i]    : a person; GroupIdx points into Groups.
///  - GroupShift[g]   : per-group 0/1 mask of which shifts the group may take.
///  - GroupShiftApt[g][k] : V6 "適切回数" target for group×shift (blank = unset).
///  - Use2Patterns    : whether the P2 coverage generation is active (MIN=OR with P1).
///  - Schedule[i][j]  : initial assignment = shift index for staff i on day j.
///  - Wishes["i,j"]   : desired shift index for a cell (hard-ish preference).
///  - StaffRange["i,k"] = {Lo,Hi} : per-staff per-shift count range (LimMin/LimMax).
///  - NeedDay1/NeedDay2["k,j"]    : per-day need override for shift k on day j.
///  - Cons1..Cons42s  : the constraint families (see Problem / Evaluator, phases 2-3).
/// </summary>
/// <summary>[backlog#24] シフトの特別な役割。休みの識別を記号"休"の字面一致から切り離すために導入（Kotlin 3.603.0 同期）。</summary>
public enum ShiftRole { None, Rest }

public sealed record Shift(string Name, string Kigou, string Need1, string Need2, ShiftRole Role = ShiftRole.None);

public sealed record Group(string Name, string Kigou);

/// <summary>
/// StaffList[i]: GroupIdx -&gt; ユニットグループ(既存・担当可否/covU)、
/// SkillIdx -&gt; スキルグループ(新設・新C41s/C42s専用)。
/// SkillIdx の既定は -1＝未所属（backlog#38。0 は先頭のスキルグループ）。
/// <paramref name="Id"/> は不変の職員 ID（1 以上。0＝未採番）＝並び替え・改名・同名でも同じ人を指す。採番は <see cref="StaffIds.WithStaffIds"/>。
/// </summary>
public sealed record Staff(string Name, int GroupIdx, int SkillIdx = -1, int Id = 0);

/// <summary>職員 ID の採番（Kotlin <c>withStaffIds</c>/<c>nextStaffId</c> と 1 対 1）。</summary>
public static class StaffIds
{
    /// <summary>無い・重複・0 以下の職員 ID に、並び順で最大値＋1 から振る（先に現れた有効な ID はそのまま）。</summary>
    public static IReadOnlyList<Staff> WithStaffIds(IReadOnlyList<Staff> staff)
    {
        var next = staff.Count == 0 ? 0 : Math.Max(0, staff.Max(s => s.Id));
        var seen = staff.Select(s => s.Id).ToHashSet();
        var kept = new HashSet<int>();
        var changed = false;
        var outList = new List<Staff>(staff.Count);
        foreach (var s in staff)
        {
            if (s.Id > 0 && kept.Add(s.Id)) { outList.Add(s); continue; }
            changed = true; next = FreshStaffId(next, seen); seen.Add(next); outList.Add(s with { Id = next });
        }
        return changed ? outList : staff;
    }

    /// <summary>次に足す職員の ID（今の最大値＋1）。</summary>
    public static int NextStaffId(IReadOnlyList<Staff> staff) =>
        FreshStaffId(staff.Count == 0 ? 0 : Math.Max(0, staff.Max(s => s.Id)), staff.Select(s => s.Id).ToHashSet());

    /// <summary><paramref name="last"/>＋1。上限（int.MaxValue）に達していれば使われていない最小の正の ID（＋1 で負へ回り込ませない）。</summary>
    private static int FreshStaffId(int last, HashSet<int> used)
    {
        if (last < int.MaxValue && !used.Contains(last + 1)) return last + 1;
        var id = 1;
        while (used.Contains(id)) id++;
        return id;
    }
}

public sealed record Range(string Lo, string Hi);

// Raw constraint rows (as authored), resolved later into index form (phase 2, Problem).
public sealed record C1Row(string Day1, string ShiftKigou, string Day2);
public sealed record C2Row(string ShiftKigou, string Count);
public sealed record C3Row(IReadOnlyList<string> Pattern);
public sealed record C41Row(string GroupKigou, string ShiftKigou, string L, string U);
public sealed record C42Row(string G1Kigou, string G2Kigou, string S1Kigou, string S2Kigou);

/// <summary>[3.542.0] 希望(ws3)で固定した WishKigou の前日に PrevKigou を置けない。素の連続禁止は Cons3n。</summary>
public sealed record C3wRow(string WishKigou, string PrevKigou);
/// <summary>[3.727.109] シフトの間隔: ShiftKigou のまとまり（続く日をひとかたまり）の最後の日から次のまとまりの最初の日まで Days 日以上空ける。</summary>
public sealed record GapRow(string ShiftKigou, string Days);
/// <summary>[3.727.146] 指定シフト以外の日: グループ GroupKigou の各職員を、Period の期間ごとに Shifts 以外へ Min 日以上。</summary>
public sealed record FreeDayRow(string GroupKigou, IReadOnlyList<string> Shifts, string Period, string Min)
{
    public bool Equals(FreeDayRow? o) => o is not null && GroupKigou == o.GroupKigou && Shifts.SequenceEqual(o.Shifts) && Period == o.Period && Min == o.Min;
    public override int GetHashCode() => HashCode.Combine(GroupKigou, string.Join("\u0001", Shifts), Period, Min);
}
/// <summary>[3.727.156] 全員がそろう日: Period（書き方は <see cref="FreeDayRow"/> と同じ）の期間ごとに、グループ GroupKigou の全員が同じ日に Shifts 以外へ
/// 就く日を Days 日以上（<c>AllHandsRule</c>）。</summary>
public sealed record AllHandsRow(string GroupKigou, IReadOnlyList<string> Shifts, string Period, string Days)
{
    public bool Equals(AllHandsRow? o) => o is not null && GroupKigou == o.GroupKigou && Shifts.SequenceEqual(o.Shifts) && Period == o.Period && Days == o.Days;
    public override int GetHashCode() => HashCode.Combine(GroupKigou, string.Join("\u0001", Shifts), Period, Days);
}
/// <summary>[#41] 手動固定 1 件＝職員 Staff の Day 日目を Shift に固定（最適化器は書き換えない。手の編集は可で、値はそれに追従する）。</summary>
public sealed record ManualPin(int Staff, int Day, int Shift);

/// <summary>拡張希望の 1 件: <c>Days</c>（"yyyy-MM-dd"）の各日、<c>Staff</c> を <c>Shifts</c>（記号）以外にする。基本希望の否定形で、セルは固定しない。</summary>
public sealed record ExtWish(int Staff, IReadOnlyList<string> Days, IReadOnlyList<string> Shifts);

/// <summary>
/// Immutable snapshot of the full scheduling problem + current draft schedule.
///
/// NOTE on record equality: this is a C# <c>record</c> for cheap <c>with</c>-expression
/// copies (mirrors Kotlin's pervasive <c>.copy(...)</c> usage), but its list/dictionary-typed
/// properties do NOT get deep structural equality from the compiler-generated
/// Equals/GetHashCode (<see cref="List{T}"/> and <see cref="Dictionary{TKey,TValue}"/> use
/// reference equality). Do not rely on <c>state1 == state2</c> for content comparison —
/// fixture round-trip tests compare field-by-field instead.
/// </summary>
public sealed record MagiState(
    string StartDate,
    string EndDate,
    IReadOnlyList<Shift> Shifts,
    IReadOnlyList<Group> Groups,
    IReadOnlyList<Staff> StaffList,
    bool Use2Patterns,
    IReadOnlyList<IReadOnlyList<int>> GroupShift,
    IReadOnlyList<IReadOnlyList<string>> GroupShiftApt,
    IReadOnlyList<IReadOnlyList<int>> Schedule,
    IReadOnlyDictionary<string, int> Wishes,
    IReadOnlyDictionary<string, Range> StaffRange,
    IReadOnlyDictionary<string, string> NeedDay1,
    IReadOnlyDictionary<string, string> NeedDay2,
    IReadOnlyList<C1Row> Cons1,
    IReadOnlyList<C2Row> Cons2,
    IReadOnlyList<C3Row> Cons3,
    IReadOnlyList<C3Row> Cons3n,
    IReadOnlyList<C3Row> Cons3m,
    IReadOnlyList<C3Row> Cons3mn,
    IReadOnlyList<C41Row> Cons41,
    IReadOnlyList<C42Row> Cons42,
    /// <summary>[スキルグループ新設] ユニットとは別の第2分類。担当可否には使わず、下のCons41s/Cons42sだけが参照。</summary>
    IReadOnlyList<Group> SkillGroups,
    /// <summary>スキルグループの C41 相当: スキル群 X のシフト Y を1日に [l,u] 回（既存C41のスキル版）。</summary>
    IReadOnlyList<C41Row> Cons41s,
    /// <summary>スキルグループの C42 相当: スキル群 g1 の s1 と スキル群 g2 の s2 が同日に併存不可（既存C42のスキル版）。</summary>
    IReadOnlyList<C42Row> Cons42s,
    /// <summary>Per-shift display colour overrides, keyed by shift kigou -&gt; "#rrggbb". Display only (no engine effect).</summary>
    IReadOnlyDictionary<string, string> ShiftColors,
    /// <summary>Anything we do not model yet, kept verbatim (cloned JsonElements) so export round-trips losslessly.</summary>
    IReadOnlyDictionary<string, JsonElement> Extras,
    /// <summary>[3.542.0] 希望の前日に禁止（HARD、c3n と同格）。既存 JSON にキーが無ければ null＝空として読む
    /// （既存の22箇所の <c>new MagiState(...)</c> 呼出元を変えずに済むよう既定値つきの末尾パラメータにする）。</summary>
    IReadOnlyList<C3wRow>? Cons3w = null,
    /// <summary>[#41] 手動固定（1 セル 1 件）。null＝空。採点・希望の意味は変えない。</summary>
    IReadOnlyList<ManualPin>? ManualPins = null,
    /// <summary>拡張希望（職員×日の集合×禁止シフトの集合）。null＝空。違反は必須の族 extWish（重み 8000、3.653.0）。</summary>
    IReadOnlyList<ExtWish>? ExtWishes = null,
    /// <summary>[3.727.109] シフトの間隔（SOFT、件数＝足りない日数）。null＝空。</summary>
    IReadOnlyList<GapRow>? ConsGap = null,
    /// <summary>[3.727.146] 指定シフト以外の日（SOFT、件数＝足りない日数）。null＝空。</summary>
    IReadOnlyList<FreeDayRow>? ConsFreeDay = null,
    /// <summary>[3.727.156] 全員がそろう日（SOFT、件数＝期間ごとの足りない日数）。null＝空。</summary>
    IReadOnlyList<AllHandsRow>? ConsAllHands = null
)
{
    public int StaffCount => StaffList.Count;
    public int DayCount => Schedule.Count > 0 ? Schedule[0].Count : 0;
    public int ShiftCount => Shifts.Count;
    public int GroupCount => Groups.Count;
    public int SkillGroupCount => SkillGroups.Count;
}
