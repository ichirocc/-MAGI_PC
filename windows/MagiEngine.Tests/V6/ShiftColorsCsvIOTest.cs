using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>シフトの色だけの CSV（<see cref="ShiftColorsCsvIO"/>）。Kotlin <c>ShiftColorsCsvIOTest</c> と 1 対 1。</summary>
public class ShiftColorsCsvIOTest
{
    private static MagiState Load(string name) => StateJsonSerializer.Parse(FixtureLoader.ReadRaw(name + ".json"));

    [Theory]
    [InlineData("golden_state")]
    [InlineData("sample_state_v6")]
    [InlineData("sept2026_state")]
    [InlineData("blocked_covu_state")]
    public void RoundTripsOnFixtures(string f)
    {
        var st = Load(f);
        var expected = st.ShiftColors.Where(kv => st.Shifts.Any(s => s.Kigou == kv.Key)).OrderBy(kv => kv.Key).ToList();
        var r = ShiftColorsCsvIO.ParseUpsert(ShiftColorsCsvIO.Build(st), st);
        Assert.NotNull(r);
        Assert.Equal(expected.Count, r!.Updated);
        Assert.Empty(r.UnknownKigou);
        Assert.Empty(r.InvalidHex);
        Assert.Equal(expected, r.State.ShiftColors.OrderBy(kv => kv.Key).ToList());
    }

    [Fact]
    public void ViolationColorsAreExcludedFromExport()
    {
        var st = Load("golden_state");
        st = st with { ShiftColors = new Dictionary<string, string>(st.ShiftColors) { ["__vio__"] = "#B71C1C" } };
        Assert.DoesNotContain("__vio__", ShiftColorsCsvIO.Build(st));
    }

    [Fact]
    public void UpsertLeavesUnlistedKigouUntouched()
    {
        var st = Load("golden_state");
        var (kigou0, kigou1) = (st.Shifts[0].Kigou, st.Shifts[1].Kigou);
        st = st with { ShiftColors = new Dictionary<string, string>(st.ShiftColors) { [kigou1] = "#abcdef" } };
        var r = ShiftColorsCsvIO.ParseUpsert($"記号,色\n{kigou0},#123456\n", st)!;
        Assert.Equal(1, r.Updated);
        Assert.Equal("#123456", r.State.ShiftColors[kigou0]);
        Assert.Equal("#abcdef", r.State.ShiftColors[kigou1]);
    }

    [Fact]
    public void UnknownKigouIsSkippedAndCounted()
    {
        var r = ShiftColorsCsvIO.ParseUpsert("記号,色\n存在しない記号,#123456\n", Load("golden_state"))!;
        Assert.Equal(0, r.Updated);
        Assert.Equal(1, r.UnknownKigou["存在しない記号"]);
        Assert.False(r.State.ShiftColors.ContainsKey("存在しない記号"));
    }

    [Fact]
    public void InvalidHexIsSkippedAndCounted()
    {
        var st = Load("golden_state");
        var kigou0 = st.Shifts[0].Kigou;
        var r = ShiftColorsCsvIO.ParseUpsert($"記号,色\n{kigou0},red\n", st)!;
        Assert.Equal(0, r.Updated);
        Assert.Equal(1, r.InvalidHex[kigou0]);
        Assert.Equal(st.ShiftColors.GetValueOrDefault(kigou0), r.State.ShiftColors.GetValueOrDefault(kigou0));
    }

    [Fact]
    public void BlankOrUnclosedQuoteCsvIsRejected()
    {
        var st = Load("golden_state");
        Assert.Null(ShiftColorsCsvIO.ParseUpsert("", st));
        Assert.Null(ShiftColorsCsvIO.ParseUpsert("記号,色\n\"未閉,#123456\n", st));
    }
}
