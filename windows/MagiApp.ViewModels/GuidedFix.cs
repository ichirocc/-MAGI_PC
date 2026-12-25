using System.Collections.Generic;
using System.Linq;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>
/// 「なおし方を見る」の判断部分（Kotlin原本 <c>GuidedFixDialog</c> の分岐、3.401.0）。WinUI から切り離してテストする。
/// Target＝Fixable かつ miss&gt;0 かつ BlockedNow でない最初の枠（BlockedNow は同じ画面の診断が「いまの希望のままでは埋まらない」と
/// 言っている枠＝ここで「動かせる人がいます」と言うと矛盾する）。Target が無くても Blocked/Infeasible が残るなら AllDone にしない。
/// </summary>
public sealed record GuidedFixPlan(
    CoverageShortfall? Target,
    IReadOnlyList<CoverageShortfall> Blocked,
    IReadOnlyList<CoverageShortfall> Infeasible)
{
    public bool AllDone => Target is null && Blocked.Count == 0 && Infeasible.Count == 0;
    /// <summary>段（Kotlin <c>GuidedFixDialog</c> の stage）。<paramref name="candidates"/>＝対象の枠に入れる候補の人数。</summary>
    public GuidedStage StageFor(int candidates) =>
        AllDone ? GuidedStage.Done : Target is not null && candidates > 0 ? GuidedStage.Candidates : Target?.ChainVerified == true ? GuidedStage.Chain : GuidedStage.Blocked;

    public string TitleFor(int candidates) => FixOutcomeText.GuidedFixTitle(StageFor(candidates), Target);

    public static GuidedFixPlan Build(CoverageDiagnosis? diag)
    {
        var shortfalls = diag?.Shortfalls ?? System.Array.Empty<CoverageShortfall>();
        var target = GuidedFixRules.GuidedFixTarget(shortfalls);
        var blocked = shortfalls.Where(sf => sf.Miss > 0 && sf.BlockedNow && sf.Verdict != CoverageVerdict.Infeasible).ToList();
        var infeasible = shortfalls.Where(sf => sf.Verdict == CoverageVerdict.Infeasible).ToList();
        return new GuidedFixPlan(target, blocked, infeasible);
    }
}

/// <summary>
/// 原因に対応する設定の着地先（Kotlin原本 <c>EditLanding</c>、3.642.0）。Scope＝条件タブの入口（0=月次条件／1=職員管理／2=年間マスター）、
/// Section＝節キー（<c>yr_ws1</c>／<c>yr_cons</c>／<c>yr_count</c> は <c>EditView.ScrollToSection</c> が寄せる）、WishStaff＝希望で固定された本人。
/// 3.644.0: 「つくる前の確認」のセルを持たない行からも使う＝NeedShift（必要人数カレンダーで先に選ぶシフト）、CountStaff/CountShift（回数のマス。
/// Windows では個人の回数が「職員管理」の入口にあるため <see cref="GuidedFixRules.DoorFor"/> が入口を読み替える）、Label（ボタン文言の上書き）。
/// Day＝診断が指した日（希望の職員・必要人数のシフトと一緒に渡し、カレンダーでその日を選んだ状態で着地する。3.646.0 L01）。
/// </summary>
public sealed record EditLanding(int Scope, string? Section, int? WishStaff = null, int? NeedShift = null, int? CountStaff = null, int? CountShift = null, string? Label = null, int? Day = null);

/// <summary>
/// 条件タブへ着地したあと「元の確認へ戻る」ための呼出元（Kotlin <c>EditReturn</c>、3.646.0 L03）。Label＝見出し、Origin＝戻り先、Cell＝セルから来たとき。
/// Problem は着地の理由の 1 文（3.707.0、帯の 1 行目）。画面の状態＝保存しない。利用者が自分でタブを替えたら消える。
/// </summary>
public sealed record EditReturn(string Label, int Origin, (int I, int J)? Cell = null, string? Problem = null)
{
    public const int PreRun = 0;     // つくる前の確認（今のデータで作り直して出す）
    public const int Guided = 1;     // なおし方（人員不足の案内）
    public const int Analysis = 2;   // 今月タブの一覧
    public const int CellOrigin = 3; // 勤務表のセルのシート

