using System.Collections.Concurrent;

namespace MagiApp.ViewModels.Tests.TestSupport;

/// <summary>
/// 実アプリの UI スレッド（<c>DispatcherQueueSynchronizationContext</c>）の代わり。Post された継続を溜めておき、
/// テストが <see cref="RunUntil"/> で回したときだけテストのスレッドで走らせる。xUnit の <c>AsyncTestSyncContext</c> は
/// 継続をスレッドプールへ投げるだけなので、背景の違反チェック（最小データで約 0.3 ms）の完了がテスト本体の次の行と
/// 並行して走り、「まだ終わっていない」前提のアサーションが順序しだいで落ちる。
/// 裏の計算（<c>Task.Run</c>）は、画面のスレッドが処理を終えるか待ちに入るまで始めない。<c>await</c> より先に計算が終わると継続は列を通らず
/// その場で続くので、混んだ機械では「列で順番を待っている」場面にならないことがある。
/// </summary>
internal sealed class QueuedSyncContext : SynchronizationContext
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    /// <summary>この列の上で始めた計算に付いて行く印。プールのスレッドが計算を始める直前に通知が来るので、そこで待たせる。</summary>
    private static readonly AsyncLocal<QueuedSyncContext?> Origin = new(e => { if (e.ThreadContextChanged) e.CurrentValue?.HoldWhileUiIsBusy(); });
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly ManualResetEventSlim _uiFree = new(true);
    private int _uiThread;

    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    /// <summary>このスレッドの同期コンテキストを差し替えて <paramref name="body"/> を走らせ、終わったら戻す。</summary>
    public void Run(Action body)
    {
        var (prev, origin) = (Current, Origin.Value);
        SetSynchronizationContext(this);
        Origin.Value = this;
        try { SetUiFree(false, body); }
        finally { Origin.Value = origin; SetSynchronizationContext(prev); }
    }

    /// <summary>継続が 1 つ届くまで待つ（走らせはしない）。</summary>
    public void WaitForPosted() => SetUiFree(true, () =>
    {
        if (!SpinWait.SpinUntil(() => !_queue.IsEmpty, Timeout)) throw new TimeoutException("no continuation was posted");
    });

    /// <summary>継続が届くのを待って 1 つだけ走らせる（待ちが続く処理を 1 段ずつ進める）。</summary>
    public void RunNextPosted()
    {
        WaitForPosted();
        if (_queue.TryDequeue(out var item)) Run(() => item.Callback(item.State));
    }

    /// <summary><paramref name="task"/> が終わるまで、届いた継続をこのスレッドで順に走らせる。</summary>
    public void RunUntil(Task task)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!task.IsCompleted)
        {
            while (!task.IsCompleted && _queue.TryDequeue(out var item)) Run(() => item.Callback(item.State));
            if (task.IsCompleted) break;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("task did not complete");
            SetUiFree(true, () => SpinWait.SpinUntil(() => !_queue.IsEmpty || task.IsCompleted, TimeSpan.FromMilliseconds(50)));
        }
    }

    private void SetUiFree(bool free, Action during)
    {
        var before = _uiFree.IsSet;
        _uiThread = Environment.CurrentManagedThreadId;
        if (free) _uiFree.Set(); else _uiFree.Reset();
        try { during(); }
        finally { if (before) _uiFree.Set(); else _uiFree.Reset(); }
    }

    private void HoldWhileUiIsBusy()
    {
        if (Environment.CurrentManagedThreadId != _uiThread) _uiFree.Wait(Timeout);
    }
}
