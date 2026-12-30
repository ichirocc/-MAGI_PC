using System.Threading;
using System.Threading.Tasks;
using MagiEngine;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>
/// [フェーズ9 ピース6] <c>MagiViewModel.kt</c> の診断/レポート集約パイプライン
/// （<c>Analysis</c>/<c>analyzeParallel</c>/<c>pushReport</c>/<c>makeUi</c>、およびそれらが依存する
/// <c>boardKey</c>/<c>stateKey</c>/<c>setPolishDiagnostics</c>/<c>compressDiagLogs</c> と付随キャッシュ
/// フィールド一式）の移植。
///
/// [なぜピース5より先に必要だったか] このピースは元のKotlinソースではファイル末尾（3300行台）に
/// あるが、<c>loadAsync</c>（ピース5の直後に予定していた次の範囲）を含め、盤面/入力を丸ごと差し替える
/// ほぼ全てのメソッドが <c>pushReport(...)</c> を呼ぶ——<c>pushReport</c> が存在しない限り、それらの
/// メソッドは意味のある形で移植できない。そのため、テキスト上の出現順ではなく依存関係を優先し、
/// このピースを <c>loadAsync</c> クラスタより先に移植する。
///
/// [Analysis を internal にした理由] Kotlin原本の <c>private data class Analysis</c> はテストが
/// 存在しないため一度も直接検証されていない。このC#移植では、重い並列解析
/// （<see cref="AnalyzeParallelAsync"/>）を経由せず <see cref="MakeUi"/> のフィールド写像そのものを
/// 直接検証できるようにするため、確立済みの規約（ピース5の各メンバ参照）に倣い internal とする。
/// </summary>
public sealed partial class MagiViewModel
{
    /// <summary>
    /// makeUi の重い解析4パスの出力を束ねる不変ホルダ。純関数の出力のみを保持するため、
    /// どのスレッドで生成しても安全（背景スレッドで作りメインへ受け渡せる）。
    /// </summary>
    internal sealed record Analysis(
        V6PortReport V6,
        V6SanityReport Sanity,
        CoverageDiagnosis? CoverageDiag,
        ForbiddenRunDiagnosis? ForbiddenDiag,
        IReadOnlyList<string> V6Logs,
        IReadOnlyList<string> RawDiagLogs);

    // ===== 診断ログ／研磨診断のキャッシュ（いずれも「直近1回ぶん」の観測。盤面から再計算できない） =====

    private IReadOnlyList<string> _rawDiagLogs = Array.Empty<string>();

    /// <summary>[3.408.0] <see cref="_rawDiagLogs"/> を作ったエンジン実行の通し番号。</summary>
    private int _lastDiagSerial;

    /// <summary>[3.408.0] <see cref="_lastRunDiagLogs"/> を作ったエンジン実行の通し番号。</summary>
    private int _lastRunDiagSerial;

    private IReadOnlyList<string> _lastRunDiagLogs = Array.Empty<string>();
    private string _lastRunDiagLabel = "";
    private long _lastRunDiagAtMs;

    /// <summary>入力を維持した（結果を採用しなかった）エンジン実行の診断。表示中の勤務表の診断とは混ぜず、書き出しで別欄に出す。
    /// 採用した実行が来たら消す（古い不採用の記録を最新と取り違えないため）。</summary>
    private IReadOnlyList<string> _rejectedRunDiagLogs = Array.Empty<string>();
    private int _rejectedRunDiagSerial;
    private long _rejectedRunDiagAtMs;

    /// <summary>
    /// [3.322.0] 直近の最適化で「窓の要件(c1)がなぜ直せなかったか」の構造化診断。
    /// 研磨が候補を作って却下した記録が唯一の根拠＝盤面から再計算できないため保持する
    /// （CoverageDiag/ForbiddenDiag が毎回作り直せるのとはここが違う）。
    /// </summary>
    private C1PlateauDiagnosis? _lastC1Plateau;

    /// <summary>
    /// [3.323.0] 直近の最適化で、厳密ピン(lo==hi)だけが止めた手の**計測できた**試行数。
    /// `isBetter` が採用を認めた手をピンのガードだけが却下した回数。ただし全件ではない
    /// （<see cref="PinBlockAttribution"/> の注記参照）。
    /// </summary>
    private int _lastObservedPinAttempts;

    /// <summary>[3.326.0] どのピン(職員,シフト)が何回止めたか。緩和対象の提示に使う。</summary>
    private PinBlockAttribution? _lastPinBlocks;

    /// <summary>
    /// [3.324.0/外部レビュー] 上の2つは「その盤面で研磨が却下した記録」であって盤面から再計算できない。
    /// よって**どの盤面に対する観測か**を指紋で持ち、盤面が変わったら自動的に黙る。
    /// 手編集・元に戻す・データ読込・CSV取込・初期解生成…と変更サイトごとにフックを足す方式は
    /// 必ずどこかを漏らすので、MakeUi 側で毎回突き合わせる自己無効化にする。
    /// </summary>
    private long _lastDiagBoardKey;