    public static string Line(EditReturn r) => $"「{r.Label}」から来ました。直したら元の確認へ戻れます。";
    public const string ButtonText = "元の確認へ戻る";
}

/// <summary>
/// [3.650.0/外部レビュー] 条件タブの入力途中の選択（希望の職員と日／必要人数のシフトと日、Kotlin <c>EditPick</c>）。対象が変わったら持ち越さない。
/// 職員・シフトは位置 <paramref name="Index"/> と名前（記号）<paramref name="Key"/> で持ち、並び替えのあとは名前で引き直す。
/// 名前が今の一覧に無い・同じ名前が複数あって名簿 <paramref name="Roster"/> も変わったときは先頭へ戻して日を消す。期間 <paramref name="Period"/> が変われば日を消す。
/// </summary>
public sealed record EditPick(int Index, string? Key, IReadOnlySet<int> Days, string Period, int Roster)
{
    public static readonly IReadOnlySet<int> NoDays = new HashSet<int>();
    /// <summary>まだ選んでいない（Kotlin <c>EditPick()</c>）。</summary>
    public static readonly EditPick None = new(0, null, NoDays, "", 0);

    /// <summary>Kotlin <c>editPeriod</c>。</summary>
    public static string PeriodOf(string startDate, int days) => $"{startDate}/{days}";

    /// <summary>一覧の指紋＝Kotlin の <c>List&lt;String&gt;.hashCode()</c> と同じ値（31 倍の多項式、文字列も UTF-16 の同じ式。<c>string.GetHashCode</c> はプロセスごとに変わるので使わない）。</summary>
    public static int RosterOf(IReadOnlyList<string> keys)
    {
        var h = 1;
        foreach (var k in keys)
        {
            var sh = 0;
            foreach (var ch in k) sh = unchecked(31 * sh + ch);
            h = unchecked(31 * h + sh);
        }
        return h;
    }

    /// <summary>今の一覧 <paramref name="keys"/> と期間で選択を引き直す（Kotlin <c>resolvePick</c>。描画はいつもこの値を使う）。</summary>
    public static EditPick Resolve(EditPick pick, IReadOnlyList<string> keys, string period)
    {
        if (keys.Count == 0) return None with { Period = period };
        var roster = RosterOf(keys);
        var key = pick.Key;
        var atIndex = pick.Index >= 0 && pick.Index < keys.Count ? keys[pick.Index] : null;
        int idx;
        if (key is null) idx = System.Math.Clamp(pick.Index, 0, keys.Count - 1);
        else if (keys.Count(k => k == key) > 1) idx = pick.Roster == roster && atIndex == key ? pick.Index : -1;
        else if (atIndex == key) idx = pick.Index;
        else idx = keys.ToList().IndexOf(key);
        if (idx < 0) return new EditPick(0, keys[0], NoDays, period, roster);
        return new EditPick(idx, keys[idx], pick.Period == period ? pick.Days : NoDays, period, roster);
    }

    /// <summary>位置 <paramref name="index"/> を選んだ（Kotlin <c>pickAt</c>。日の選択は呼び出し側が <see cref="PickDays"/> で決める）。</summary>
    public static EditPick PickAt(EditPick pick, IReadOnlyList<string> keys, string period, int index) =>
        Resolve(pick, keys, period) with { Index = index, Key = index >= 0 && index < keys.Count ? keys[index] : null };

    /// <summary>Kotlin <c>pickDays</c>。</summary>
    public static EditPick PickDays(EditPick pick, IReadOnlyList<string> keys, string period, IReadOnlySet<int> days) =>
        Resolve(pick, keys, period) with { Days = days };

    /// <summary>日の集合は中身で比べる（Kotlin の data class の等価と同じ）。</summary>
    public bool Equals(EditPick? other) =>
        other is not null && Index == other.Index && Key == other.Key && Days.SetEquals(other.Days) && Period == other.Period && Roster == other.Roster;

    public override int GetHashCode() => System.HashCode.Combine(Index, Key, Days.Count, Period, Roster);
}

