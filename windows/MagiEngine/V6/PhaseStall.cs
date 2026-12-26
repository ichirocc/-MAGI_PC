using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 探索の 1 段だけの停滞の見張り（Kotlin <c>PhaseStall</c>、Android 3.727.188）。段の中の最良が limitMs 改善しなければ、その段だけを終わらせる。
/// 実行全体を止める見張り（V6FinalPort.Watchdog.cs）とは別で、止めたあとは次の段へ進む。limitMs が 0 なら何もしない。
/// </summary>
internal sealed class PhaseStall
{
    private readonly long _limitMs;
    private readonly Func<long> _now;
    private readonly object _lock = new();
    private ViolationReport? _best;
    private long _lastImprovedMs;

    public PhaseStall(long limitMs, Func<bool> outerStop, Func<long>? now = null)
    {
        _limitMs = limitMs;
        _now = now ?? EngineClock.NowMs;
        _lastImprovedMs = _now();
        Stop = limitMs <= 0L ? outerStop : () => outerStop() || _now() - Volatile.Read(ref _lastImprovedMs) > _limitMs;
    }

    public Func<bool> Stop { get; }

    /// <summary>進みの知らせを見張りながら、そのまま <paramref name="forward"/> へ渡す。</summary>
    public Action<string, ViolationReport?, long, long>? Watch(Action<string, ViolationReport?, long, long>? forward) =>
        _limitMs <= 0L ? forward : (phase, report, iters, elapsed) =>
        {
            if (report is not null)
            {
                lock (_lock)
                {
                    if (_best is null || UnifiedViolationChecker.BetterReport(report, _best))
                    {
                        _best = report;
                        Volatile.Write(ref _lastImprovedMs, _now());
                    }
                }
            }
            forward?.Invoke(phase, report, iters, elapsed);
        };
}