    /// <summary>[3.327.0→3.328.0] 診断を取ったときの入力の指紋。設定が編集されたら診断は失効する。</summary>
    private long _lastDiagStateKey;

    /// <summary>[テスト可視性のためinternal化] 盤面の内容から決まる指紋。実体は <see cref="StateFingerprint.OfBoard"/>（3.694.0、操作ログの盤面指紋と同じ式）。</summary>
    internal static long BoardKey(int[][] schedule) => StateFingerprint.OfBoard(schedule);

    /// <summary>
    /// [3.328.0/外部レビュー → 3.330.0 で v6 へ移動] 勤務表の意味を決める入力すべての指紋。
    /// 実体は <see cref="StateFingerprint"/>（プラットフォーム非依存＝ホストでテストできる）。
    /// </summary>
    internal static long StateKey(MagiState st) => StateFingerprint.Of(st);

    /// <summary>
    /// [テスト可視性のためinternal化] 研磨診断を「この盤面のもの」として保存する。null/0 は診断なし。
    /// </summary>
    internal void SetPolishDiagnostics(
        C1PlateauDiagnosis? plateau,
        int observedPinBlockedAttempts,
        int[][] forSchedule,
        PinBlockAttribution? pinBlocks = null)
    {
        _lastC1Plateau = plateau;
        _lastObservedPinAttempts = observedPinBlockedAttempts;
        _lastPinBlocks = pinBlocks;
        var fresh = plateau is not null || observedPinBlockedAttempts > 0;
        _lastDiagBoardKey = fresh ? BoardKey(forSchedule) : 0L;
        _lastDiagStateKey = fresh ? (_state is not null ? StateKey(_state) : 0L) : 0L;
    }

    /// <summary>
    /// [テスト可視性のためinternal化] 診断ログのスパム抑制。RSI/ALNS の各ラウンド・各リスタート・
    /// EarlyChain などで同種の行が大量に出るため、(1) 連続する重複行を「×N」に畳み、(2) それでも
    /// 上限を超える場合は頭7割＋尾3割に圧縮する。全文が必要な場合は「ログ出力（テキスト/JSON）」で取得する想定。
    /// </summary>
    internal static List<string> CompressDiagLogs(IReadOnlyList<string> lines, int cap = 200)
    {
        if (lines.Count <= 1) return lines.ToList();
        var collapsed = new List<string>(lines.Count);
        var i = 0;
        while (i < lines.Count)
        {
            var j = i + 1;
            while (j < lines.Count && lines[j] == lines[i]) j++;
            var n = j - i;
            collapsed.Add(n > 1 ? $"{lines[i]}  ×{n}" : lines[i]);
            i = j;
        }
        if (collapsed.Count <= cap) return collapsed;
        var head = cap * 7 / 10;
        var tail = cap - head;
        var result = new List<string>(cap + 1);
        result.AddRange(collapsed.Take(head));
        result.Add($"… 中略 {collapsed.Count - head - tail} 行省略（全文は「ログ出力」で取得） …");
        result.AddRange(collapsed.Skip(collapsed.Count - tail));
        return result;
    }

