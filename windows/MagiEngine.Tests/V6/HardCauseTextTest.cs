using MagiEngine.V6;
using static MagiEngine.V6.HardCauses;

namespace MagiEngine.Tests.V6;

/// <summary>Kotlin <c>HardCauseTextTest</c> の写し。</summary>
public class HardCauseTextTest
{
    private static HardCauseText.Names Names(string seq) => new(i => new[] { "佐藤", "山田" }[i], k => new[] { "休", "有", "Dﾃ" }[k], j => $"10/{j + 1}", _ => seq);
    private static Core C(bool minimal, params Cause[] causes) => new(causes, minimal);

    [Fact]
    public void namesEveryKindAcrossDays()
    {
        var cores = new[]
        {
            C(true, new Cause(Kind.Wish, 0, 9, 1, -1), new Cause(Kind.Need, -1, 8, 2, 1), new Cause(Kind.ForbiddenSeq, -1, -1, -1, 0)),
            C(false, new Cause(Kind.Pin, 1, 0, 0, -1), new Cause(Kind.Outside, 1, -1, -1, -1)),
        };
        Assert.Equal(new[]
        {
            "#1: 希望 佐藤 10/10=有 ・ 必要人数 10/9 Dﾃ 1人 ・ 禁止の並び Dﾃ→Aｱ",
            "#2（最小か未確認）: 手動固定 山田 10/1=休 ・ 担当外・拡張希望の禁止 山田",
        }, HardCauseText.Lines(cores, Names("Dﾃ→Aｱ")));
    }

    [Fact]
    public void blocksSplitTheHeadlineDayFromOtherDays()
    {
        var cores = new[]
        {
            C(true, new Cause(Kind.Wish, 0, 9, 1, -1), new Cause(Kind.ForbiddenSeq, -1, -1, -1, 0), new Cause(Kind.Need, -1, 8, 2, 1), new Cause(Kind.Need, -1, 9, 0, 1), new Cause(Kind.Need, -1, 9, 2, 2)),
            C(false, new Cause(Kind.Wish, 0, 0, 2, -1), new Cause(Kind.Wish, 0, 1, 0, -1)),
            C(true, new Cause(Kind.Wish, 0, 0, 2, -1), new Cause(Kind.Pin, 1, 0, 0, -1), new Cause(Kind.Outside, 1, -1, -1, -1)),
        };
        var o = HardCauseText.Blocks(cores, Names("Dﾃ→休"));
        Assert.Equal(new[] { "10/10 の必要人数を満たせない", "佐藤さんの希望・固定が両立しない", "希望・固定が両立しない" }, o.Select(b => b.Title));
        Assert.Equal(new[] { "希望: 佐藤 10/10=有", "必要人数: 休 1人 ・ Dﾃ 2人", "別の日の必要人数: 10/9 Dﾃ 1人", "禁止の並び: Dﾃ→休", HardCauseText.CrossDayNote }, o[0].Lines);
        Assert.Equal(new[] { "希望: 佐藤 10/1=Dﾃ ・ 佐藤 10/2=休" }, o[1].Lines);
        Assert.Equal(new[] { "希望: 佐藤 10/1=Dﾃ", "手動固定: 山田 10/1=休", "担当外・拡張希望の禁止: 山田" }, o[2].Lines);
        Assert.Equal(new[] { true, false, true }, o.Select(b => b.Minimal));
        for (var n = 0; n < cores.Length; n++) Assert.Equal(cores[n].Causes.ToHashSet(), o[n].Groups.SelectMany(g => g.Items).Select(x => x.Cause).ToHashSet());
        Assert.Equal(new[] { new HardCauseText.Item("休 1人", cores[0].Causes[3]), new HardCauseText.Item("Dﾃ 2人", cores[0].Causes[4]) }, o[0].Groups[1].Items);
    }

    [Fact]
    public void headlineDayTieGoesToTheLaterDay()
    {
        var b = Assert.Single(HardCauseText.Blocks(new[] { C(true, new Cause(Kind.Need, -1, 3, 0, 1), new Cause(Kind.Need, -1, 4, 0, 1)) }, Names("")));
        Assert.Equal("10/5 の必要人数を満たせない", b.Title);
        Assert.Equal(new[] { "必要人数: 休 1人", "別の日の必要人数: 10/4 休 1人" }, b.Lines);
    }

    [Fact]
    public void forbiddenSeqWithAStartDayAndDayCapNameTheDay()
    {
        var cores = new[] { C(true, new Cause(Kind.ForbiddenSeq, -1, 26, -1, 0)), C(true, new Cause(Kind.DayCap, -1, 28, 0, 0)) };
        Assert.Equal(new[] { "#1: 禁止の並び Dﾃ→A4 10/27〜", "#2: 上限0の日 10/29 休" }, HardCauseText.Lines(cores, Names("Dﾃ→A4")));
        var o = HardCauseText.Blocks(cores, Names("Dﾃ→A4"));
        Assert.Contains("禁止の並び: Dﾃ→A4（10/27〜）", o[0].Lines);
        Assert.Contains("上限0の日（置かない）: 10/29 休", o[1].Lines);
    }

    [Fact]
    public void wishAdviceSaysOnlyWhatWasProven()
    {
        HardCauses.WishRung Rung(int hard, int caps, params (int I, int J)[] cells) => new(hard, caps, cells.Select(c => new Cause(Kind.Wish, c.I, c.J, 0, -1)).ToList());
        HardCauseText.WishAdvice? Advice(bool complete, params HardCauses.WishRung[] r) => HardCauseText.Advice(new HardCauses.WishLadder(r, complete), Names(""));
        var a = Advice(true, Rung(4, 0), Rung(2, 0, (1, 5)), Rung(0, 1, (1, 5), (0, 0)))!;
        Assert.Equal(new[] { "1件を外すと、必須違反は 4件→2件", "2件を外すと、必須違反は 4件→0件（必要人数が 0人 の日にも置く）" }, a.Steps.Select(s => s.Text));
        Assert.Equal(new[] { "佐藤 10/1=休", "山田 10/6=休" }, a.Steps[1].Items.Select(x => x.Text));
        Assert.Equal(HardCauseText.WishAdviceNote, a.Lead);
        Assert.StartsWith("希望をどう外しても、必須違反は 2件 残ります", Advice(true, Rung(4, 0), Rung(2, 0, (1, 5)))!.Lead);
        Assert.Equal(HardCauseText.WishAdvicePartial + HardCauseText.WishAdviceNote, Advice(false, Rung(4, 0), Rung(2, 0, (1, 5)))!.Lead);
        var none = Advice(true, Rung(4, 0))!;
        Assert.Equal(HardCauseText.WishAdviceNone, none.Lead);
        Assert.Empty(none.Steps);
        Assert.Null(Advice(false, Rung(4, 0)));
    }
}
