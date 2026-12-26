using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>「直せない理由」のカードに並ぶ種類（Kotlin <c>UnfixableRowsTest</c> の 1 対 1 移植）。</summary>
public class UnfixableRowsTest
{
    [Fact]
    public void EmptyWhenNothingIsStuck()
    {
        Assert.Empty(CellSheetLogic.UnfixableRows(new UiState()));
        Assert.Empty(CellSheetLogic.UnfixableRows(new UiState
        {
            CoverageDiag = new CoverageDiagnosis(0, 0, 0, Array.Empty<CoverageShortfall>(), Array.Empty<string>(), 0, Array.Empty<CoverageSurplus>()),
            C1Plateau = new C1PlateauDiagnosis(0, Array.Empty<C1PlateauEntry>()),
        }));
    }

    [Fact]
    public void OnlyKindsWithContentHardFirst()
    {
        var rows = CellSheetLogic.UnfixableRows(new UiState
        {
            CoverageDiag = new CoverageDiagnosis(0, 0, 0, Array.Empty<CoverageShortfall>(), Array.Empty<string>(), 2, Array.Empty<CoverageSurplus>()),
            C1Plateau = new C1PlateauDiagnosis(3, Array.Empty<C1PlateauEntry>()),
            ObservedPinBlockedAttempts = 7,
        });
        Assert.Equal(new[] { UnfixableKind.Coverage, UnfixableKind.C1, UnfixableKind.Pin }, rows.Select(r => r.Kind));
        Assert.Equal(new[] { "人員過剰", "期間の制約", "回数の固定" }, rows.Select(r => r.Title));
        Assert.Equal(new[] { "過剰 2人", "残り 3件（原因は未確定）", "見送った手 7回以上" }, rows.Select(r => r.Sub));
        Assert.DoesNotContain(rows, r => r.Hard);
    }
}