    /// <summary>
    /// [テスト可視性のためinternal化] makeUi が必要とする4つの重い解析を並列実行する。
    /// 4パス（Analyze/Build/DiagnoseCoverage/BuildViolationDebug）は同じ不変入力にのみ依存し
    /// 相互参照しない純関数なので、Task.Run で別スレッドへ逃がして同時実行でき、壁時計時間が
    /// sum(パス)→max(パス) に短縮される（最重量は全制約走査の BuildViolationDebug）。
    /// インスタンス状態には一切触れないため static（Kotlin原本は private suspend fun だが this を
    /// 使わない＝<see cref="OpDays"/> と同じ「純粋なら static」の規約）。
    /// </summary>
    /// <param name="ct">
    /// [キャンセルの扱い] <c>MagiEngine</c> 側の4診断関数はいずれも <see cref="CancellationToken"/> を
    /// 取らない（Phase 2-7 の時点で純粋な同期関数として確定済み）ため、<c>Task.Run</c> に渡した
    /// <paramref name="ct"/> は「まだ開始していないタスクの開始を止める」効果のみ（開始済みタスクは
    /// 最後まで走る）——これは Kotlin のコルーチンが <c>ensureActive()</c> を呼ばない限りキャンセル後も
    /// 走り切るのと同じ性質。<see cref="PushReportAsync"/> の <c>nonCancellable</c> は
    /// <see cref="CancellationToken.None"/> を渡すことで Kotlin の <c>withContext(NonCancellable)</c> と
    /// 同じ効果（呼び出し元の ct を無視して必ず完走する）を得る。
    /// </param>
    internal static async Task<Analysis> AnalyzeParallelAsync(
        MagiState st, int[][] schedule, ViolationReport report, CancellationToken ct = default)
    {
        // [3.409.26/構造化並行性の欠落を修正] Kotlin原本の coroutineScope { async {...} } は「兄弟いずれかの
        // 失敗・呼び出し元キャンセルが確実に兄弟へ伝播する」構造化並行性を持つ（クラスKDoc L2311参照）。
        // 直前までの実装は5本の Task.Run を素の ct だけで独立に起動しており、どれか1本が例外を投げても
        // 他の4本には何も伝わらず、かつ全部を Task.WhenAll でまとめて待ってもいなかった——先に await した
        // タスクが投げると、まだ await していない残りタスクは背景で走り続け、後で「それも」例外を投げると
        // 誰にも観測されない UnobservedTaskException として静かに握り潰されていた（SaOptimizer.RunAsync の
        // linkedCts と同じ理由・同じ直し方）。ここで ct を linked source で束ね、5本すべてへ渡す。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var v6Task = Task.Run(() => V6PortAnalyzer.Analyze(st, schedule, report), cts.Token);
        var sanityTask = Task.Run(() => V6SanityPort.Build(st, schedule), cts.Token);
        // 人員不足(covU)または人員過剰(covO)が残る場合のみ原因診断（どの日/シフトが「充足不可」か
        // 「未到達」か／過剰がなぜ動かせないか）を算出しログに残す。
        var coverageTask = Task.Run(() =>
        {
            var d = V6PortAnalyzer.DiagnoseCoverage(st, schedule, report);
            return d.HasShortage || d.HasSurplus ? d : null;
        }, cts.Token);
        // [3.280.0] 禁止連続(c3n)が残る場合のみ「なぜ崩せないか」診断（CoverageDiag の c3n 版）。
        var forbiddenTask = Task.Run(() =>
        {
            if (report.Breakdown.GetValueOrDefault("c3n", 0) <= 0) return null;
            var d = V6PortAnalyzer.DiagnoseForbiddenRuns(st, schedule);
            return d.HasRuns ? d : null;
        }, cts.Token);
        // [デバッグ] 制約違反を家族ごとに「場所＋実値(必要/現状, 回数/下限上限, 誰/何日/シフト)」で出力。
        var vioDebugTask = Task.Run(() => V6SanityPort.BuildViolationDebug(st, schedule, report), cts.Token);

        try
        {
            // v6Logs は sanity/coverageDiag/forbiddenDiag に依存 → 依存先だけ先に await（依存グラフを尊重）。
            // 内部の待ち合わせは Ui に一切触れないため ConfigureAwait(false) で構わない
            // （PushReportAsync 側の外側の await は意図的に既定のまま＝クラスKDoc/PushReportAsync参照）。
            var sanity = await sanityTask.ConfigureAwait(false);
            var coverageDiag = await coverageTask.ConfigureAwait(false);
            var forbiddenDiag = await forbiddenTask.ConfigureAwait(false);

            var v6Logs = new List<string> { $"[I] LoadDataBit: {sanity.LoadDataBitSummary}" };
            v6Logs.AddRange(sanity.Warns.Select(w => $"[W] SanityCheck: {w}"));
            v6Logs.AddRange(sanity.Notes.Select(n => $"[I] V6Port: {n}"));
            v6Logs.AddRange(sanity.DuplicateSeqConstraints.Take(4).Select(d => $"[W] DuplicateSeq: {d}"));
            v6Logs.AddRange(sanity.Guidance.Take(12).Select(g => $"{(g.Neutral ? "[I] 設定の案内" : "[W] 設定ミス")}: {g.Where} — {g.Problem} → {g.Fix}"));
            // 12 件で切ると主因が無言で落ちる（Android 3.636.0）＝残りは件数と見出しだけ出す。
            if (sanity.Guidance.Count > 12)
                v6Logs.Add($"[I] 設定の案内: ほか {sanity.Guidance.Count - 12} 件（{string.Join("・", sanity.Guidance.Skip(12).Select(g => g.Where))}）＝全件は今月タブの設定の見直し");
            if (coverageDiag is not null) v6Logs.AddRange(coverageDiag.LogLines());
            if (forbiddenDiag is not null) v6Logs.AddRange(forbiddenDiag.LogLines());

            var mappedDiag = report.Logs.Select(l => $"[{l.Level}] {l.Tag}: {l.Message}").ToList();
            var vioDebug = await vioDebugTask.ConfigureAwait(false);
            var v6 = await v6Task.ConfigureAwait(false);

            return new Analysis(
                V6: v6,
                Sanity: sanity,
                CoverageDiag: coverageDiag,
                ForbiddenDiag: forbiddenDiag,
                V6Logs: v6Logs,
                // 出力用の全文（非圧縮）。表示は圧縮版（CompressDiagLogs）を使う。
                RawDiagLogs: v6Logs.Concat(mappedDiag).Concat(vioDebug).ToList());
        }
        catch (Exception)
        {
            // 兄弟パスへ即キャンセルを伝播（構造化並行性のfail-fast）。まだ開始していない Task.Run は
            // ここで止まる。既に開始済みの4診断関数はCancellationTokenを見ないため走り切るが（上の
            // パラメータKDoc参照）、その戻り値/例外も Task.WhenAll で必ず observe してから、最初の
            // 例外を `throw;` で再送出する——WhenAll 自体が投げる例外は無視する（主因は最初の例外）。
            cts.Cancel();
            try { await Task.WhenAll(v6Task, sanityTask, coverageTask, forbiddenTask, vioDebugTask).ConfigureAwait(false); }
            catch { /* 観測のみが目的。ここでの例外は握りつぶし、元の例外を主因として伝える */ }
            throw;
        }
    }

