using MagiApp.ViewModels.Services;
using MagiApp.ViewModels.Work;
using MagiEngine;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>
/// [フェーズ9] <c>MagiViewModel.kt</c>（3,495行・約130メンバ関数）の移植先。規模が大きいため、
/// 確立済みのコミット単位（「フェーズ9 ピースN」）に合わせて責務のまとまりごとに段階的に移植する。
///
/// このファイル（ピース5）が担う範囲——ファイルI/O・コルーチン(async)・WorkManager相当の
/// バックグラウンド実行のいずれにも依存しない、純粋な状態管理サブシステム:
///  - 中核の可変状態（<see cref="Ui"/> と、Compose の <c>_ui.update{it.copy(...)}</c> に対応する
///    「盤面/入力そのもの」を保持するプライベートフィールド群）
///  - 「盤面を丸ごと差し替える前景ジョブ」の排他制御（<c>boardJobLabel</c>/<c>optimizeInFlight</c>）
///  - 操作ログ（監査用リングバッファ）
///  - 元に戻す/やり直すの**データ構造**（<c>pushUndo</c>/<c>clearUndo</c>/<c>snapNow</c> — ただし
///    公開の <c>undo()</c>/<c>redo()</c> 自体は <c>refreshCheck()</c>/<c>autoSave()</c>（後続ピースで
///    移植する非同期処理）を呼ぶため、このピースにはまだ含めない）
///  - 単純な同期設定セッター（並列数・予算秒数・最適化方式 等）
///
/// [背景実行の切り分け] Kotlin原本の <c>OptimizationRepository</c>（<c>work/OptimizationRepository.kt</c>）
/// はAndroid/WorkManagerに一切依存しない純粋な状態ブリッジであることが判明したため、
/// <see cref="Work.OptimizationRepository"/> として今回**先行して完全移植**した（詳細は同クラスの
/// KDoc参照）。それを使って実際に背景で最適化を駆動する本体（Kotlin原本の
/// <c>OptimizationWorker.kt</c>/<c>runInBackground</c> 相当）は Phase 10（<c>MagiViewModel.Background.cs</c>）
/// で同一プロセス内の <c>Task</c> として実装済み——**ファイルI/Oによる kill 耐性は当初実装したが、
/// 2026-09-01 のユーザー明示判断「クラッシュからの復旧はそこまで重視しない」により全撤去**した
/// （経緯・現状は <c>windows/README.md</c> フェーズ10節・<c>MagiViewModel.Background.cs</c> クラスKDoc
/// 参照）。このピースでは <c>optimizeInFlight()</c> が
/// <see cref="Work.OptimizationRepository.Running"/> を参照できるようになったことで、以降のピースが
/// 編集ガードを正しく移植できる土台が整った。
///
/// [_ui.update{it.copy(...)} の置き換え方針] <see cref="UiState"/> は不変 data class ではなく
/// <c>ObservableObject</c> 派生の可変クラスとして移植済み（<c>UiState.cs</c> のクラスKDoc参照）。
/// Kotlin の <c>_ui.update { it.copy(x = ..., y = ...) }</c> は、このC#移植では
/// <c>Ui.X = ...; Ui.Y = ...;</c> という <see cref="Ui"/> インスタンスへの直接複数プロパティ代入に
/// 置き換える（新しいインスタンスへの差し替えではなく、既存インスタンスの変更＝各プロパティが
/// 個別に <c>PropertyChanged</c> を上げる）。
///
/// [partial class 分割方針] <c>V6SanityPort</c>/<c>V6HotfixPasses</c>/<c>V6NativeOptimizer</c> 等、
/// このC#移植で複数ピースにまたがる巨大クラスはすべて <c>partial class</c> ＋
/// <c>ClassName.Topic.cs</c>（例: <c>V6SanityPort.Guidance.cs</c>）という確立済みの規約で分割している
/// （Kotlin原本が単一ファイルなのは積み上げの結果であり意図的設計ではないと判断——計画書「フェーズ6」
/// 参照）。<c>MagiViewModel</c> も同じ規約に従う。このファイル（<c>MagiViewModel.cs</c>）はピース5
/// （状態管理サブシステム）、<c>MagiViewModel.Diagnostics.cs</c> はピース6（診断/レポート集約パイプライン）。
/// </summary>
public sealed partial class MagiViewModel
{
    /// <summary>
    /// [Services/UseCases/DI層] 最適化エンジン呼出しの境界（<see cref="MagiViewModel.Optimize.cs"/>
    /// が使用）。既定は <see cref="EngineOptimizationService"/>（実エンジンをそのまま呼ぶ）——
    /// <see cref="MagiViewModel()"/> の既存呼出元（本体コード・63件のテスト）は一切変更を要らない。
    /// WinUI3シェル側のDIコンテナ、またはテストがフェイク実装を注入したい場合は
    /// <see cref="MagiViewModel(IOptimizationService)"/> を使う。
    /// </summary>
    private readonly IOptimizationService _optimizationService;

