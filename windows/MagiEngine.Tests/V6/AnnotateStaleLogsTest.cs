using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>Kotlin <c>SessionRegressionTest.annotateStaleLogsIfRegressed_marksEachLineOnlyWhenRegressed</c> の写し。</summary>
public class AnnotateStaleLogsTest
{
    [Fact]
    public void AnnotateStaleLogsIfRegressed_MarksEachLineOnlyWhenRegressed()
    {
        var logs = new List<MirrorLog>
        {
            new(tag: "CovORelief", message: "人員過剰の退避: covO 30->28"),
            new(tag: "C1Polish", message: "期間要件(c1)研磨: c1 2->2"),
        };
        var marked = V6FinalPort.AnnotateStaleLogsIfRegressed(logs, "重み付きスコアが悪化しました: 100 -> 120");
        Assert.All(marked, l => Assert.StartsWith("[棄却盤面の観測] ", l.Message));
        Assert.Equal("[棄却盤面の観測] 人員過剰の退避: covO 30->28", marked[0].Message);
        Assert.Equal(logs, V6FinalPort.AnnotateStaleLogsIfRegressed(logs, null));
    }
}