    /// <summary>
    /// [テスト可視性のためinternal化] 重い解析(<see cref="AnalyzeParallelAsync"/>)を実行し、その結果を
    /// <see cref="Ui"/> へ反映する共通経路。全 <see cref="MakeUi"/> 呼び出しをこの1経路へ集約する。
    /// </summary>
    /// <param name="nonCancellable">
    /// 停止(keep-best)経路から呼ぶ場合 true＝呼び出し元の <paramref name="ct"/> を無視し必ず解析を
    /// 完了させる（Kotlin原本の <c>withContext(NonCancellable)</c> に相当。<see cref="AnalyzeParallelAsync"/>
    /// のKDoc参照）。
    /// </param>
    /// <param name="runLabel">[3.379.0] エンジン実行の結果を押すときだけ非 null（"最適化" 等）。診断を退避する印。</param>
    /// <param name="transform">
    /// [_ui.update{it.copy(...)} の置き換え方針] Kotlin原本は <c>transform(base)</c> の結果を土台に
    /// <c>makeUi</c> が上書きする。この移植では「土台への変更」を <see cref="MakeUi"/> の**前**に
    /// <see cref="Ui"/> へ直接適用する（クラスKDoc参照）——結果として観測できる状態は同一になる
    /// （<see cref="MakeUi"/> が明示的に書き換えるフィールドと <paramref name="transform"/> が書き換える
    /// フィールドは、Kotlin原本の全呼び出し元で重複しない）。
    /// </param>
    /// <remarks>
    /// [ConfigureAwait の意図的な非対称] この <c>await</c> は既定のまま（ConfigureAwait を指定しない）。
    /// 将来 WinUI3 の UI スレッドから呼ばれたとき、後続（<paramref name="transform"/> の適用と
    /// <see cref="MakeUi"/> による <see cref="Ui"/> への書き込み＝<c>PropertyChanged</c> の発火）が
    /// 呼び出し元と同じスレッド（UIスレッド）へ戻ってから走るようにするため。
    /// <see cref="AnalyzeParallelAsync"/> 内部の <c>Task.Run</c> 群は <see cref="Ui"/> に一切触れないため
    /// <c>ConfigureAwait(false)</c> で構わない（そちらの KDoc 参照）が、ここは意図的に区別する。
    /// テスト（同期コンテキスト無し）では両者の挙動に差は無い。
    /// </remarks>
    internal async Task PushReportAsync(
        MagiState st, int[][] schedule, ViolationReport report,
        bool nonCancellable = false, string? runLabel = null,
        Action<UiState>? transform = null, CancellationToken ct = default)
    {
        var fresh = await AnalyzeParallelAsync(st, schedule, report, nonCancellable ? CancellationToken.None : ct);
        if (!nonCancellable) ct.ThrowIfCancellationRequested();   // 待っている間に止めた・次の検査に替わったものは画面へ書かない
        // 裏で確かめ終えた盤面と設定なら、その結論で出す（数え直しで結論を失わない）。
        var kept = _deepDiag is { } done && done.Board == BoardKey(schedule) && done.Settings == StateKey(st) ? done : null;
        var analysis = fresh with { CoverageDiag = kept?.Surplus ?? fresh.CoverageDiag, ForbiddenDiag = kept?.Walls ?? fresh.ForbiddenDiag };
        _rawDiagLogs = analysis.RawDiagLogs;
        _lastDiagSerial = _activeRunSerial;
        if (runLabel is not null)
        {
            _lastRunDiagLogs = analysis.RawDiagLogs;
            _lastRunDiagLabel = runLabel;
            _lastRunDiagAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _lastRunDiagSerial = _activeRunSerial;
        }
        Ui.BestHard = report.Hard;
        transform?.Invoke(Ui);
        if (runLabel is not null) Ui.DraftStage = runLabel == "下書きづくり";
        MakeUi(st, schedule, report, analysis);
        KeepDisplayOf(st, _state);
        ConfirmForbiddenWallsFollowUp(st, schedule, analysis.ForbiddenDiag);
        if (Ui.EngineRan) DeepSurplusFollowUp(st, schedule, report);
    }

