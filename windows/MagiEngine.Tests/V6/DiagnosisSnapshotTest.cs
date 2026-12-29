using System.Text;
using System.Text.RegularExpressions;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>
/// 全面改修 P0 の安全網（Android <c>docs/overhaul_design.md</c> §6.1 の 3）。6 fixture について <c>V6SanityPort.Build</c> の診断
/// （警告・注記・設定の案内・不可能な希望など）を Android が生成した基準版の写しと照合する。
/// <c>wishFingerprint</c> は言語ごとの値（<see cref="WishDiagnosis.Fingerprint"/>、保存しない）なので有無だけを比べる。
/// 直す場所の名前（条件タブの区分と節）は、画面の分け方が Android と違うので伏せて比べる。
/// </summary>
public class DiagnosisSnapshotTest
{
    [Fact]
    public void DiagnosisMatchesTheBaselineSnapshotForEveryFixture()
    {
        foreach (var name in CheckerSnapshotTest.Fixtures)
        {
            var actual = Render(V6SanityPort.Build(CheckerSnapshotTest.Load(name)));
            var expected = Mask(CheckerSnapshotTest.ReadSnapshot($"diagnosis_{name}.txt"));
            Assert.True(expected == Mask(actual), $"診断が基準版と違う（{name}）\n{actual}");
        }
    }

    private static string Mask(string s) => Regex.Replace(Regex.Replace(s, "wishFingerprint=-?[0-9]+", "wishFingerprint=#"),
        "『(月次条件|職員管理|年間マスター)』(の『[^』]+』)?(のいちばん上|の一覧|の担当可否|のシフト種別|のグループ(?=で))?", "『場所』");

    private static string Render(V6SanityReport r)
    {
        var sb = new StringBuilder();
        void Line(string s) => sb.Append(s).Append('\n');
        Line($"ok={KotlinText.Of(r.Ok)}");
        foreach (var x in r.Warns) Line($"warn {x}");
        foreach (var x in r.Notes) Line($"note {x}");
        Line($"bits {r.LoadDataBitSummary}");
        foreach (var x in r.LoadDataBitDetails) Line($"bit {x}");
        foreach (var x in r.ShiftCountDiagnostics) Line($"shiftCount {KotlinText.Of(x)}");
        foreach (var x in r.ImpossibleWishes) Line($"impossible {KotlinText.Of(x)}");
        foreach (var x in r.DuplicateSeqConstraints) Line($"dupSeq {x}");
        foreach (var x in r.Guidance) Line($"guide {KotlinText.Of(x)}");
        return sb.ToString();
    }
}
