namespace MagiEngine.V6;

/// <summary>
/// 必須違反の原因（CP-SAT の互いに素な最小の組、<see cref="HardCauses"/>）を操作ログの 1 行ずつと、画面の札の組へ（Kotlin <c>HardCauseText</c>）。
/// 1 組＝「この中の 1 件を緩めないと、その必須違反は消えない」の証明。日またぎの原因（前日の必要人数と禁止の並び）も名指しする。
/// </summary>
public static class HardCauseText
{
    public const string CardTitle = "必須違反の原因";
    public const string CardLead = "どの組も、この中の 1 件を緩めないと必須違反が 1 件残ります（証明済み）。押すと、直す所へ移ります。";
    public const string NotMinimal = "この組は、もっと少ない原因に絞れるかを確かめきれていません。";
    public const string CrossDayNote = "別の日の勤務と禁止の並びのために、この日に入れる人が減っています。";
    /// <summary>札で最初に出す組の数。残りは「すべて表示」。</summary>
    public const int Preview = 3;

    public const string WishAdviceTitle = "相談する希望の例";
    public const string WishAdviceNone = "希望を外しても、必須違反は減りません。必要人数・手動固定・担当できるシフトなど、希望のほかの設定が関わっています。";
    public const string WishAdvicePartial = "時間内に分かった所までです。相談する件数を増やすと、さらに減ることがあります。";
    public const string WishAdviceNote = "外す件数ごとに、必須違反がいちばん減る組を 1 つずつ出しています。同じだけ減る別の組もあり得ます。要調整の違反は増えることがあります。希望は自動では外しません。";

    /// <summary>名前・記号・日付・禁止の並び（行の記号列）の引き方。</summary>
    public sealed record Names(Func<int, string> Staff, Func<int, string> Shift, Func<int, string> Day, Func<int, string> Seq);

    public static IReadOnlyList<string> Lines(IReadOnlyList<HardCauses.Core> cores, Names t) => cores.Select((c, n) =>
        $"#{n + 1}{(c.Minimal ? "" : "（最小か未確認）")}: " + string.Join(" ・ ", c.Causes.Select(x => x.Kind switch
        {
            HardCauses.Kind.Wish => $"希望 {Cell(t, x)}",
            HardCauses.Kind.Pin => $"手動固定 {Cell(t, x)}",
            HardCauses.Kind.Need => $"必要人数 {t.Day(x.Day)} {t.Shift(x.Shift)} {x.Rule}人",
            HardCauses.Kind.ForbiddenSeq => $"禁止の並び {t.Seq(x.Rule)}{(x.Day >= 0 ? $" {t.Day(x.Day)}〜" : "")}",
            HardCauses.Kind.Outside => $"担当外・拡張希望の禁止 {t.Staff(x.Staff)}",
            _ => $"上限0の日 {t.Day(x.Day)} {t.Shift(x.Shift)}",
        }))).ToList();

    private static string Cell(Names t, HardCauses.Cause x) => $"{t.Staff(x.Staff)} {t.Day(x.Day)}={t.Shift(x.Shift)}";

    /// <summary>札で押せる 1 件。Cause から移り先（設定・勤務表のセル）を決める。</summary>
    public sealed record Item(string Text, HardCauses.Cause Cause);
    /// <summary>同じ種類の原因のまとまり。Label は「希望」「必要人数」など。</summary>
    public sealed record Group(string Label, IReadOnlyList<Item> Items);

    /// <summary>画面の札の 1 組。Title は何が成り立たないか、Groups は種類ごとの原因、Note は日またぎの説明。</summary>
    public sealed record Block(string Title, IReadOnlyList<Group> Groups, bool Minimal, string? Note = null)
    {
        /// <summary>1 種類＝1 行の文。</summary>
        public IReadOnlyList<string> Lines => Groups.Select(g => $"{g.Label}: {string.Join(" ・ ", g.Items.Select(x => x.Text))}").Concat(Note is null ? Array.Empty<string>() : new[] { Note }).ToList();
    }