    private CancellationTokenSource? _hardCauseCts;
    /// <summary>[テスト可視性のための追加] 直近の <see cref="ExplainHardCauses"/> が背後で走らせる Task。</summary>
    internal Task? LastHardCauseTask { get; private set; }

    /// <summary>必須違反の原因（互いに素な最小の組）を CP-SAT で求めて操作ログと今月タブの札へ（Kotlin <c>explainHardCauses</c>。原因と相談する希望に最大 15 秒ずつ・結果は表示済み＝待たせない）。日またぎの原因も名指しする。</summary>
    internal void ExplainHardCauses(MagiState st, int[][] schedule, int hard)
    {
        _hardCauseCts?.Cancel();
        if (!CpsatBridge.Available) return;
        var cts = _hardCauseCts = new CancellationTokenSource();
        var board = schedule.Copy2D();
        LastHardCauseTask = Task.Run(() =>
        {
            var p = ScheduleUtil.CachedProblem(st);
            IReadOnlyList<HardCauses.Core>? cores;
            try { cores = HardCauses.Explain(p, board, maxCores: hard + 2, totalSeconds: 15.0, stop: () => cts.IsCancellationRequested); }
            catch (Exception) { return; }
            if (cores is null || cores.Count == 0 || cts.IsCancellationRequested) return;
            HardCauses.WishLadder? ladder;
            try { ladder = HardCauses.FindWishLadder(st, board, stop: () => cts.IsCancellationRequested); }
            catch (Exception) { ladder = null; }
            if (cts.IsCancellationRequested) return;
            string Shift(int k) => k >= 0 && k < st.Shifts.Count ? st.Shifts[k].Kigou : $"{k}";
            var names = new HardCauseText.Names(
                Staff: i => i >= 0 && i < st.StaffList.Count ? st.StaffList[i].Name : $"{i}",
                Shift: Shift,
                Day: j => V6PortAnalyzer.DayLabel(st.StartDate, j),
                Seq: e => e >= 0 && e < p.Cons3n.Count ? string.Join("→", p.Cons3n[e].Seq.Select(Shift)) : $"#{e}");
            var lines = HardCauseText.Lines(cores, names);
            var blocks = HardCauseText.Blocks(cores, names);
            var advice = ladder is null ? null : HardCauseText.Advice(ladder, names);
            PostToUi(() =>
            {
                if (cts.IsCancellationRequested) return;
                foreach (var line in lines) LogOpIfChanged("I", $"必須の原因（証明・この中の 1 件を緩めないと消えない）{line}");
                foreach (var s in advice?.Steps ?? Array.Empty<HardCauseText.WishStep>())
                    LogOpIfChanged("I", $"{HardCauseText.WishAdviceTitle}: {s.Text}{string.Concat(s.Items.Select(x => $"／{x.Text}"))}");
                // 求めている間に盤面か条件が変わっていたら出さない（別の盤面の説明になる。条件を変えると StopSummary が消える）。
                if (Ui.HasResult && Ui.StopSummary is not null && Ui.Schedule.Count == board.Length
                    && Enumerable.Range(0, board.Length).All(i => Ui.Schedule[i].SequenceEqual(board[i]))) { Ui.WishAdvice = advice; Ui.HardCauses = blocks; }
            });
        });
    }

    /// <summary>画面へ出した後に裏で求めた深い診断の控え。盤面と設定の鍵が同じ間だけ使う（<see cref="PushReportAsync"/>）。</summary>
    internal sealed record DeepDiag(long Board, long Settings, ForbiddenRunDiagnosis? Walls = null, CoverageDiagnosis? Surplus = null);
    private DeepDiag? _deepDiag;
    /// <summary>深い診断は 1 つずつ求める＝設定を続けて直しても、数秒の探索を重ねない。</summary>
    private readonly SemaphoreSlim _deepDiagLock = new(1, 1);

    /// <summary>
    /// 塞がっていると出た禁止の並びに、崩す手が本当に無いかを「変更案を探す」と同じ探索で確かめ、今月タブの判定へ入れる
    /// （<see cref="V6PortAnalyzer.ConfirmForbiddenWalls"/>。最長 8 秒＝勤務表は待たせない、Android 3.727.172）。つくった勤務表がそのまま出ている間だけ
    /// （維持・エージェントの後・他の案・設定だけ直した後も含む）。手で直した盤面は、直すたびに数秒の探索が走るので求めない。
    /// </summary>
    private void ConfirmForbiddenWallsFollowUp(MagiState st, int[][] schedule, ForbiddenRunDiagnosis? diag)
    {
        if (diag is null || diag.UncheckedWalls.Count == 0 || !Ui.EngineRan || Ui.DraftStage) return;
        FollowUp(st, schedule, kept => kept.Walls is not null, board =>
        {
            var t0 = EngineClock.NowMs();
            var found = V6PortAnalyzer.ConfirmForbiddenWalls(st, board, diag);
            return new { Found = found, Line = CellSheetLogic.ForbiddenWallCheckLine(diag, found, EngineClock.NowMs() - t0) };
        }, (kept, r) =>
        {
            Ui.ForbiddenDiag = r.Found;
            LogOp("I", r.Line);
            return kept with { Walls = r.Found };
        });
    }