/// <summary>
/// 「なおし方を見る」のホームとダイアログが共有する判断（Kotlin原本 <c>guidedFixTarget</c>/<c>landingFor</c>/<c>landingButtonLabel</c>、3.642.0）。
/// 対象枠をここ1か所で決め、今月タブの文言とダイアログが必ず同じ枠を指すようにする。
/// </summary>
public static class GuidedFixRules
{
    /// <summary>候補の既定表示件数。超えたら「すべて表示」で9人目以降も選べる（Kotlin原本 <c>GUIDED_FIX_PREVIEW</c>）。</summary>
    public const int GuidedFixPreview = 8;

    /// <summary>対象枠＝Fixable かつ miss&gt;0 かつ BlockedNow でない最初の枠。</summary>
    public static CoverageShortfall? GuidedFixTarget(IEnumerable<CoverageShortfall> shortfalls) =>
        shortfalls.FirstOrDefault(sf => sf.Verdict == CoverageVerdict.Fixable && sf.Miss > 0 && !sf.BlockedNow);

    /// <summary>原因に対応する着地先。原因が特定できない不足は、その日のそのシフトの必要人数（旧 null＝条件タブを開くだけ。3.646.0 L01/L04）。</summary>
    public static EditLanding LandingFor(CoverageShortfall sf)
    {
        if (sf.WishPinned.Count > 0) return new EditLanding(0, null, sf.WishPinned[0], Day: sf.DayIndex);
        if (sf.Verdict == CoverageVerdict.Infeasible) return new EditLanding(2, "yr_ws1");
        if (sf.BlockedNow && sf.ForbidCount > 0) return new EditLanding(2, "yr_cons");
        return new EditLanding(0, null, NeedShift: sf.ShiftIndex, Day: sf.DayIndex);
    }

    /// <summary>[3.714.0] 人員不足の詳しい画面の文字ボタン: その日の希望（希望で固定した人がいればその人）と、担当（年間マスター①）。</summary>
    public const string ShortageWishButton = "希望を見る";
    public const string ShortageSkillButton = "担当を編集";
    public static EditLanding ShortageWishLanding(CoverageShortfall sf) => new(0, null, sf.WishPinned.Count > 0 ? (int?)sf.WishPinned[0] : null, Day: sf.DayIndex);
    public static EditLanding ShortageSkillLanding() => new(2, "yr_ws1");

    /// <summary>
    /// 「必須違反の原因」の 1 件を直す所（Kotlin <c>landingForHardCause</c>）。手動固定だけは設定でなく勤務表のそのセルで外す＝null。
    /// 「担当外・拡張希望の禁止」の原因は人だけを指すので、拡張希望に当たる日 <paramref name="extWishDay"/>（<see cref="ExtWishDayOf"/>）があればその日の希望へ、無ければ担当（①）へ。
    /// </summary>
    public static EditLanding? LandingForHardCause(HardCauses.Cause c, int? extWishDay) => c.Kind switch
    {
        HardCauses.Kind.Wish => new EditLanding(0, null, WishStaff: c.Staff, Day: c.Day),
        HardCauses.Kind.Need or HardCauses.Kind.DayCap => new EditLanding(0, null, NeedShift: c.Shift, Day: c.Day),
        HardCauses.Kind.ForbiddenSeq => new EditLanding(2, "yr_cons"),
        HardCauses.Kind.Outside => extWishDay is { } day ? new EditLanding(0, null, WishStaff: c.Staff, Day: day) : new EditLanding(2, "yr_ws1"),
        _ => null,
    };

    /// <summary>勤務表 <paramref name="schedule"/> のその人の行で、拡張希望（この日はこのシフト以外）に当たるシフトが置かれた最初の日。</summary>
    public static int? ExtWishDayOf(int staff, IReadOnlyList<IReadOnlyList<int>> schedule, IReadOnlyDictionary<string, IReadOnlySet<int>> extBanned)
    {
        if (staff < 0 || staff >= schedule.Count) return null;
        for (var j = 0; j < schedule[staff].Count; j++)
            if (extBanned.TryGetValue($"{staff},{j}", out var bans) && bans.Contains(schedule[staff][j])) return j;
        return null;
    }