    /// <summary>
    /// [2026-09-02, 外部レビュー#43の由来] 最適化の進捗コールバック(<c>onProgress</c>)はエンジン側の
    /// 並列ワーカーが<c>Task.Run</c>内部から直接呼ぶ（<see cref="MagiViewModel.Optimize.cs"/>/
    /// <see cref="MagiViewModel.Background.cs"/>の<c>OnProgress</c>local function）——つまりUIスレッド
    /// ではないスレッドから<see cref="Ui"/>のプロパティ(<c>Ui.BestHard</c>等、WinUI3の
    /// <c>PropertyChanged</c>経由でViewの<c>Render()</c>を同期的に駆動する)を直接書き換えていた。
    /// WinUI3のUI要素は生成スレッド以外からの操作で<c>RPC_E_WRONG_THREAD</c>例外を投げるため、
    /// これは実行中に高確率で再現するクラッシュだった。<see cref="MagiViewModel"/>自体は
    /// <c>MagiApp.WinUI</c>を参照しない（<c>MagiEngine</c>と同じくプラットフォーム非依存に保つ設計）ため
    /// <c>DispatcherQueue</c>を直接使えないが、BCLの<see cref="System.Threading.SynchronizationContext"/>
    /// なら依存を増やさず使える——WinUI3はUIスレッドに<c>DispatcherQueueSynchronizationContext</c>を
    /// 自動的にインストールするため、コンストラクタ実行時点（＝UIスレッドでシェルがDI解決した時点）の
    /// <see cref="SynchronizationContext.Current"/>を捕まえておけば、後から任意のスレッドで
    /// <see cref="PostToUi"/>経由でUIスレッドへ投げ返せる。xUnitテスト等、UIスレッドが存在しない文脈では
    /// <c>Current</c>がnullのままなので<see cref="PostToUi"/>は同期実行にフォールバックする
    /// （既存の同期テストの前提を一切変えない）。
    /// </summary>
    private readonly System.Threading.SynchronizationContext? _uiContext = System.Threading.SynchronizationContext.Current;

    /// <summary>
    /// UIスレッド以外（エンジンの並列ワーカー内）から呼ばれうるコールバックの中で、<see cref="Ui"/>への
    /// 書き込み（や、それを内部で行う<c>LogOp</c>呼出し）をUIスレッドへ投げ返す。<see cref="_uiContext"/>が
    /// 無い（UIスレッドが存在しない/未確立の）文脈では同期実行にフォールバックする。
    /// </summary>
    private void PostToUi(Action action)
    {
        if (_uiContext is null) { action(); return; }
        _uiContext.Post(_ => action(), null);
    }

    /// <summary>既定コンストラクタ。実エンジン（<see cref="EngineOptimizationService"/>）を使う。</summary>
    public MagiViewModel() : this(new EngineOptimizationService()) { }