    /// <summary>手の固定の付け外しは採点を変えない（検査は回さない）が、禁止の並びを崩せるかは変える＝この診断だけを求め直す。</summary>
    private void ForbiddenDiagAfterPin(MagiState st, int[][] schedule)
    {
        if (Ui.ForbiddenDiag is null) return;
        FollowUp(st, schedule, _ => false, board => V6PortAnalyzer.DiagnoseForbiddenRuns(st, board), (kept, fresh) =>
        {
            var diag = kept.Walls ?? fresh;
            Ui.ForbiddenDiag = diag;
            _deepDiag = kept;   // 続く確かめがその場で終わったとき（画面のスレッドなし）の控えを、戻り値で消さない
            ConfirmForbiddenWallsFollowUp(st, schedule, diag);
            return _deepDiag;
        });
    }

    /// <summary>
    /// 人員過剰が残ったとき、ほかの人や別の日との組み合わせまで試した診断に差し替える（最長 8 秒＝勤務表は待たせない、Android 3.515.1）。
    /// </summary>
    private void DeepSurplusFollowUp(MagiState st, int[][] schedule, ViolationReport report)
    {
        if (report.Breakdown.GetValueOrDefault("covO", 0) <= 0) return;
        FollowUp(st, schedule, kept => kept.Surplus is not null, board => V6PortAnalyzer.DiagnoseCoverage(st, board, report, deepSurplus: true), (kept, deep) =>
        {
            Ui.CoverageDiag = deep.HasShortage || deep.HasSurplus ? deep : null;
            return kept with { Surplus = deep };
        });
    }

    /// <summary>
    /// 結果を画面へ出したあとの深い診断。UI スレッドがある文脈では裏で 1 つずつ求め、求める前と届いた後の両方で、盤面と設定が画面と同じか確かめる。
    /// <paramref name="find"/> には始めた時点の盤面の写しを渡す＝求めている間にセルを直して戻しても、途中の盤面を読まない。
    /// <paramref name="show"/> が返す控えを残し、<paramref name="done"/> が真の控えがあれば求め直さない。
    /// </summary>
    internal void FollowUp<T>(
        MagiState st, int[][] schedule, Func<DeepDiag, bool> done, Func<int[][], T> find, Func<DeepDiag, T, DeepDiag> show) where T : class
    {
        var board = schedule.Copy2D();
        var key = new DeepDiag(BoardKey(board), StateKey(st));
        DeepDiag Kept() => _deepDiag is { } d && d.Board == key.Board && d.Settings == key.Settings ? d : key;
        bool OnScreen() => _currentSchedule is { } cur && _state is { } now && BoardKey(cur) == key.Board && StateKey(now) == key.Settings;
        T? Try() { try { return find(board); } catch (Exception) { return null; } }
        void Apply(T? found) { if (found is not null && OnScreen()) _deepDiag = show(Kept(), found); }
        if (done(Kept())) return;
        if (_uiContext is null) { Apply(Try()); return; }
        _ = FindAsync();

        async Task FindAsync()
        {
            await _deepDiagLock.WaitAsync();
            try { if (!done(Kept()) && OnScreen()) Apply(await Task.Run(Try)); }
            finally { _deepDiagLock.Release(); }
        }
    }

    /// <summary>
    /// [Android 3.726.0] 検査の結果を反映するとき、検査の間に変わった手動固定・表示色は今の設定 <paramref name="now"/> のものを残す（Kotlin <c>keepDisplayOf</c>）。
    /// この 2 つは採点に効かないので検査を回し直さない（<see cref="TogglePin"/>・<see cref="ApplyDisplayOnly"/>）＝古い検査が画面から巻き戻さないように。
    /// </summary>
    internal void KeepDisplayOf(MagiState checkedSt, MagiState? now)
    {
        if (now is null || ReferenceEquals(now, checkedSt) || !DisplayOnlyUndo.DiffersOnlyInPinsOrColors(checkedSt, now)) return;
        ApplyShiftColorsToUi(now);
        ApplyWishDisplay(now);
    }

    /// <summary>
    /// [テスト可視性のためinternal化] <see cref="AnalyzeParallelAsync"/> による重い並列解析を経由せず、
    /// このフィールド写像そのものを直接検証できるようにする。
    /// </summary>
    private static int HardWishConflictOf(Problem p, int[][] schedule, ViolationReport report)
    {
        try { return V6SanityPort.WishConflictHardShare(V6SanityPort.WishConflictHard(p, schedule), report.Breakdown, report.Hard); }
        catch (Exception) { return 0; }
    }

