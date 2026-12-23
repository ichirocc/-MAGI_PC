using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>「変更案を探す」に入れた多段の玉突き連鎖（<see cref="FixKind.Eject"/>）も、他の手と同じ採用規則を守る。Kotlin <c>FixSuggesterEjectionTest</c> の移植。</summary>
public class FixSuggesterEjectionTest
{
    [Fact]
    public void EjectionSuggestionsImproveWithoutNewHardAndMatchTheirReport()
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        var board = st.Schedule.ToIntArray2D();
        var b = UnifiedViolationChecker.Check(st, board);
        var list = FixSuggester.Suggest(st, board, maxResults: 20, deadlineMs: 6000L, ejectionChain: true);
        Assert.Equal(b.Total, UnifiedViolationChecker.Check(st, board).Total);   // 盤面は変えない
        foreach (var s in list)
        {
            var after = board.Copy2D();
            foreach (var op in s.Ops) after[op.Staff][op.Day] = op.ToShift;
            var rep = UnifiedViolationChecker.Check(st, after);
            Assert.True(UnifiedViolationChecker.BetterReport(rep, b), $"{s.Kind} {s.Label}: 改善");
            Assert.Equal(rep.Hard - b.Hard, s.DeltaHard);
        }
    }
}