    /// <summary>札の「相談する希望」の 1 段。Text は「1件を外すと、必須違反は 4件→2件」。</summary>
    public sealed record WishStep(string Text, IReadOnlyList<Item> Items);
    public sealed record WishAdvice(string Lead, IReadOnlyList<WishStep> Steps);

    /// <summary>段が今の 1 つだけ（希望を外しても減らない）で、証明も無ければ null。</summary>
    public static WishAdvice? Advice(HardCauses.WishLadder ladder, Names t)
    {
        int now = ladder.Rungs[0].Hard, end = ladder.Rungs[^1].Hard;
        var steps = ladder.Rungs.Skip(1).Select(r => new WishStep(
            $"{r.Wishes.Count}件を外すと、必須違反は {now}件→{r.Hard}件" + (r.CapDays > 0 ? "（必要人数が 0人 の日にも置く）" : ""),
            r.Wishes.OrderBy(x => x.Day).ThenBy(x => x.Staff).Select(x => new Item(Cell(t, x), x)).ToList())).ToList();
        if (steps.Count == 0) return ladder.Complete && now > 0 ? new WishAdvice(WishAdviceNone, steps) : null;
        return ladder.Complete && end > 0
            ? new WishAdvice($"希望をどう外しても、必須違反は {end}件 残ります。{WishAdviceNote}", steps)
            : new WishAdvice((ladder.Complete ? "" : WishAdvicePartial) + WishAdviceNote, steps);
    }

    /// <summary>画面用。必要人数を含む組は、その件数がいちばん多い日（同数なら後の日）を見出しにし、ほかの日の必要人数は
    /// 「別の日」として分ける＝日またぎの原因が見出しの日と区別して読める。</summary>
    public static IReadOnlyList<Block> Blocks(IReadOnlyList<HardCauses.Core> cores, Names t) => cores.Select(c =>
    {
        List<HardCauses.Cause> Of(HardCauses.Kind k) => c.Causes.Where(x => x.Kind == k).ToList();
        var wishes = Of(HardCauses.Kind.Wish); var pins = Of(HardCauses.Kind.Pin); var needs = Of(HardCauses.Kind.Need); var seqs = Of(HardCauses.Kind.ForbiddenSeq);
        int? anchor = needs.Count == 0 ? null : needs.GroupBy(x => x.Day).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
        var fixedStaff = wishes.Concat(pins).Select(x => x.Staff).Distinct().ToList();
        var title = anchor is { } a ? $"{t.Day(a)} の必要人数を満たせない"
            : fixedStaff.Count == 1 ? $"{t.Staff(fixedStaff[0])}さんの希望・固定が両立しない" : "希望・固定が両立しない";
        var otherNeeds = needs.Where(x => x.Day != anchor).ToList();
        var groups = new (string Label, List<HardCauses.Cause> List, Func<HardCauses.Cause, string> Text)[]
        {
            ("希望", wishes, x => Cell(t, x)),
            ("手動固定", pins, x => Cell(t, x)),
            ("必要人数", needs.Where(x => x.Day == anchor).ToList(), x => $"{t.Shift(x.Shift)} {x.Rule}人"),
            ("別の日の必要人数", otherNeeds, x => $"{t.Day(x.Day)} {t.Shift(x.Shift)} {x.Rule}人"),
            ("禁止の並び", seqs, x => t.Seq(x.Rule) + (x.Day >= 0 ? $"（{t.Day(x.Day)}〜）" : "")),
            ("担当外・拡張希望の禁止", Of(HardCauses.Kind.Outside), x => t.Staff(x.Staff)),
            ("上限0の日（置かない）", Of(HardCauses.Kind.DayCap), x => $"{t.Day(x.Day)} {t.Shift(x.Shift)}"),
        }.Where(g => g.List.Count > 0).Select(g => new Group(g.Label, g.List.Select(x => new Item(g.Text(x), x)).ToList())).ToList();
        return new Block(title, groups, c.Minimal, otherNeeds.Count > 0 && seqs.Count > 0 ? CrossDayNote : null);
    }).ToList();
}