    internal void MakeUi(MagiState st, int[][] schedule, ViolationReport report, Analysis analysis)
    {
        var v6 = analysis.V6;
        var sanity = analysis.Sanity;
        var coverageDiag = analysis.CoverageDiag;
        var v6Logs = analysis.V6Logs;
        // [3.324.0] 研磨診断は観測した盤面のものか（盤面が変わっていれば出さない）。
        // [3.327.0] 盤面**と**制約の両方が観測時と一致するときだけ診断を出す。
        var diagFresh = _lastDiagBoardKey != 0L && _lastDiagBoardKey == BoardKey(schedule) &&
            _lastDiagStateKey == StateKey(st);
        var mappedDiag = report.Logs.Select(l => $"[{l.Level}] {l.Tag}: {l.Message}").ToList();
        // 満足度(0-100): 初期からの違反削減率。HARD未解決の間は上限を抑える。
        var initTotal = Math.Max(Ui.InitHard + Ui.InitSoft, 1L);
        var ratio = Math.Clamp(1.0 - report.Total / (double)initTotal, 0.0, 1.0);
        var sat = report.Hard > 0
            ? (int)(ratio * 55)
            : Math.Clamp(40 + (int)(ratio * 60), 0, 100);

        Ui.Staff = st.StaffCount;
        Ui.Days = st.DayCount;
        Ui.CheckRev = Ui.CheckRev + 1;
        Ui.Shifts = st.ShiftCount;
        Ui.Groups = st.GroupCount;
        Ui.Use2 = st.Use2Patterns;
        Ui.BestHard = report.Hard;
        Ui.BestSoft = report.Soft;
        Ui.TotalViolations = report.Total;
        Ui.WeightedScore = report.WeightedScore;

        var breakdown = UiState.EmptyBreakdown().ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var kv in report.Breakdown) breakdown[kv.Key] = kv.Value;
        Ui.Breakdown = breakdown;

