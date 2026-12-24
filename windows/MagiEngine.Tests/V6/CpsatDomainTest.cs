using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>CP-SAT の定義域の判定（<see cref="CpsatCoRun.InDomain"/>＝下限が当てはまる盤面か）。Kotlin <c>CpsatDomainTest</c> の写し。</summary>
public class CpsatDomainTest
{
    private readonly Problem _p;
    private readonly int[][] _input;

    public CpsatDomainTest()
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("oct2026_grid_state.json"));
        _p = new Problem(st);
        _input = ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), _p);
    }

    /// <summary>探索の起点と同じ形: 希望・手動固定のマスはその値、空きは置ける値、ほかは入力のまま。</summary>
    private int[][] Start() => Enumerable.Range(0, _p.S).Select(i => Enumerable.Range(0, _p.T).Select(j =>
        _p.WishLocked(i, j) ? _p.LockTo(i, j)
        : _input[i][j] >= 0 ? _input[i][j]
        : Enumerable.Range(0, _p.K).Where(k => _p.MayPlaceAt(i, j, k)).DefaultIfEmpty(_p.RestIdx ?? -1).First()).ToArray()).ToArray();

    private (int I, int J, int K) FreeCell(Func<int, int, int, bool> pred) =>
        (from i in Enumerable.Range(0, _p.S) from j in Enumerable.Range(0, _p.T) where !_p.WishLocked(i, j)
         from k in Enumerable.Range(0, _p.K) where k != _input[i][j] && pred(i, j, k) select (i, j, k)).First();

    [Fact]
    public void startBoardIsInDomain() => Assert.True(CpsatCoRun.InDomain(_p, _input, Start()));

    [Fact]
    public void placeableValueStaysInDomain()
    {
        var (i, j, k) = FreeCell(_p.MayPlaceAt);
        var b = Start(); b[i][j] = k;
        Assert.True(CpsatCoRun.InDomain(_p, _input, b));
    }

    [Fact]
    public void valueTheOptimizerMayNotPlaceIsOutOfDomain()
    {
        var (i, j, k) = FreeCell((a, b2, c) => !_p.MayPlaceAt(a, b2, c));
        var b = Start(); b[i][j] = k;
        Assert.False(CpsatCoRun.InDomain(_p, _input, b));
    }

    [Fact]
    public void wishCellTakesTheWishOrTheInputOnly()
    {
        var (i, j) = (from a in Enumerable.Range(0, _p.S) from c in Enumerable.Range(0, _p.T) where _p.WishLocked(a, c) && !_p.Pinned(a, c) select (a, c)).First();
        var other = Enumerable.Range(0, _p.K).First(k => k != _p.LockTo(i, j) && k != _input[i][j]);
        var b = Start(); b[i][j] = other;
        Assert.False(CpsatCoRun.InDomain(_p, _input, b));
        var inp = _input.Select(r => (int[])r.Clone()).ToArray(); inp[i][j] = other;
        Assert.True(CpsatCoRun.InDomain(_p, inp, b));
    }
}
