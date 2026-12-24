using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>次の一手の種類（ホームの結果カードは既存のボタンへ対応づける）。Kotlin <c>StopNext</c>。</summary>
public enum StopNext { None, MoreTime, ReviewStaffing, ReviewWishes, FindFix, RelaxPin }

/// <summary>停滞で早く終えた理由と次の一手の一文（Kotlin <c>ui/StopExplanation.kt</c>、3.643.0、<c>docs/stall_escape.md</c> §12）。内部名を出さない。純関数＝WinUI から切り離してテストする。</summary>
public sealed record StopExplanation(string Line, StopNext Next)
{
    public static StopExplanation? Of(V6FinalPort.StopSummary s, IReadOnlyDictionary<string, int>? breakdown = null)
    {
        var hard = AnalysisTriage.HardText(breakdown, s.RemainingHard);
        // 使った時間は後処理まで含めた全体、無改善の秒数は探索の終了時点の値（どちらの時点かを文で言う）。
        var used = $"使った時間 {s.UsedSec} 秒・組む時間 {s.BudgetSec} 秒";
        // 必須 0 なら早く終えた理由は言わない（結果カードの見出しで足りる）。
        if (s.RemainingHard == 0) return null;
        // 回数固定を優先して残した必須は、種別の説明より先に言う（床・壁・証明の文は「もう減らせない」と読める、Android 3.727.170）。合計は人員不足の人数も 1 件ずつ数える。
        if (s.PinHold is { } h)
        {
            var lead = s.Kind == V6FinalPort.StopKind.Deadline ? $"組む時間（{s.BudgetSec} 秒）いっぱい探しました" : $"{s.UsedSec} 秒で終えました";
            var pins = string.Join("、", h.Pins.Select(n => $"{n.Name}を {n.Needed}回（固定は {n.Fixed}回）"));
            return new StopExplanation($"{lead}。残る必須違反 {hard}は、{pins}にできれば、上限 0 の日に置いて" +
                (h.HardIf == 0 ? "なくせます" : $"減らせます（合計 {s.RemainingHard}→{h.HardIf}）") +
                "。回数の固定を優先したので、そのままにしています。ゆるめるときは、分析タブの「回数の固定が最適化に与えた影響」から。", StopNext.RelaxPin);
        }
        return s.Kind switch
        {
            V6FinalPort.StopKind.Deadline =>
                new StopExplanation($"組む時間（{s.BudgetSec} 秒）いっぱい探しました（最後の改善から {s.StalledSec} 秒）。残る必須違反は {hard}です。",
                    // 探索時間がすでに上限なら「延ばす」は勧めない。
                    s.BudgetSec < V6FinalPort.MaxOptimizeSec ? StopNext.MoreTime : StopNext.FindFix),
            V6FinalPort.StopKind.PlateauFloor =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。残る必須違反 {hard}は担当できる職員が足りない人員不足です。担当条件か職員を見直してください。", StopNext.ReviewStaffing),
            V6FinalPort.StopKind.WishFloor =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。残る必須違反 {hard}は同時に満たせない希望によるものです。希望の調整が必要です。", StopNext.ReviewWishes),
            // 証明したのは「上限 0 の日に置かない」範囲の最少。最終段がその日に置いて減らしたら、残った件数の証明ではない（残りをもう減らせないとは言わない）。
            //   証明の件数は人員不足の人数も 1 件ずつ数えた合計＝比べる残りも同じ数え方で言い、単位ごとの内訳は括弧で添える。
            V6FinalPort.StopKind.HardFloorProven when s.ProvenHard is { } proven && s.RemainingHard < proven =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。上限 0 の日に置かない範囲では必須違反 {proven} 件が最少と証明できたので、上限 0 の日に置いて {s.RemainingHard} 件まで減らしました" +
                    (hard == $"{s.RemainingHard}件" ? "" : $"（残りは {hard}）") + "。希望か、上限 0 の日の見直しが必要です。", StopNext.ReviewWishes),
            V6FinalPort.StopKind.HardFloorProven =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。残る必須違反 {hard}は" +
                    (s.CapDays ? "、上限 0 の日に置かない範囲ではこれ以上減らせないと証明済みで、上限 0 の日に置いても減らせませんでした" : "これ以上減らせないと証明済みです") +
                    "（希望・必要人数・担当の組み合わせで同時に満たせない）。希望の調整が必要です。", StopNext.ReviewWishes),
            V6FinalPort.StopKind.C3nWallCertified =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。残る必須違反 {hard}は希望で固定された禁止の並びです。希望の調整が必要です。", StopNext.ReviewWishes),
            V6FinalPort.StopKind.C3nWallEmpirical =>
                new StopExplanation($"{s.UsedSec} 秒で終えました。残る必須違反 {hard}は禁止の並びです。1 マスの変更・玉突き・隣接日の調整では解消できませんでした。", StopNext.FindFix),
            _ =>
                new StopExplanation($"{s.StalledSec} 秒間、改善が見られなかったため、組むのを早めに終えました（{used}）。必須違反 {hard}が残っています。", StopNext.FindFix),
        };
    }

    /// <summary>次の一手は直す場所（タブと節）から言う＝カードの文はボタンでないので、行き先を文で示す。</summary>
    public static string? NextLabel(StopNext n) => n switch
    {
        StopNext.None => null,
        StopNext.MoreTime => "設定タブの「組む時間を変える」で組む時間を延ばし、再作成する",
        StopNext.ReviewStaffing => "編集タブの「年間マスター」①で、担当できる職員を確認する",
        StopNext.ReviewWishes => "編集タブの「月次条件」で希望を見直す",
        StopNext.RelaxPin => "分析タブの「回数の固定が最適化に与えた影響」で回数の固定をゆるめる",
        _ => "分析タブで直し方を探す",
    };

    /// <summary>「止めていた回数固定」の並び: 必須違反を残している固定（<see cref="V6FinalPort.StopSummary.PinHold"/>）を先に、あとは止めた試行の多い順のまま（Kotlin <c>orderedPinTargets</c>）。</summary>
    public static IReadOnlyList<PinTargetView> OrderedPinTargets(IReadOnlyList<PinTargetView> targets, V6FinalPort.StopSummary? s) =>
        s?.PinHold is null ? targets : targets.OrderByDescending(t => PinNeedOf(t, s) is not null).ToList();

    /// <summary>その行の 1 文。必須違反を残している固定は、何回にできれば減るかを言う（Kotlin <c>pinTargetText</c>）。</summary>
    public static string PinTargetText(PinTargetView t, V6FinalPort.StopSummary? s) => $"{t.StaffName} {t.ShiftKigou}：{t.PinnedCount}回に固定（" +
        (PinNeedOf(t, s) is { } n ? $"必須違反が残っている理由です。{n.Needed}回にできれば減らせます" : $"{t.Attempts}回の試行を止めました") + "）";

    private static DayCapHardRelief.PinNeed? PinNeedOf(PinTargetView t, V6FinalPort.StopSummary? s) =>
        s?.PinHold?.Pins.FirstOrDefault(n => n.Staff == t.Staff && n.Shift == t.Shift);

    /// <summary>
    /// 採用した勤務表の根拠の一行（Kotlin <c>boundLineOf</c>、CP-SAT）。必須の件数が証明済みの最少と同じなら「これ以上減らせない」（上限 0 の日があれば「その日に置かない範囲では最少」）、
    /// 重みのギャップがあれば「最良との差は多くても X%」。下限は fair を実際の値以下の近似で数える＝ギャップは実際より大きく出る（「多くても」）。言えることが無ければ null。
    /// </summary>
    public static string? BoundLineOf(V6FinalPort.BoundSummary? b, int hard)
    {
        if (b is null) return null;
        var parts = new List<string>(2);
        if (b.HardProven && b.HardBound == hard)
            parts.Add(hard == 0 ? "必須違反なし"
                : b.CapDays ? $"必須違反 {hard} 件は、上限 0 の日に置かない範囲では最少と証明済み" : $"必須違反 {hard} 件はこれ以上減らせないと証明済み");
        if (b.Gap is { } g)
            parts.Add(g <= 0.01 ? "最良との差は 1% 以下" : $"最良との差は多くても {(g * 100).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}%");
        return parts.Count == 0 ? null : "根拠: " + string.Join("・", parts);
    }
}
