using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 「おまかせ」の長い作成（Kotlin <c>MultiStart</c>、Android 3.727.179・188）: 短い作成を <see cref="Runs"/> 回以上して一番良い表を選び、
/// 残りの時間でその表だけを解き直す（<see cref="CpsatResolve.Polish"/>）。1 回の長い探索は出来が乱数で大きくばらつくので、選ぶ回数を持つほうが良い。
/// 1 回目は元の表から、2 回目からはそれまでの一番良い表を少し崩した所から始める。各回は探索の段ごとに停滞を見て早く次へ進み、空いた時間でもう 1 回つくる。
/// </summary>
public static class MultiStart
{
    public const int Runs = 3;

    /// <summary>これより短い時間は 1 回の作成のまま（1 回あたりの探索が足りなくなる）。</summary>
    public const int MinSec = 211;

    /// <summary>早く終わった時間で足す回の、探索の最短の秒数。31 秒は「違反集中→組み替え」になる最短。</summary>
    public const int MinExtraSec = 31;

    private const int MaxRuns = 12;

    /// <summary>探索の 1 段の停滞とみなす長さ（<see cref="PhaseStall"/>）。</summary>
    public const long PhaseStallMs = 4_000L;

    /// <summary>2 回目からは、それまでの一番良い表のこの割合のマスを崩した表から始める（毎回元の表から始めるより良い。測定は Android 3.727.188）。</summary>
    public const int KickPercent = 15;

    private const int ReserveSec = V6FinalPort.PostReserveSec + V6FinalPort.ChainReserveSec;

    /// <summary>1 回あたりの探索の秒数。全体（制限時間＋後処理＋玉突き）の 8 割を <see cref="Runs"/> 回で分け、2 割を最後の解き直しに残す。解き直しが使えないときは全部を回に使う。</summary>
    public static int SearchSec(int seconds, bool polish)
    {
        var all = seconds + ReserveSec;
        return (polish ? all * 4 / 5 : all) / Runs - ReserveSec;
    }

    /// <summary><paramref name="once"/>（秒・種・始める表（null＝元の表）・進みの知らせ）を <see cref="Runs"/> 回以上。知らせる採点はそれまでの最良より悪くしない。</summary>
    internal static async Task<V6FinalPort.ActionResult> Run(
        MagiState state, int seconds, long? seed, V6FinalPort.AlgorithmLabel label, Action<string, ViolationReport?, long, long>? onProgress,
        Func<int, long?, int[][]?, Action<string, ViolationReport?, long, long>?, Task<V6FinalPort.ActionResult>> once,
        CancellationToken cancellationToken, bool quantitativeRangeEval = false, long phaseStallMs = 0L)
    {
        var startMs = EngineClock.NowMs();
        var endMs = startMs + (seconds + ReserveSec) * 1000L;
        var canPolish = PolishGate.CpsatCohortPolish && CpsatBridge.Available;
        var results = new List<V6FinalPort.ActionResult>();
        V6FinalPort.ActionResult? best = null;
        var problem = ScheduleUtil.CachedProblem(state, quantitativeRangeEval);
        var each = SearchSec(seconds, canPolish);
        var runsEndMs = startMs + (each + ReserveSec) * 1000L * Runs;
        for (var n = 0; n < MaxRuns; n++)
        {
            // 早く終わった回があれば、残りに収まる長さでもう 1 回つくる（phaseStallMs）。
            var sec = n < Runs ? each : (int)Math.Min(each, (runsEndMs - EngineClock.NowMs()) / 1000 - ReserveSec);
            if (n >= Runs && (phaseStallMs <= 0L || sec < MinExtraSec)) break;
            var kept = best;
            var from = kept is null ? null : V6NativeOptimizer.Perturb(state, kept.Schedule, new JavaRandom((seed ?? startMs) + 1000L * n), KickPercent / 100.0, quantitativeRangeEval);
            var r = await once(sec, seed is { } s ? s + 1000L * n : null, from, onProgress is null ? null : (phase, rep, iters, ms) =>
                onProgress(phase, rep is not null && kept is not null && !UnifiedViolationChecker.BetterReport(rep, kept.Report) ? kept.Report : rep, iters, ms)).ConfigureAwait(false);
            results.Add(r);
            // 崩した表から始めた回は、固定した回数がそれまでの一番良い表より外れていたら採らない（回の中の番兵は崩した表と比べるので見えない）。
            if (kept is null || (UnifiedViolationChecker.BetterReport(r.Report, kept.Report) && !V6SearchOperators.ExactPinRegression(problem, kept.Schedule, r.Schedule))) { best = r; V6NativeOptimizer.KeepBest(r); }
            // 違反が無い、または証明された下限に届いた表は、もう一度つくっても良くならない。
            if (r.Report.Total == 0 || r.Bound?.StoppedByGap == true) break;
        }
        var chosen = best!;
        var toldMs = 0L;
        // 解き直しは呼び出しの糸を待たせるので、裏で走らせる（画面の糸から呼ばれる）。
        var polished = !canPolish ? null : await Task.Run(() => CpsatResolve.Polish(state, problem, chosen.Schedule,
            chosen.Schedule, chosen.Report, endMs - EngineClock.NowMs(), seed ?? startMs, () => cancellationToken.IsCancellationRequested, () =>
            {
                var now = EngineClock.NowMs();
                if (now - toldMs >= 1_000L) { toldMs = now; onProgress?.Invoke($"{V6FinalPort.CohortPhase} 最大{(endMs - startMs) / 1000}秒", chosen.Report, 0L, now - startMs); }
            })).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Merge(chosen, results, polished, seconds, EngineClock.NowMs() - startMs, label);
    }