    /// <summary>札の 1 件の読み上げに添える行き先。</summary>
    public static string HardCauseActionLabel(EditLanding? l) => l is null ? "勤務表のセルを開く" : LandingButtonLabel(l);

    public static string LandingButtonLabel(EditLanding? landing) => landing switch
    {
        { Label: { } l } => l,
        { WishStaff: not null } => "希望を見直す",
        { NeedShift: not null } => "必要人数を見直す",
        { Section: "yr_count" } => "回数の下限・上限を見直す",
        { Section: "yr_cons" } => "禁止の並びを見直す",
        { Section: "yr_ws1" } => "担当を見直す",
        _ => "データを見直す",
    };

    public const string LandingZeroCap = "入れない指定を見直す";
    public const string LandingWindow = "期間の制約を見直す";

    /// <summary>Windows の条件タブの入口。個人の回数（Android の ③ <c>yr_count</c>＝年間マスター）はこちらでは「職員管理」(1) にある。</summary>
    public static int DoorFor(EditLanding l) => l.Section == "yr_count" ? 1 : l.Scope;

    /// <summary>
    /// 証明つきの矛盾（コア）のうち希望を含まないものの着地先（Kotlin <c>landingForProofCore</c>）。上限0が原因とされた行は上限0のマスへ、
    /// そうでなければ必要人数（月次条件）→ 回数のマス → 期間の制約の順。どれも無ければ null（行は文だけ）。
    /// </summary>
    public static EditLanding? LandingForProofCore(IReadOnlyList<ConstraintMus.Item> core, bool zeroCap)
    {
        var zero = core.OfType<ConstraintMus.RangeCap>().FirstOrDefault(c => c.Hi == 0);
        if (zeroCap && zero is not null) return new EditLanding(2, "yr_count", CountStaff: zero.Staff, CountShift: zero.Shift, Label: LandingZeroCap);
        if (core.OfType<ConstraintMus.DayNeed>().FirstOrDefault() is { } need) return new EditLanding(0, null, NeedShift: need.Shift, Day: need.Day);
        if (core.OfType<ConstraintMus.RangeCap>().FirstOrDefault() is { } cap) return new EditLanding(2, "yr_count", CountStaff: cap.Staff, CountShift: cap.Shift);
        if (core.OfType<ConstraintMus.RangeFloor>().FirstOrDefault() is { } floor) return new EditLanding(2, "yr_count", CountStaff: floor.Staff, CountShift: floor.Shift);
        if (core.OfType<ConstraintMus.WindowRule>().Any()) return new EditLanding(2, "yr_cons", Label: LandingWindow);
        return null;
    }
}

/// <summary>
/// 候補ボタンの有効/無効の状態機械。押したら <see cref="UiState.CheckRev"/> が押下時より進む（＝押下後の再検査が反映された）まで
/// 全候補を無効にする。Schedule の変更だけでは解除しない（候補は押す前の盤面で「抜けても穴が空かない」と判定したもの）。
/// 閉じたあとは通知を無視する。
/// </summary>
public sealed class GuidedFixFlow
{
    private long _waitRev = -1;
    public bool Pending { get; private set; }
    public bool Closed { get; private set; }
    public bool CandidatesEnabled => !Pending && !Closed;

    /// <summary>候補を押した。<paramref name="checkRev"/>＝押下時点の <see cref="UiState.CheckRev"/>。</summary>
    public void Press(long checkRev) { if (Closed) return; Pending = true; _waitRev = checkRev; }

    /// <summary>盤面だけが変わった通知。無効のまま（true を返すのは組み直しが要るとき＝常に true、ただし閉じていれば false）。</summary>
    public bool OnScheduleChanged() => !Closed;

    /// <summary>検査結果が反映された通知。押下時より新しい世代なら候補を再有効化する。戻り値＝組み直しが要るか。</summary>
    public bool OnCheckReflected(long checkRev)
    {
        if (Closed) return false;
        if (Pending && checkRev > _waitRev) Pending = false;
        return true;
    }

    public void Close() { Closed = true; }
}