    /// <summary>[Services/UseCases/DI層] 最適化エンジンの呼出し方を差し替え可能にするコンストラクタ。</summary>
    public MagiViewModel(IOptimizationService optimizationService)
    {
        _optimizationService = optimizationService;
        // 今月タブの見出しの「解消する必須違反」の名と場所。盤面と先頭の手が変わるたびに作り直す（UI スレッドで検査しない）。
        Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UiState.FixSuggestions) or nameof(UiState.Schedule)) { RefreshTopFixResolved(); RefreshFixResolvedUnion(); }
        };
    }

    /// <summary>
    /// 勤務表最適化のタイムアウト上限（秒）。唯一の真実源はエンジン層の
    /// <see cref="V6FinalPort.MaxOptimizeSec"/>。UI 側はそれを参照し、UI 設定の上限とエンジンの
    /// 頭打ちが乖離しないようにする（Kotlin原本の <c>const val MAX_BUDGET_SEC =
    /// com.magi.app.v6.MAX_OPTIMIZE_SEC</c> と同じ意図）。
    /// </summary>
    public const int MaxBudgetSec = V6FinalPort.MaxOptimizeSec;

    /// <summary>画面で選べる組む時間の下限（ユーザー指定の 2分、Android 3.727.88 <c>MIN_BUDGET_SEC</c>）。エンジンは 1 秒から受ける。</summary>
    public const int MinBudgetSec = 120;

    /// <summary>
    /// [saveNow メインスレッドI/O の由来をそのまま記録] onStop/onPause は「プロセスがこの直後に
    /// 破棄されうる」区間なので、saveNow() の同期書込は意図的（非同期へ逃がすと、ディスパッチされた
    /// 処理が走る前にプロセスが死にうる＝saveNow が存在する動機そのものを壊す）。データは業務上限
    /// （最大30名×31日）で小さく通常は数msで終わる想定＝この閾値超過だけを異常として記録する。
    /// </summary>
    private const long SaveNowSlowMs = 100L;

    /// <summary>
    /// 画面がバインドする唯一の可変状態。Kotlin原本の <c>val ui: StateFlow&lt;UiState&gt;</c> に
    /// 対応するが、このC#移植では単一の可変インスタンスを保持し続ける（クラスKDoc参照）。
    /// </summary>
    public UiState Ui { get; } = new();

    private string? _originalJson;

    /// <summary>
    /// [テスト可視性のためinternal化] Kotlin原本は <c>private var state</c>
    /// （<c>MagiViewModel.kt</c> はAndroid依存のためホストJVMで単体テストできず、専用テストが
    /// 元々存在しない）。このC#移植はプラットフォーム非依存で初めてテスト可能になったため、
    /// 「盤面が読み込まれている状態」を要するロジック（<see cref="SnapNow"/> 等）をこの後続ピースの
    /// <c>loadAsync</c> 移植を待たずに検証できるよう、確立済みの規約（Kotlin原本各所の
    /// 「private→internal、テスト可視性のためのみ」promotion）に倣い internal とする。
    /// </summary>
    internal MagiState? _state;
    internal int[][]? _currentSchedule;
    private int[][]? _resultSchedule;

    // job/checkJob/fixJob（Kotlin の kotlinx.coroutines.Job）に対応する取消トークンは、実際に
    // 非同期処理を起動する後続ピース（loadAsync/refreshCheck/findFixSuggestions 等）で導入する。
    private long _checkSeq;
    /// <summary>[3.392.0の由来] 直し方の探索も seq で世代管理する（取消が非同期なため）。</summary>
    private long _fixSeq;

    /// <summary>
    /// [3.404.0の由来をそのまま記録] いま「完了時に勤務表と設定を丸ごと差し替える前景ジョブ」が
    /// 走っているか＝その名前（走っていなければ null）。旧名 <c>optimizeActive</c> は「最適化」としか
    /// 読めず、同じ性質を持つ読み込み・CSV取込・初期解生成の3つが旗を立て忘れていた——この名前
    /// そのものが取り残しの原因だった、という経緯をそのまま引き継ぐ。
    /// </summary>
    private volatile string? _boardJobLabel;

    /// <summary>
    /// 旗の持ち主を識別する通し番号。<c>finally</c> で**自分が立てた旗のときだけ**下ろす
    /// （<c>checkSeq</c>/<c>fixSeq</c> と同じ手＝後から始まったジョブの旗を、先に終わった側が
    /// 下ろしてロックを早く解いてしまう事故を防ぐ）。
    /// </summary>
    private int _boardJobToken;

    /// <summary>
    /// [3.408.0の由来] エンジン実行の通し番号。操作ログ（履歴）と診断ログ（直近1回）を突き合わせる
    /// ための唯一の鍵。<c>activeRunSerial</c> は「いま実行中の番号」（0＝実行外）。
    /// </summary>
    private int _runSerial;

    private volatile int _activeRunSerial;

    /// <summary>
    /// [テスト可視性のためinternal化] 旗の発行・解放そのものに「後発のジョブの旗を先発の finally が
    /// 誤って下ろさない」という取消トークンの正しさが宿る（KDoc参照）。<c>loadAsync</c> 等の
    /// 実際の呼び出し元が移植されるより前に、このトークン機構自体を直接検証できるようにする。
    /// </summary>
    internal int BeginBoardJob(string label, bool engineRun = false)
    {
        DropCsvPartial();    // 確認待ちの部分取込は、盤面を動かすジョブが始まった時点で古い
        CancelWishTrial();   // [S5 §8] 盤面を差し替えるジョブの前に試算の CPU を返す
        CancelRelaxTrial();  // [S6 §8] 同じ
        CancelRestCapTrial();
        CancelFixSearch();   // 直し方の探索も同じ（走らせたままだと差し替え前の盤面の提案が完了後に残る）
        _agentCts?.Cancel();  // 代行も同じ（結果は盤面が変わって捨てるだけ）
        Ui.AgentRecord = null;   // [Android 3.727.1] 当てた手の記録は差し替え前の盤面のもの（「代行の分を元に戻す」も意味を失う）
        // 走っている違反チェックは差し替え前の盤面のもの＝失効させる（完了順によって古い表示が戻らないように、UI-03）。
        ++_checkSeq; _checkCts?.Cancel();
        _boardJobLabel = label;
        if (engineRun)
        {
            _runSerial++;
            _activeRunSerial = _runSerial;
        }
        return ++_boardJobToken;
    }

    /// <summary>自分が始めた仕事を終えたら true（後から始まった仕事に替わっていれば false＝後片付けはそちらに任せる）。</summary>
    internal bool EndBoardJob(int token)
    {
        if (token != _boardJobToken) return false;
        _boardJobLabel = null;
        _activeRunSerial = 0;
        return true;
    }

    /// <summary>[Android 3.727.2/3.727.4] 作成中（下書き・作成・仕上げ・閉じている間の作成＝Kotlin の <c>engineBuilding</c>）。今月タブは作成前の診断を並べない。</summary>
    public bool BuildingNow() => Ui.Running && (_boardJobLabel is "勤務表づくり" or "下書きづくり" or "仕上げ最適化" or EqualizeResolveJob || _bgRunId != 0L);

    /// <summary>画面のメッセージで「何の実行中か」を言うための名前。背景実行には名前が無いので既定を返す。</summary>
    internal string BusyWhat() => _boardJobLabel ?? "バックグラウンド最適化";

    /// <summary>
    /// [3.328.0 → 3.336.0/外部レビュー P1 の由来をそのまま記録] 編集・実行の可否は**ここだけ**を見る。
    /// <c>UiState.Running</c> は画面へ出すための写しに過ぎず、背景実行の購読開始タイミング次第で
    /// stale になりうる。対象は最適化に限らない（<see cref="_boardJobLabel"/> 参照）＝関数名は
    /// Kotlin原本のまま据え置くが、意味は「盤面を丸ごと差し替えるジョブが走っている」。
    /// </summary>
    internal bool OptimizeInFlight() => _boardJobLabel is not null || OptimizationRepository.Running;

    // ===== 元に戻す（undo/redo）: データ構造のみ。公開の Undo()/Redo() は後続ピースで移植する =====
    /// <summary>[テスト可視性のためinternal化] <see cref="SnapNow"/> の戻り値型として internal 昇格が必要。
    /// <paramref name="Alts"/> は snap の盤面/設定に対して有効だった「他の案」＝元に戻す/やり直すで盤面と一緒に一覧も戻す。
    /// <paramref name="ColorKey"/> は表示色だけの段（<see cref="ApplyDisplayOnly"/>）で変えた色の対象。null でなければ元に戻す／やり直すも結果を外さない。</summary>
    internal sealed record UndoSnap(MagiState State, int[][] Schedule, AltSnap? Alts = null, string? ColorKey = null, long Serial = 0);
    private long _undoSerialSeq;
    private long _opNoticeSeq;

    internal sealed record AltSnap(IReadOnlyList<int[][]> Scheds, IReadOnlyList<string> Summaries, int Applied, long BoardKey, long StateKey,
        IReadOnlyList<CellSheetLogic.AltLine>? Lines = null, IReadOnlyList<bool>? Worse = null);

    private readonly LinkedList<UndoSnap> _undoStack = new();
    private readonly LinkedList<UndoSnap> _redoStack = new();

    /// <summary>段 <paramref name="Serial"/> を積んだときに消えたやり直しの段と、30 段を超えて落ちた古い段（段ごと外すときに戻す＝<see cref="RollbackBoardCommit"/>。Kotlin <c>PushLoss</c>）。</summary>
    private sealed record PushLoss(long Serial, IReadOnlyList<UndoSnap> Redo, IReadOnlyList<UndoSnap> Oldest);
    private PushLoss? _pushLoss;

    /// <summary>[テスト可視性のためinternal化] 「盤面未読込＝null」と「読込済み＝スナップショット」の両方を直接検証する。</summary>
    internal UndoSnap? SnapNow()
    {
        var st = _state;
        var sc = _currentSchedule;
        if (st is null || sc is null) return null;
        var alts = _alternativeScheds.Count > 0 && _altBoardKey == BoardKey(sc) && _altStateKey == StateKey(st)
            ? new AltSnap(_alternativeScheds, Ui.Alternatives, Ui.AlternativeApplied, _altBoardKey, _altStateKey, Ui.AlternativeLines, Ui.AlternativesWorse)
            : null;
        return new UndoSnap(st, sc.Copy2D(), alts, Serial: ++_undoSerialSeq);
    }

    /// <summary>操作の結果を通知で出す（<see cref="SetCell"/> と同じ形。<paramref name="undoable"/> なら直前に積んだ元に戻すの段に結ぶ）。再検査の文言では上書きされない。</summary>
    private void PostOpNotice(string text, bool undoable = true)
    {
        Ui.MessageIsError = false;
        Ui.OpNotice = new OpNotice(++_opNoticeSeq, text, _undoStack.Last?.Value.Serial ?? 0L, undoable);
    }

    /// <summary>undo/redo の復元先に退避してあった「他の案」を戻す（無ければ外す）。</summary>
    private void RestoreAlts(AltSnap? a)
    {
        _alternativeScheds = a?.Scheds ?? System.Array.Empty<int[][]>();
        _altBoardKey = a?.BoardKey ?? 0L;
        _altStateKey = a?.StateKey ?? 0L;
        Ui.Alternatives = a?.Summaries ?? System.Array.Empty<string>();
        Ui.AlternativeLines = a?.Lines ?? System.Array.Empty<CellSheetLogic.AltLine>();
        Ui.AlternativesWorse = a?.Worse ?? System.Array.Empty<bool>();
        Ui.AlternativeApplied = a?.Applied ?? -1;
    }

    /// <param name="invalidate">false＝表示だけの変更（<see cref="ApplyDisplayOnly"/>）。他の案・改善提案・完了要約を残す。</param>
    /// <returns>段を積めたら true（積めないときに通知を前の操作の段へ結ばないため）。</returns>
    internal bool PushUndo(bool invalidate = true, string? colorKey = null)
    {
        if (invalidate) DropCsvPartial();
        var snap = SnapNow();
        if (snap is null) return false;
        snap = snap with { ColorKey = colorKey };
        _undoStack.AddLast(snap);
        var oldest = new List<UndoSnap>();
        while (_undoStack.Count > 30) { oldest.Add(_undoStack.First!.Value); _undoStack.RemoveFirst(); }
        _pushLoss = new PushLoss(snap.Serial, _redoStack.ToList(), oldest);
        _redoStack.Clear(); // 新しい操作は redo 履歴を無効化（標準的な undo/redo 挙動）
        Ui.CanUndo = true;
        Ui.CanRedo = false;
        if (!invalidate) return true;
        // [Android 3.475.0/3.529.0 同期] 盤面/設定が変わる操作は必ずここを通る＝別の盤面で計算した改善提案と
        //   「他の案」をその場で無効化する（旧 C#: 消しておらず、セル編集・取込のあとも古い提案が残った）。
        _alternativeScheds = System.Array.Empty<int[][]>();
        ClearFixState();
        Ui.Alternatives = System.Array.Empty<string>();
        Ui.AlternativeLines = System.Array.Empty<CellSheetLogic.AltLine>();
        // 完了カードの前後比較（RunSummary）も直前の実行の盤面の話＝同じ理由で外す。
        Ui.RunSummary = null;
        Ui.RunDelta = null;
        Ui.StopSummary = null;
        Ui.PreDraftNotice = null;
        return true;
    }

    internal void ClearUndo()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        Ui.CanUndo = false;
        Ui.CanRedo = false;
    }

    /// <summary>[テスト可視性のためinternal化] 30件トリムの境界挙動をテストから直接数えられるようにする。</summary>
    internal int UndoStackCount => _undoStack.Count;
    internal int RedoStackCount => _redoStack.Count;

    // ===== 操作ログ（監査）: 追記式・新しい順・時刻/レベル付き =====
    /// <summary>
    /// [3.408.0の由来] <c>Run</c> = そのとき走っていたエンジン実行の通し番号（0＝実行外）。
    /// 操作ログは複数回の実行にまたがる履歴、診断ログは直近1回ぶんしか無い——番号を持たせて
    /// 「どの行がどの実行のものか」を機械的に分けられるようにする（詳細は Kotlin 原本 3.408.0 参照）。
    /// </summary>
    private sealed record OpLogEntry(long TimeMs, string Level, string Message, int Run = 0);

    private readonly LinkedList<OpLogEntry> _opLog = new();

    /// <summary>
    /// [Phase 10由来のハードニング] <c>LinkedList&lt;T&gt;</c> はスレッドセーフではない。Kotlin原本には
    /// この懸念が無い（Android は基本的に単一UIスレッドから呼ばれる想定）が、この移植は
    /// <c>RunInBackground</c> により実際のバックグラウンド <c>Task</c> から <see cref="LogOp"/> を
    /// 呼ぶ経路が生まれた。テストハーネス（xUnit の <c>AsyncTestSyncContext</c>）は実アプリの
    /// UIスレッド用 <c>SynchronizationContext</c>（<c>DispatcherQueueSynchronizationContext</c>、
    /// 継続を単一UIスレッドへ直列化する）と違い継続をスレッドプールへ非同期にポストするため、
    /// <c>Stop()</c>（呼出元スレッド）と背景タスクの継続（別スレッド）が実際に並行実行され、
    /// 未保護の <c>_opLog</c> 走査中変更（<c>InvalidOperationException</c>）を実際に再現した。
    /// 実アプリでは起きない可能性が高いが、防御として安価なので固定する。
    /// </summary>
    private readonly object _opLogLock = new();

    /// <summary>[3.694.0] 上限を超えて捨てた古い行の数と記録の開始時刻。書き出しの注記が読む（欠けた範囲を見えるようにする）。</summary>
    private int _opLogDropped;
    private readonly long _opLogStartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>[テスト可視性のためinternal化] <see cref="_opLogDropped"/> の現在値。</summary>
    internal int OpLogDropped { get { lock (_opLogLock) return _opLogDropped; } }

    /// <summary>
    /// 操作ログに1件追記し、UIへ反映（新しい順、リングの上限 <see cref="OpLogText.OpLogCap"/>＝1000件）。
    /// [3.378.0/HF77=コメント≠実装の由来] Kotlin原本の旧KDocは「最大300件」と書いていたが実装は
    /// 1000だった、という教訓をそのまま実装値へ反映する。
    /// </summary>
    /// <summary>同じ見出しの直近の行と本文が同じなら出さない（その行がリングに残っている間だけ）。Kotlin <c>logOpIfChanged</c>。</summary>
    private void LogOpIfChanged(string level, string message)
    {
        var cut = message.IndexOf(": ", StringComparison.Ordinal);
        var head = (cut < 0 ? message : message[..cut]) + ": ";
        lock (_opLogLock)
        {
            if (_opLog.FirstOrDefault(e => e.Message.StartsWith(head, StringComparison.Ordinal)) is { } last && last.Message == message) return;
        }
        LogOp(level, message);
    }

    private void LogOp(string level, string message)
    {
        List<string> formatted;
        lock (_opLogLock)
        {
            _opLog.AddFirst(new OpLogEntry(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), level, message, _activeRunSerial));
            while (_opLog.Count > OpLogText.OpLogCap) { _opLog.RemoveLast(); _opLogDropped++; }
            formatted = _opLog.Select(FormatOpLine).ToList();
        }
        Ui.OpLog = formatted;
    }

    // [3.697.0] 画面の操作の唯一の入口（文字列は OpLogText）。同じタブへの連続・開始の無い巡回の終了・案を当てたあとの「閉じる（適用なし）」は出さない。
    private int _loggedTab;
    private int? _tourTotal;
    private bool _guidedApplied;
    public void LogUi(OpLogText.UiOp op)
    {
        switch (op)
        {
            case OpLogText.UiOp.Tab t: if (t.Index == _loggedTab) return; _loggedTab = t.Index; break;
            case OpLogText.UiOp.TourStart t: _tourTotal = t.Total; break;
            case OpLogText.UiOp.TourEnd: { if (_tourTotal is not { } n) return; _tourTotal = null; LogOp("I", OpLogText.UiLine(op, n)); return; }
            case OpLogText.UiOp.GuidedOpen: _guidedApplied = false; break;
            case OpLogText.UiOp.GuidedClose: if (_guidedApplied) return; break;
        }
        LogOp("I", OpLogText.UiLine(op));
    }

    /// <summary>[3.408.0の由来] 実行中の行だけ「#N」を付ける（実行外＝0 は従来どおり無印）。</summary>
    private static string FormatOpLine(OpLogEntry e)
    {
        var run = e.Run > 0 ? $"#{e.Run} " : "";
        var time = DateTimeOffset.FromUnixTimeMilliseconds(e.TimeMs).ToLocalTime().ToString("HH:mm:ss");
        return $"{time} [{e.Level}] {run}{e.Message}";
    }

    // 操作再現用デコード（現stateを参照。staff/shift一覧は操作中に不変）。
    private string OpNm(int i)
    {
        var name = _state is not null && i >= 0 && i < _state.StaffList.Count ? _state.StaffList[i].Name : null;
        return name ?? $"#{i}";
    }

    private string OpSy(int k)
    {
        var kigou = _state is not null && k >= 0 && k < _state.Shifts.Count ? _state.Shifts[k].Kigou : null;
        return kigou is not null ? KigouFormat.ToHankakuKigou(kigou) : $"#{k}";
    }

    /// <summary>[テスト可視性のためinternal化] state非依存の純粋な整形ロジック（10件境界の分岐）を直接検証する。</summary>
    internal static string OpDays(IReadOnlyList<int> days) =>
        days.Count <= 10 ? string.Join(",", days.Select(d => $"{d + 1}日")) : $"{days.Count}日分";

    // ===== 単純な同期設定セッター（ファイルI/O・非同期処理を伴わないもの） =====

    // 計算は始めた時の設定のまま走る＝実行中に変えると表示（残り時間など）だけが変わるので断る。
    public void SetWorkers(int n)
    {
        if (StructuralEditBlocked()) return;
        var v = Math.Clamp(n, 1, 16);
        Ui.Workers = v;
        LogOp("I", $"設定変更: 並列数 → {v}");
    }

    /// <summary>
    /// [ネイティブ加速 Stage4 の由来] Kotlin原本は <c>NativeGate.userEnabled</c>
    /// （C++ SAチャンクの使用可否を制御するJNI層の旗）も同時に更新するが、
    /// このC#移植にネイティブ加速層（<c>magi_native.cpp</c> 相当）は存在しない——
    /// このアプリの計算は最初からマネージドC#のみで行われる。トグル自体
    /// （<see cref="UiState.NativeAccel"/>）は設定データの往復互換のため残し、表示専用の値として更新する。
    /// </summary>
    public void SetNativeAccel(bool on)
    {
        Ui.NativeAccel = on;
        LogOp("I", $"設定変更: ネイティブ加速 → {(on ? "ON" : "OFF")}");
    }

    /// <summary><see cref="SetNativeAccel"/> と同じ理由で <c>NativeGate.parityCheckEnabled</c> 相当は無い（表示専用）。</summary>
    public void SetNativeParity(bool on)
    {
        Ui.NativeParity = on;
        LogOp(on ? "I" : "W", $"設定変更: Kotlinパリティ照合 → {(on ? "ON" : "OFF（純ネイティブ・誤結果の可能性）")}");
    }

    public void SetSearchStrength(SearchStrength strength)
    {
        strength.Apply();
        Ui.SearchStrength = strength;
        LogOp("I", $"設定変更: 探索の強さ → {strength.Label()}（{strength.FlagWords(!ObjectiveWeights.AllowsAptFairTolerance())}）");
    }

    public void SetAptFairToleranceUnguarded(bool on)
    {
        V6HotfixPasses.HeavySoftGuard = !on;
        Ui.AptFairToleranceUnguarded = on;
        LogOp("I", $"設定変更: 容認 6% で重い違反の増加も許す → {(on ? "ON" : "OFF")}");
    }

    // [3.409.21の由来] setAdaptiveEscape / setPortfolioRoleParallelSa は Kotlin原本で削除済み
    //   （単体A/B中立＝機構ごと撤去）＝この移植でも対応不要。

    public void SetBudget(int sec)
    {
        if (StructuralEditBlocked()) return;
        var v = Math.Clamp(sec, MinBudgetSec, MaxBudgetSec);
        Ui.BudgetSec = v;
        LogOp("I", $"設定変更: 予算 → {v}秒");
    }

    /// <summary>Kotlin <c>setObjectiveMethod</c> の移植: 採点の方式（直す順番、試験）を切り替え、今の勤務表を採点し直す。保存しない。</summary>
    public void SetObjectiveMethod(ObjectiveMethod m)
    {
        if (m == ObjectiveWeights.Method) return;
        // 設定は実行中も受けるが、方式はチェッカーが毎回読む＝走っている最適化の採否が 2 つの重みで混ざる。
        if (OptimizeInFlight())
        {
            Ui.MessageIsError = true;
            Ui.Message = "実行中は直す順番を変えられません。終わってから、もう一度お試しください";
            return;
        }
        ObjectiveWeights.Method = m;
        // 改善案は前の方式の点数で並べた差分、他の案の「悪くなる」も前の方式の比べ＝方式と一緒に外す・比べ直す。
        _fixCts?.Cancel();
        ClearFixState();
        RecheckAlternativesForMethod();
        // 置き換え前の勤務表の重みは前の方式の点数＝新しい方式で付け直す（Android 3.727.48。必須・合計は方式に依らない）。
        if (_preDraft is { } p)
            _preDraft = _state is { } st && p.StateKey == StateKey(st)
                ? p with { Weighted = UnifiedViolationChecker.Check(st, p.Board).WeightedScore }
                : null;
        Ui.PreDraftNotice = null;
        // 「前回と同じ結果」は前の方式での話＝採点が変われば今の盤面からでも同じ谷へ戻るとは限らない（Android 3.727.50）。
        _lastRunKeys = null;
        Ui.SameResult = null;
        LogOp("I", $"設定変更: 直す順番 → {ObjectiveMethodLabel(m)}");
        RefreshCheck();
    }

    public static string ObjectiveMethodLabel(ObjectiveMethod m) => m == ObjectiveMethod.Priority ? "優先順位" : "重み（従来）";

    public const string ObjectiveMethodNote = "優先順位（既定）: 個人の回数・期間の制約を先に、連続の希望・グループの人数・グループ内の偏りを次に、適切回数は最後に直します。必ず守るものは同じです。重み（従来）は前の版と同じ直し方です";

    /// <summary>「容認 6% で重い違反の増加も許す」の説明（Kotlin <c>APT_FAIR_PRIORITY_NOTE</c>／<c>APT_FAIR_UNGUARDED_NOTE</c>）。直す順番が優先順位のときは計算で使わない。</summary>
    public static string AptFairNote(bool allowed) => allowed
        ? "じっくりのときだけ、期間の制約などが1件増える手も採ります。測っても良くならなかったので、既定はOFFです"
        : "直す順番が優先順位のときは使いません（適切回数・偏りの重さは優先順位の重みで決めます）。じっくりの 6% 容認も同じく使いません";

    /// <summary>Kotlin <c>setEjectionChain</c> の移植（C# の玉突きはパイプラインだけ＝「しない」「見込みのある所だけ」の 2 択）。保存しない。</summary>
    public static bool EjectionChainOn => PolishGate.EjectionPipelineFocus != EjectionChainPipeline.Focus.OFF;

    public void SetEjectionChain(bool on)
    {
        PolishGate.EjectionPipelineFocus = on ? EjectionChainPipeline.Focus.BOTH : EjectionChainPipeline.Focus.OFF;
        LogOp("I", $"設定変更: 玉突きで直す → {(on ? "見込みのある所だけ" : "しない")}");
    }

    /// <summary>Kotlin <c>EjectionChainScope</c>: true＝必須は月全体・他は前後 7 日（既定）、false＝月全体。</summary>
    public static bool EjectionScopeByKind => C1EjectionChainPolish.DefaultHoleFocus && C1EjectionChainPolish.DefaultHoleSoftOnly;

    public void SetEjectionScope(bool byKind)
    {
        C1EjectionChainPolish.DefaultHoleFocus = byKind;
        C1EjectionChainPolish.DefaultHoleSoftOnly = byKind;
        LogOp("I", $"設定変更: 玉突きで探す範囲 → {(byKind ? "必須は月全体・他は前後7日" : "月全体")}");
    }

    public void SetSoftPolish(bool b)
    {
        if (StructuralEditBlocked()) return;
        Ui.SoftPolish = b;
        LogOp("I", $"設定変更: ソフト研磨 → {(b ? "ON" : "OFF")}");
    }

    /// <summary>
    /// [表示の記録] Kotlin原本の <c>$a</c>（enumの<c>toString()</c>）は宣言名そのまま
    /// （例: <c>PORTFOLIO</c>）を出すが、この移植の <see cref="V6Algorithm"/> は確立済みの
    /// C#移植規約でPascalCase名（例: <c>Portfolio</c>）を持つ。この操作ログ行は運用者向けの
    /// 表示文字列でエンジンの正しさには関与しないため、命名規約の違いをそのまま反映する
    /// （フィクスチャ検証の対象ではない）。
    /// </summary>
    public void SetV6Algorithm(V6Algorithm a)
    {
        if (StructuralEditBlocked()) return;
        Ui.V6Algorithm = a;
        LogOp("I", $"設定変更: 方式 → {a}");
    }
}
