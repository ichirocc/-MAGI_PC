using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>Kotlin <c>C1TemporalDpTableTest</c> の移植: 原始型の状態表にした <see cref="C1TemporalDp.Solve"/> が、Dictionary 版（<see cref="C1TemporalDpReference"/>）と同じ答えを返すこと。</summary>
public class C1TemporalDpTableTest
{
    [Fact]
    public void sameAnswerAsHashMapVersion()
    {
        var rng = new JavaRandom(20261110L);
        int nonNull = 0;
        for (int n = 0; n < 3000; n++)
        {
            int t = 7 + rng.NextInt(25);
            int k = rng.NextInt(4);
            var row = Enumerable.Range(0, t).Select(_ => rng.NextInt(4)).ToArray();
            var rules = Enumerable.Range(0, 1 + rng.NextInt(3)).Select(_ => (Days: 2 + rng.NextInt(Math.Min(t, 14) - 1), Minimum: 1 + rng.NextInt(3))).ToList();
            var locked = Enumerable.Range(0, t).Select(_ => rng.NextInt(6) == 0).ToArray();
            int reloc = 1 + rng.NextInt(6);
            long seed = rng.NextLong();
            var a = C1TemporalDp.Solve(row, k, rules.Select(r => new C1TemporalDp.Rule(r.Days, r.Minimum)).ToList(), locked, reloc, seed);
            var b = C1TemporalDpReference.Solve(row, k, rules.Select(r => new C1TemporalDpReference.Rule(r.Days, r.Minimum)).ToList(), locked, reloc, seed);
            if (a != null) nonNull++;
            Assert.Equal(b?.TargetDays, a?.TargetDays);
            Assert.Equal((b?.Fires, b?.ChangedCells, b?.Relocations), (a?.Fires, a?.ChangedCells, a?.Relocations));
        }
        Assert.True(nonNull > 300, $"答えのある場面が少なすぎる: {nonNull}");
    }
}