    /// <summary>選んだ回の結果に、全体の時間・ほかの回の表・最後の解き直しを反映する。</summary>
    private static V6FinalPort.ActionResult Merge(V6FinalPort.ActionResult chosen, List<V6FinalPort.ActionResult> results, CpsatResolve.Polished? polished,
        int seconds, long totalMs, V6FinalPort.AlgorithmLabel label)
    {
        var schedule = polished?.Board ?? chosen.Schedule;
        var report = polished?.Report ?? chosen.Report;
        var same = polished?.Took != true;
        var log = new MirrorLog(tag: "何回かつくって選ぶ", message: string.Join("／", results.Select((r, n) =>
                $"{n + 1}回目 必須{r.Report.Hard}・重み{(long)r.Report.WeightedScore}{(ReferenceEquals(r, chosen) ? "（採用）" : "")}")) +
            (polished is null ? "" : $"／最後の解き直し: {polished.Line}") + "。以降の行は採用した回の記録");
        var logs = new[] { log }.Concat(chosen.Logs).ToList();
        var others = results.Where(r => !ReferenceEquals(r, chosen))
            .OrderBy(r => r.Report, Comparer<ViolationReport>.Create((a, b) => UnifiedViolationChecker.BetterReport(a, b) ? -1 : UnifiedViolationChecker.BetterReport(b, a) ? 1 : 0))
            .Select(r => r.Schedule);
        var finalKey = new BoardKey(schedule);
        return chosen with
        {
            Schedule = schedule, Report = report with { Logs = logs }, Phase = $"optimize:{label.Tech}", Logs = logs,
            Post = same ? chosen.Post : null,
            Alternatives = others.Concat(chosen.Alternatives).Where(b => !new BoardKey(b).Equals(finalKey)).DistinctBy(b => new BoardKey(b)).Take(SeesawRelink.MaxTradeoffs).ToList(),
            Stop = chosen.Stop is { } st ? st with { UsedSec = (int)(totalMs / 1000), BudgetSec = seconds, RemainingHard = report.Hard } : null,
            Bound = chosen.Bound is { } b0 ? b0 with { AdoptedWeighted = report.WeightedScore, Gap = report.Hard == b0.HardBound ? CpsatCoRun.Gap(report.WeightedScore, b0.WeightedBound) : null } : null,
            Time = new V6FinalPort.TimeSummary(totalMs,
                results.Select((r, n) => ($"{n + 1}回目", r.Time?.TotalMs ?? 0L)).Append(("最後の解き直し", Math.Max(totalMs - results.Sum(r => r.Time?.TotalMs ?? 0L), 0L))).ToList(),
                chosen.Time?.PostTop ?? Array.Empty<(string, long)>(), totalMs > (seconds + ReserveSec + 2) * 1000L),
            PinBlocks = same ? chosen.PinBlocks : null,
        };
    }
}
