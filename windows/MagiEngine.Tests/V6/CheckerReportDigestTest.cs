using System.Collections;
using System.Security.Cryptography;
using System.Text;
using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>
/// <see cref="UnifiedViolationChecker.Check"/> の出力全体（Logs を除く）を、4 つの実データ fixture から作った乱択盤面 2000 枚で
/// 1 つのダイジェストに固定する。Kotlin <c>CheckerReportDigestTest.kt</c> の移植。乱数列が Kotlin と異なるため期待値は C# 独自で、
/// 割当削減の移植（be28bba）の前後で同じ値になることを確かめてある。
/// </summary>
public class CheckerReportDigestTest
{
    private static MagiState Load(string name) => StateJsonSerializer.Parse(FixtureLoader.ReadRaw(name));

    private static string Fmt(object? v) => v switch
    {
        null => "null",
        string s => s,
        IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(Fmt)) + "]",
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!,
    };

    private static void Map<TV>(StringBuilder sb, string tag, IReadOnlyDictionary<string, TV> m)
    {
        sb.Append(tag).Append('{');
        foreach (var (k, v) in m) sb.Append(k).Append('=').Append(Fmt(v)).Append(';');
        sb.Append('}');
    }

    private static string Canon(ViolationReport r)
    {
        var sb = new StringBuilder();
        Map(sb, "v", r.Violations); Map(sb, "n", r.NeedViolations); Map(sb, "c", r.CountViolations);
        Map(sb, "cf", r.CellFamilies); Map(sb, "kf", r.CountFamilies); Map(sb, "nf", r.NeedFamilies);
        Map(sb, "b", r.Breakdown); Map(sb, "d", r.DistLocations);
        sb.Append("t=").Append(r.Total).Append(";h=").Append(r.Hard).Append(";s=").Append(r.Soft);
        sb.Append(";w=").Append(BitConverter.DoubleToInt64Bits(r.WeightedScore)).Append(";r=").Append(Fmt(r.C1Runs)).Append('\n');
        return sb.ToString();
    }

    [Fact]
    public void CheckerReportDigestIsStable()
    {
        var fixtures = new[] { "oct2026_grid_state.json", "golden_state.json", "sept2026_state.json", "sample_state_v6.json" }.Select(Load).ToArray();
        using var md = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // fixture ごとにまとめて回す＝CachedProblem の 1 件キャッシュが当たる（交互だと 2000 回作り直す）。
        // 乱数は JavaRandom（System.Random は .NET のバージョン間で数列を保証しない）。
        for (var fi = 0; fi < fixtures.Length; fi++)
        {
            var st = fixtures[fi];
            var rnd = new JavaRandom(20260929L + fi);
            for (var n = fi; n < 2000; n += fixtures.Length)
            {
                var s = st.Schedule.ToIntArray2D();
                var k = st.Shifts.Count;
                var flips = n % 10 == 0 ? s.Length * (s.FirstOrDefault()?.Length ?? 0) : 1 + rnd.NextInt(40);
                for (var f = 0; f < flips; f++)
                {
                    var i = rnd.NextInt(s.Length);
                    var j = rnd.NextInt(s[i].Length);
                    s[i][j] = rnd.NextInt(k + 1) - 1;
                }
                md.AppendData(Encoding.UTF8.GetBytes(Canon(UnifiedViolationChecker.Check(st, s, quantitativeRangeEval: n % 7 == 0))));
            }
        }
        // 不一致なら全桁を出す（Assert.Equal の文字列差分は途中で切れて、期待値の更新に使えない）。
        var hex = Convert.ToHexString(md.GetHashAndReset()).ToLowerInvariant();
        Assert.True(hex == Expected, $"digest={hex}");
    }

    /// <summary>backlog#42(h)⑤: 1 件のクラス列も読み取り専用（蓄積用の List を外へ出さない）。</summary>
    [Fact]
    public void SingleClassFamilyListsAreReadOnly()
    {
        var st = Load("oct2026_grid_state.json");
        var r = UnifiedViolationChecker.Check(st, st.Schedule.ToIntArray2D());
        var singles = r.CellFamilies.Values.Concat(r.CountFamilies.Values).Concat(r.NeedFamilies.Values).Where(l => l.Count == 1).ToList();
        Assert.NotEmpty(singles);
        foreach (var l in singles)
        {
            Assert.False(l is List<string>);
            Assert.Throws<NotSupportedException>(() => ((IList<string>)l).Add("x"));
        }
    }

    // weightedScore を含むので重みを変えると動く（3.647.0 fair 2→5 で更新。旧: 7936ccc7…）。Breakdown のキーも含むので族を足すと動く
    // （3.653.0 extWish 追加＝全報告に extWish=0 が増える。旧: 1a2feb00…）。乱数を JavaRandom・fixture ごとの順へ変えて取り直し（旧: ebf3caea…）。
    // [2026-10-26] c1 50→90・c3mn 90→50（旧: 428718c8…）。[2026-10-30] high 25→50・c3mn 50→25（旧: 2f106efc…）。
    // Android 3.727.77 fair＝偏差の和＋最大（旧: c6cec8e5…）。
    private const string Expected = "606e3eeddd61ebfc2f1473860e194a83b13fadad22db1b5d179c10f045df231c";   // [Android 3.727.156] 族 allHands を追加（このキーを除くと旧 ca073cbb… と一致）、[Android 3.727.146] 族 freeDay を追加、[Android 3.727.111] c1＝まとまりの不足量の和の 2 乗、[Android 3.727.109] 族 gap を追加
}
