using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「指定シフト以外の日」が最少で何日残るかの表示（Kotlin <c>FreeDayFloorView</c>）。Now＝調べた勤務表の不足日数、Span＝最少（null＝まだ・分からなかった）、
/// Stale＝調べたあとで勤務表か設定が変わった、Stopped＝途中で止めた。</summary>
public sealed record FreeDayFloorView(int Now, FreeDayFloor.Span? Span, IReadOnlyList<FreeDayFloor.Row> Rows, bool Running, bool Stale, bool Failed, bool Stopped = false);

/// <summary>「指定シフト以外の日」が残る理由の文（Kotlin <c>FreeDayFloorText.kt</c>）。</summary>
public static class FreeDayFloorText
{
    public const string Title = "「指定シフト以外の日」が残る理由";
    public const string Footer = "設定は自動では変えません。必須違反を増やさないときの日数です。";
    public const string Start = "調べる";
    public const string Retry = "もう一度調べる";
    public const string RowsHead = "1 つずつ無かったことにすると、最少は";
    public const string StaleText = "勤務表か設定が変わりました。もう一度調べてください。";
    public const string StoppedText = "途中で止めました。";
    public const string FailedText = "計算できませんでした。もう一度お試しください。";

    public static int Seconds() => (int)(FreeDayFloor.BaseSec + FreeDayFloor.CauseSec * FreeDayFloor.Kinds.Count);

    public static string Intro(int now) =>
        $"このルールの不足が {now}日 残っています。作り直せば減るのか、設定のほうに理由があるのかを調べます（最大で約{Seconds()}秒）。";

    public static string Progress(FreeDayFloorView v) => v.Span is null ? "最少の日数を調べています…" : "理由を調べています…";

    public static string Head(int now, FreeDayFloor.Span s) =>
        s.Hi == 0 ? "0日 にできます"
        : s.Lo >= now ? $"いまの {now}日 が最少です"
        : s.Proven ? $"最少でも {s.Lo}日 は残ります"
        : $"最少は {s.Lo}〜{s.Hi}日 の間です";

    public static string Detail(int now, FreeDayFloor.Span s) =>
        s.Hi == 0 ? $"いまの不足は {now}日 です。設定ではなく、ほかの決まりとの釣り合いで残っています。0日 にすると、ほかの要調整が重くなることがあります。"
        : s.Lo >= now ? "作り直しても減りません。減らすには、設定の見直しが要ります。"
        : s.Proven ? $"いまの不足は {now}日 です。作り直しても、減るのは多くて {now - s.Lo}日 です。"
        : $"いまの不足は {now}日 です。最少が何日かは、時間内に決まりませんでした。";

    public static string KindName(FreeDayFloor.Kind k) => k switch
    {
        FreeDayFloor.Kind.Need => "必要人数",
        FreeDayFloor.Kind.Wish => "希望",
        FreeDayFloor.Kind.Forbidden => "禁止の並び",
        _ => "個人の回数の固定",
    };

    /// <summary>外すと、いまの最少より減ると分かった条件か。</summary>
    public static bool Helps(FreeDayFloor.Span bas, FreeDayFloor.Row r) => r.Span is { } s && s.Hi < bas.Lo;

    public static string RowValue(FreeDayFloor.Span bas, FreeDayFloor.Row r) =>
        r.Span is { } s && Helps(bas, r) ? (s.Proven ? $"{s.Hi}日" : $"{s.Hi}日以下")
        : r.Span is { } t && bas.Proven && t.Lo >= bas.Hi ? "変わらない"
        : "分かりませんでした";

    public static EditLanding Landing(FreeDayFloor.Kind k) => k switch
    {
        FreeDayFloor.Kind.Need => new EditLanding(2, "yr_ws1"),   // 必要人数は①
        FreeDayFloor.Kind.Wish => new EditLanding(0, null),
        FreeDayFloor.Kind.Forbidden => new EditLanding(2, "yr_cons"),
        _ => new EditLanding(2, "yr_count"),
    };
}