        Ui.ViolationCells = report.Violations;
        Ui.NeedViolations = report.NeedViolations;
        Ui.CountViolations = report.CountViolations;
        Ui.ViolationCellFamilies = report.CellFamilies;
        Ui.CountFamilies = report.CountFamilies;
        Ui.NeedFamilies = report.NeedFamilies;
        Ui.DistLocations = report.DistLocations;
        Ui.C1Shortages = C1Display.Shortages(ScheduleUtil.CachedProblem(st), schedule);
        Ui.ZeroCapCells = GridDisplayMarks.ZeroCapCells(ScheduleUtil.CachedProblem(st), schedule);
        Ui.HardWishConflict = report.Hard <= 0 ? 0 : HardWishConflictOf(ScheduleUtil.CachedProblem(st), schedule, report);
        Ui.ZeroAllowCells = GridDisplayMarks.ZeroAllowCells(ScheduleUtil.CachedProblem(st), schedule);
        Ui.Logs = v6Logs.Concat(CompressDiagLogs(mappedDiag)).ToList();
        var staffNames = st.StaffList.Select(s => s.Name).ToList();
        var staffIds = st.StaffList.Select(s => s.Id).ToList();
        // 相談の氏名・位置を名簿に合わせる（ID で引く。ID の無い相談は改名だけ追従＝Kotlin 3.651.0）。元に戻す・やり直すも同じ経路を通る。
        Ui.Consults = ConsultList.FollowRenameInConsults(Ui.Consults, Ui.StaffNames, staffNames, staffIds);
        Ui.StaffNames = staffNames;
        Ui.StaffIds = staffIds;
        Ui.StaffGroupSymbols = st.StaffList
            .Select(s => KigouFormat.ToHankakuKigou(
                s.GroupIdx >= 0 && s.GroupIdx < st.Groups.Count ? st.Groups[s.GroupIdx].Kigou : ""))
            .ToList();
        Ui.ShiftSymbols = st.Shifts.Select(sh => KigouFormat.ToHankakuKigou(sh.Kigou)).ToList();
        ApplyShiftColorsToUi(st);
        Ui.Schedule = schedule.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();
        ApplyWishDisplay(st);
        Ui.V6 = v6;
        Ui.Satisfaction = sat;
        // 研磨の限界: 必須は解決済みだが微調整が残る → 手修正の検討を促す
        Ui.PolishExhausted = report.Hard == 0 && report.Total > 0;
        // 解決したらガチャ助言は消す（未解決なら何もしない＝可変モデルでは「据え置き」に一致する）
        if (report.Hard == 0) Ui.CopilotHint = null;
        // 担当外など実現不能な希望（Web版の担当外希望警告に相当）
        Ui.ImpossibleWishCount = sanity.ImpossibleWishes.Count;
        // 人員不足(covU)の原因診断（充足不可/充足可能の切り分け）。不足が無ければ null。
        Ui.CoverageDiag = coverageDiag;
        ResolvePendingGuidedFix(st, schedule, report, coverageDiag);
        // [3.280.0] 禁止連続(c3n)の「なぜ崩せないか」診断。c3n=0 なら null。
        Ui.ForbiddenDiag = analysis.ForbiddenDiag;
        // [3.322.0] c1 頭打ちの構造化診断。再計算できない（研磨中の却下記録が唯一の根拠）ので
        //   ViewModel が保持し、いま c1 が残っているときだけ見せる（解消済みなら黙る）。
        // [3.324.0/外部レビュー] 診断は観測した盤面のものだけ出す。盤面が変わっていれば黙る
        //   （手編集・元に戻す・読込・初期解生成など、あらゆる変更で自動的に外れる）。
        Ui.C1Plateau = diagFresh && report.Breakdown.GetValueOrDefault("c1", 0) > 0 ? _lastC1Plateau : null;
        Ui.ObservedPinBlockedAttempts = diagFresh ? _lastObservedPinAttempts : 0;
        // [3.326.0] 緩和の対象候補。どのピンが何回止めたかを名前つきで渡す（多い順）。
        Ui.PinTargets = diagFresh ? BuildPinTargets(st, _lastPinBlocks) : Array.Empty<PinTargetView>();
        Ui.SettingIssues = sanity.Guidance;
        Ui.StartDate = st.StartDate;
        // 写しが古ければ付けない（画面は同じ式で数え直す DisplayHardText 等へ戻る）。失敗は操作ログへ。
        DisplaySnapshot? snap = null;
        try { snap = DisplaySnapshots.Build(st, Ui, FamilyLabelOf); }
        catch (Exception e) { LogOp("W", $"表示の写しを作れませんでした: {e.GetType().Name}: {e.Message}"); }
        Ui.Display = snap is not null && snap.FreshFor(Ui) ? snap : null;
    }

    /// <summary>
    /// [3.326.0 の由来] <see cref="_lastPinBlocks"/> の (職員,シフト)→試行数 を、いま固定されている
    /// （lo==hi の値が今も一致する）ものだけに絞って名前つきビューへ変換する。緩めたあと
    /// (lo != hi) も「N回に固定」と表示し続けるのは事実に反するため、毎回の呼び出し時点の
    /// <see cref="Problem.RangeLo"/>/<see cref="Problem.RangeHi"/> と突き合わせる。
    /// </summary>
    private static IReadOnlyList<PinTargetView> BuildPinTargets(MagiState st, PinBlockAttribution? pinBlocks)
    {
        if (pinBlocks is null) return Array.Empty<PinTargetView>();
        var pr = ScheduleUtil.CachedProblem(st);
        var result = new List<PinTargetView>();
        foreach (var (i, k, n) in pinBlocks.ByTarget())
        {
            if (i < 0 || i >= pr.RangeLo.Length || k < 0 || k >= pr.RangeLo[i].Length) continue;
            var lo = pr.RangeLo[i][k];
            var hi = pr.RangeHi[i][k];
            if (lo == int.MinValue || hi == int.MaxValue || lo != hi) continue;
            result.Add(new PinTargetView(
                Staff: i,
                Shift: k,
                StaffName: i >= 0 && i < st.StaffList.Count ? st.StaffList[i].Name : $"#{i}",
                ShiftKigou: k >= 0 && k < st.Shifts.Count ? st.Shifts[k].Kigou : $"{k}",
                PinnedCount: lo,
                Attempts: n));
        }
        return result;
    }

    /// <summary>表示色（ShiftColors 由来）の UI 項目。MakeUi と <see cref="ApplyDisplayOnly"/>（検査を回さない）の単一ソース。</summary>
    private void ApplyShiftColorsToUi(MagiState st)
    {
        Ui.ShiftColorHex = st.Shifts
            .Select((sh, i) => ShiftAppearance.ResolveShiftColor(st.ShiftColors.GetValueOrDefault(sh.Kigou), i))
            .ToList();
        Ui.ShiftTextHex = st.Shifts
            .Select((sh, i) => ShiftAppearance.PickTextColor(
                ShiftAppearance.ResolveShiftColor(st.ShiftColors.GetValueOrDefault(sh.Kigou), i)))
            .ToList();
        Ui.ViolationColorHex = st.ShiftColors.GetValueOrDefault("__vio__", "");
        Ui.ViolationSoftColorHex = st.ShiftColors.GetValueOrDefault("__vioSoft__", "");
        Ui.ViolationFamilyColorHex = st.ShiftColors
            .Where(kv => kv.Key.StartsWith("__vioFam_", StringComparison.Ordinal) &&
                         kv.Key.EndsWith("__", StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key["__vioFam_".Length..^"__".Length], kv => kv.Value);
    }
}
