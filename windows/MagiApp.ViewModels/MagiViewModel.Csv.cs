using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>
/// [フェーズ9] <c>MagiViewModel.kt</c> の移植先——次ピース（Kotlin原本 行2877〜3278付近）。
///
/// このファイルが担う範囲: 出力クラスタ（<c>exportCsv</c>/<c>exportStaffCsv</c>/<c>exportWishesCsv</c>/
/// <c>exportConstraintsCsv</c>/<c>environmentLine</c>/<c>runTag</c>/<c>exportLogs</c>/<c>exportLogsJson</c>）、
/// 取込クラスタ（<c>periodNote</c>/<c>importCsvSmart</c>/<c>importRosterAs</c>/<c>importCsv</c>/
/// <c>looksLikeScheduleCsv</c>/<c>componentImportMismatchHint</c>/<c>importStaffCsv</c>/<c>importWishesCsv</c>/
/// <c>importConstraintsCsv</c>）、および付随のファイル入出力通知ヘルパー（<c>notifySave</c>/
/// <c>notifyOpenFailure</c>/<c>ioReason</c>）。
///
/// <c>exportJson</c>/<c>notify</c>/<c>clearMessage</c>/<c>compressDiagLogs</c>/<c>Analysis</c>/
/// <c>analyzeParallel</c> は Piece6/Piece7 で既に移植済み（<see cref="MagiViewModel.Diagnostics"/>/
/// <see cref="MagiViewModel.Persistence"/>）のためここでは扱わない。
///
/// [environmentLine の Android 依存解消について] Kotlin原本は <c>ctx.packageManager.getPackageInfo</c>
/// （アプリ版数）・<c>android.os.Build.MANUFACTURER</c>/<c>.MODEL</c>/<c>VERSION.RELEASE</c>/
/// <c>.SDK_INT</c>（端末・OS情報）・<c>NativeBridge.available</c>/<c>.ABI_VERSION</c>
/// （JNI経由のC++高速化ブリッジの可否）を参照する。この移植では:
///   - アプリ版数・端末情報は Android 専用 API のため <see cref="AppVersionInfo"/>/<see cref="DeviceInfo"/>
///     という注入可能なプロパティへ差し替えた（<c>DataDir</c>（Piece7）と同じパターン）。WinUI3ホストは
///     起動時に実際のパッケージ情報・実機情報で上書きする。既定値は .NET のクロスプラットフォームAPI
///     （テスト環境・Linux上でも動く）から取るため、ホスト未設定でも意味のある値を返す。
///   - OS情報は <see cref="OsInfo"/>（既定 <c>RuntimeInformation.OSDescription</c>）。
///   - ネイティブ加速は、この移植計画で <c>magi_native.cpp</c> が永続的にスコープ外と確定しているため
///     「ネイティブ加速」という概念自体が存在しない＝常に固定文字列（<see cref="NativeInfo"/>）を返す
///     （実行時に判定する対象が無いため、Kotlin側の if/else 分岐に相当するものは無い）。
/// </summary>
public sealed partial class MagiViewModel
{
    // ===== 環境情報（environmentLine が使う注入可能プロパティ） =====

    /// <summary>
    /// アプリのバージョン文字列（表示名＋ビルド番号、例 "3.360.0 (526)"）。WinUI3ホストが起動時に
    /// 実際のパッケージ情報（<c>Package.Current.Id.Version</c> 相当）で上書きする。
    /// Kotlin原本の <c>ctx.packageManager.getPackageInfo(...)</c> に相当（Android専用APIのため
    /// 注入可能なプロパティへ差し替え）。既定値はホスト未設定（テスト環境等）向けの代替。
    /// </summary>
    public string AppVersionInfo { get; set; } = "不明";

    /// <summary>
    /// 実行端末の説明。WinUI3ホストが起動時に実機情報で上書きする。Kotlin原本の
    /// <c>android.os.Build.MANUFACTURER</c>/<c>.MODEL</c> に相当。既定値は .NET のクロスプラットフォーム
    /// API（<see cref="Environment.MachineName"/>）から取る（サンドボックス環境等で取得に失敗しても
    /// 例外にしない＝Kotlin原本の <c>runCatching{}.getOrDefault("不明")</c> と同じ安全側フォールバック）。
    /// </summary>
    public string DeviceInfo { get; set; } = SafeMachineName();

    /// <summary>
    /// OS説明。Kotlin原本の <c>android.os.Build.VERSION.RELEASE</c>/<c>.SDK_INT</c> に相当。既定値は
    /// <c>RuntimeInformation.OSDescription</c>（.NETのクロスプラットフォームAPI、Linux上でも動く＝
    /// テスト可能）。
    /// </summary>
    public string OsInfo { get; set; } = System.Runtime.InteropServices.RuntimeInformation.OSDescription;

    /// <summary>
    /// Kotlin原本の <c>NativeBridge.available</c>/<c>.ABI_VERSION</c> 分岐（JNI経由のC++高速化
    /// ブリッジの有効性）に相当する行。この移植では <c>magi_native.cpp</c> は永続的にスコープ外
    /// （移植計画で確定済み）のため、ネイティブ加速という概念自体が存在しない＝常にこの固定文字列。
    /// </summary>
    private const string NativeInfo = "非使用（フルマネージドC#実装）";

    private static string SafeMachineName()
    {
        try { return Environment.MachineName; }
        catch { return "不明"; }
    }

    /// <summary>
    /// [3.360.0相当] 書き出したログが「どの版・どの端末で走ったか」を1行で残す。CPU コア数を出すのは、
    /// フェーズ5で移植した並列ワーカー設定のコア数クランプが**黙って設定を切り下げる**ため
    /// （設定値だけを見ても実際の並列度が読めない）。
    /// </summary>
    public string EnvironmentLine()
    {
        var cores = Environment.ProcessorCount;
        return $"版: {AppVersionInfo} ・ {DeviceInfo} ・ {OsInfo}" +
            $" ・ CPU {cores}コア(いまの並列ワーカー設定={Ui.Workers}) ・ ネイティブ={NativeInfo}";
    }

    /// <summary>[3.408.0相当] 実行の帰属表示。0＝実行外（違反チェック等）。</summary>
    private static string RunTag(int serial) => serial > 0 ? $"実行#{serial}" : "実行外";

    // ===== コンポーネント別エクスポート（取込種別と対。出力→編集→取込で往復可） =====

    public string? ExportCsv()
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null) return null;
        var csv = ScheduleCsvBridge.Build(st, sched);
        NoteCsvExport(st, sched, csv);   // [3.644.0] 保存済みの印は「この文字列」に結ぶ（NotifySave が使う）
        return csv;
    }

    public string? ExportStaffCsv() => _state is null ? null : StaffCsvIO.Build(_state);
    public string? ExportWishesCsv() => _state is null ? null : WishesCsvIO.Build(_state);
    /// <summary>シフトの色だけ（違反の色は対象外、<see cref="ShiftColorsCsvIO"/>）。</summary>
    public string? ExportShiftColorsCsv() => _state is null ? null : ShiftColorsCsvIO.Build(_state);
    public string? ExportConstraintsCsv() => _state is null ? null : ConstraintsCsvIO.Build(_state);

    /// <summary>[3.697.0] 操作ログの行（Message）と時刻を LogOp と同じロックの中で写し、純関数で数える。</summary>
    private OpLogText.Hesitation Hesitation()
    {
        List<OpLogEntry> entries;
        lock (_opLogLock) entries = _opLog.ToList();
        return OpLogText.HesitationOf(entries.Select(e => e.Message).ToList(), entries.Select(e => e.TimeMs).ToList());
    }

    /// <summary>操作ログ・診断ログの平文ファイル書き出し（Web版の「ログ出力」に相当）。</summary>
    public string? ExportLogs()
    {
        // [3.694.0] 実行番号・捨て件数は同じロックの中で読む（Ui.OpLog の写しは lock 外の代入なので 1 件遅れうる）。出力は不変。
        IReadOnlyList<string> ops; List<int> runsInLog; int dropped; long startedAtMs;
        lock (_opLogLock)
        {
            ops = Ui.OpLog;
            runsInLog = _opLog.Select(e => e.Run).Where(r => r > 0).Distinct().OrderBy(r => r).ToList();
            dropped = _opLogDropped;
            startedAtMs = _opLogStartedAtMs;
        }
        var hesitation = Hesitation().Lines();
        var runSpan = runsInLog.Count == 0 ? "" : $"・実行#{runsInLog[0]}〜#{runsInLog[^1]}";
        // 出力は全文（非圧縮）。画面表示は圧縮版だが、監査用にはロスレスの _rawDiagLogs を使う。
        var logs = _rawDiagLogs.Count > 0 ? _rawDiagLogs : Ui.Logs;
        if (ops.Count == 0 && logs.Count == 0) return null;
        const string stampFormat = "yyyy\\/MM\\/dd HH:mm:ss";
        var ts = DateTime.Now.ToString(stampFormat, CultureInfo.InvariantCulture);
        var startedAt = DateTimeOffset.FromUnixTimeMilliseconds(startedAtMs).ToLocalTime().ToString(stampFormat, CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append("MAGI ログ (Native)  出力: ").Append(ts).Append('\n');
        sb.Append(EnvironmentLine()).Append('\n');
        sb.Append($"状態: {Ui.Staff}名/{Ui.Days}日 ・ 必須={Ui.BestHard} 合計={Ui.TotalViolations}\n");
        sb.Append(PeriodLine()).Append('\n');
        sb.Append($"\n{OpLogText.HesitationHead}\n");   // [3.697.0] 迷いの指標（手で変更・案・下書き・空白・案を見てから）
        foreach (var line in hesitation) sb.Append(line).Append('\n');
        sb.Append($"\n==== 操作ログ（新しい順 {ops.Count}件{runSpan}）====\n");
        sb.Append(OpLogText.Note(startedAt, dropped)).Append('\n');
        foreach (var line in ops) sb.Append(line).Append('\n');
        sb.Append($"\n==== 診断ログ（{RunTag(_lastDiagSerial)}の全文 {logs.Count}件）====\n");
        // [3.408.0相当] 操作ログは履歴・診断ログは直近1回ぶん。実行が2回以上あるとき、両者を続けて
        //   読むと前の実行の「グローバル最良更新」と直近の「全体最良更新=0回」が同一実行の矛盾に見える。
        //   どの行がどの実行かは行頭の #N で分かる、と明示する。
        if (runsInLog.Count > 1)
        {
            sb.Append($"※操作ログは複数回の実行を含みます（行頭 #N）。この診断ログは {RunTag(_lastDiagSerial)} のものだけです。\n");
        }
        foreach (var line in logs) sb.Append(line).Append('\n');
        // [3.379.0相当] 最適化のあとに1回でも編集/再チェックすると診断が丸ごと入れ替わるため、
        //   直近のエンジン実行ぶんを別セクションで必ず残す（同一なら重複させない）。
        var run = _lastRunDiagLogs;
        if (run.Count > 0 && !run.SequenceEqual(logs))
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(_lastRunDiagAtMs)
                .ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            sb.Append($"\n==== 直近の{_lastRunDiagLabel}の診断ログ（{RunTag(_lastRunDiagSerial)}・{at} 時点・全文 {run.Count}件）====\n");
            sb.Append("※上の診断ログはその後の編集/再チェックで作り直された最新版です。こちらは実行時のもの。\n");
            foreach (var line in run) sb.Append(line).Append('\n');
        }
        var rejected = _rejectedRunDiagLogs;
        if (rejected.Count > 0)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(_rejectedRunDiagAtMs)
                .ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            sb.Append($"\n==== 採用しなかった実行の診断ログ（{RunTag(_rejectedRunDiagSerial)}・{at}・全文 {rejected.Count}件）====\n");
            sb.Append("※結果が前回より良くならず、勤務表は前回のままです。この診断は表示中の勤務表のものではありません。\n");
            foreach (var line in rejected) sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>[3.694.0] 状態行の直後の 1 行: 期間と指紋（書き出し時点）。勤務表がなければ「期間=なし」。</summary>
    private string PeriodLine() =>
        _state is { } st
            ? $"期間={OpLogText.Period(st.StartDate, st.EndDate, st.DayCount)} ・ 状態指紋={OpLogText.Hex16(StateKey(st))}"
              + (_currentSchedule is { } sched ? $" ・ 盤面指紋={OpLogText.Hex16(BoardKey(sched))}" : "")
            : "期間=なし";

    private static readonly JsonSerializerOptions LogJsonOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>操作ログ・診断ログ・現在の違反サマリを構造化JSONで書き出す（監査用）。</summary>
    public string? ExportLogsJson()
    {
        if (Ui.OpLog.Count == 0 && Ui.Logs.Count == 0) return null;
        var o = new JsonObject
        {
            ["exportedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["environment"] = EnvironmentLine(),   // [3.360.0相当] 版・端末・コア数・ネイティブ可否（テキスト版と同一）
            ["staff"] = Ui.Staff,
            ["days"] = Ui.Days,
            ["shifts"] = Ui.Shifts,
            ["hard"] = Ui.BestHard,
            ["soft"] = Ui.BestSoft,
            ["total"] = Ui.TotalViolations,
            ["satisfaction"] = Ui.Satisfaction,
            // [N6相当] satisfaction は 0-100 の進捗スコア（違反減少度）であり希望充足率ではない。
            //   外部AI/人間の誤読が実際に発生したため意味を同梱する。
            ["satisfactionMeaning"] = "0-100の進捗スコア（必須・合計違反の減少度）。希望充足率ではありません",
        };
        // [3.694.0] テキスト版の期間行・注記と同じ値（キーの追加のみ）。
        if (_state is { } st)
        {
            o["startDate"] = st.StartDate;
            o["endDate"] = st.EndDate;
            o["stateFingerprint"] = OpLogText.Hex16(StateKey(st));
        }
        if (_currentSchedule is { } sched) o["boardFingerprint"] = OpLogText.Hex16(BoardKey(sched));

        IReadOnlyList<string> ops; List<int> runsInLog;
        lock (_opLogLock)
        {
            ops = Ui.OpLog;
            runsInLog = _opLog.Select(e => e.Run).Where(r => r > 0).Distinct().OrderBy(r => r).ToList();
            o["opLogStartedAt"] = _opLogStartedAtMs;
            o["opLogDropped"] = _opLogDropped;
        }
        // [3.697.0] テキスト版の「操作の要約（迷いの指標）」と同じ数。
        var h = Hesitation();
        var hj = new JsonObject
        {
            ["manualChanges"] = h.ManualChanges, ["undo"] = h.Undo, ["redo"] = h.Redo,
            ["searches"] = h.Searches, ["searchesWithResult"] = h.SearchesWithResult, ["searchesEmpty"] = h.SearchesEmpty, ["autoSearches"] = h.AutoSearches,
            ["applied"] = h.Applied, ["notNow"] = h.NotNow, ["consulted"] = h.Consulted,
            ["autoRuns"] = h.AutoRuns, ["drafts"] = h.Drafts, ["draftsRightAfterResult"] = h.DraftsRightAfterResult,
            ["closedWithoutApply"] = h.ClosedWithoutApply,
            ["longestGapMs"] = h.LongestGapMs is { } g ? JsonValue.Create(g) : null,
        };
        if (h.LongestGapMs is not null) { hj["longestGapFrom"] = h.LongestGapFromMs; hj["longestGapTo"] = h.LongestGapToMs; }
        hj["medianSeenSec"] = h.MedianSeenSec is { } ms ? JsonValue.Create(ms) : null;
        o["hesitation"] = hj;
        var opArr = new JsonArray();
        foreach (var line in ops) opArr.Add(line);
        o["opLog"] = opArr;

        var logs = _rawDiagLogs.Count > 0 ? _rawDiagLogs : Ui.Logs;
        var diagArr = new JsonArray();
        foreach (var line in logs) diagArr.Add(line);
        o["diagLog"] = diagArr;

        // [3.408.0相当] 帰属の鍵。opLog の行頭 #N と対応する。これが無いと、複数回実行したあとの
        //   書き出しで前の実行の「グローバル最良更新」と直近の「全体最良更新=0回」が同一実行の矛盾に見える。
        o["diagRun"] = _lastDiagSerial;

        var runsArr = new JsonArray();
        foreach (var r in runsInLog) runsArr.Add(r);
        o["runsInOpLog"] = runsArr;

        // [3.379.0相当] テキスト版と同じ理由＝最適化後の編集で diagLog は作り直されるため実行時のぶんも残す。
        if (_lastRunDiagLogs.Count > 0)
        {
            o["lastRunLabel"] = _lastRunDiagLabel;
            o["lastRunSerial"] = _lastRunDiagSerial;
            o["lastRunAt"] = _lastRunDiagAtMs;
            var lastRunArr = new JsonArray();
            foreach (var line in _lastRunDiagLogs) lastRunArr.Add(line);
            o["lastRunDiagLog"] = lastRunArr;
        }

        if (_rejectedRunDiagLogs.Count > 0)
        {
            o["rejectedRunSerial"] = _rejectedRunDiagSerial;
            o["rejectedRunAt"] = _rejectedRunDiagAtMs;
            var rejectedArr = new JsonArray();
            foreach (var line in _rejectedRunDiagLogs) rejectedArr.Add(line);
            o["rejectedRunDiagLog"] = rejectedArr;
        }

        var breakdownObj = new JsonObject();
        foreach (var (k, v) in Ui.Breakdown) breakdownObj[k] = v;
        o["breakdown"] = breakdownObj;

        return o.ToJsonString(LogJsonOptions);
    }

    // ===== CSV取込 =====

    /// <summary>
    /// [3.414.0/I-02相当] CSV取込は期間を推定して黙って確定していた（<see cref="RosterCsvImport"/> は
    /// タイトルに年月が無ければ当年1月、<see cref="FlatRosterCsvImport"/> は曜日行から当年で最初に
    /// 一致する月・曜日行が無ければ当年1月）。期間は勤務表の根幹で、間違っていれば曜日の平準化も
    /// 日付表示もずれるのに、画面には「N名 / M日」しか出ず推定したことすら伝わらなかった。何日から
    /// 取り込んだかを必ず出す。挙動は不変＝知らせるだけで、違っていれば条件タブの「月次条件」で直せる。
    /// </summary>
    private static string PeriodNote(string startDate) =>
        $"｜期間の開始を「{startDate}」として取り込みました（CSVに年月が無い場合は推定です。条件タブの「月次条件」で直せます）";

    /// <summary>テンプレCSVの凡例に無い記号を名指しする（Kotlin <c>rosterUnknownNote</c>、Android 3.475.0）。</summary>
    private string RosterUnknownNote(IReadOnlyList<string> unknown)
    {
        if (unknown.Count == 0) return "";
        var top = string.Join("・", unknown.GroupBy(s => s).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key}({g.Count()})"));
        LogOp("W", $"勤務表CSV取込 凡例に無い記号 {unknown.Count}セル: {top}（休として取り込みました）");
        return $"｜⚠ 凡例に無い記号 {unknown.Count}セル（{top}）は休として取り込みました（CSVの凡例に記号を足して取り込み直すと、そのシフトで入ります）";
    }

    /// <summary>
    /// CSV取込の振り分け。病院などの「勤務表テンプレCSV」(ユニット/スタッフ/凡例を含む完全な1ヶ月表) は
    /// 新規データセットとして丸ごと取り込む（<see cref="RosterCsvImport"/>）。それ以外は、既存データへ
    /// 勤務表だけを重ねる従来の取込（<see cref="ImportCsv"/>）に回す（既存データが無ければ案内のみ）。
    /// </summary>
    public void ImportCsvSmart(string rawText)
    {
        var text = MojibakeRepair.Repair(rawText);
        if (RosterCsvImport.Detect(text))
        {
            MagiState? st;
            var unknownSym = new List<string>();
            try { st = RosterCsvImport.Parse(text, unknownOut: unknownSym); } catch { st = null; }
            if (st is not null)
            {
                // 凡例(記号一覧)が無いとシフトが「休」1種のみになり全セルが公休化する。
                // 取り込まず原因をオペレーターに表示する（Excel保存で凡例が消えるケース）。
                if (st.ShiftCount <= 1)
                {
                    Ui.MessageIsError = true;
                    Ui.Message = "CSVを取り込めませんでした。シフト記号（凡例）が見つかりません。テンプレCSV末尾の『記号 / 時刻 …』一覧は、Excelで開いて保存すると消えることがあります。元のファイルをそのまま取り込んでください。";
                    LogOp("W", $"勤務表CSV取込 中止: 凡例なし（シフト{st.ShiftCount}種のみ→全公休化を防止）");
                    return;
                }
                LogOp("I", $"勤務表CSVを新規取込: {st.StaffCount}名 / {st.DayCount}日 / {st.ShiftCount}シフト / {st.GroupCount}ユニット / 期間{st.StartDate}〜{st.EndDate}");
                Load(StateJsonSerializer.Serialize(st, st.Schedule.ToIntArray2D()), PeriodNote(st.StartDate) + RosterUnknownNote(unknownSym));
                return;
            }
            // テンプレらしいが解析不能 → 既存取込にフォールバック（または案内）。
        }
        // ユニット列形式（凡例なし: ユニット,No,役職,氏名,1,2,…）の勤務表CSV → 新規データセットとして取込。
        if (FlatRosterCsvImport.Detect(text))
        {
            MagiState? st;
            try { st = FlatRosterCsvImport.Parse(text); } catch { st = null; }
            if (st is not null)
            {
                // [3.414.0/I-02相当] この形式は必ず期間を推定する（曜日行から当年で最初に一致する月・
                //   曜日行が無ければ当年1月）。何日から取り込んだかを必ず出す（挙動は不変）。
                LogOp("I", $"勤務表CSV(ユニット列形式)を新規取込: {st.StaffCount}名 / {st.DayCount}日 / {st.ShiftCount}シフト / {st.GroupCount}ユニット / 期間{st.StartDate}〜{st.EndDate}（推定）");
                Load(StateJsonSerializer.Serialize(st, st.Schedule.ToIntArray2D()), PeriodNote(st.StartDate));
                return;
            }
            Ui.MessageIsError = true;
            Ui.Message = "CSVを取り込めませんでした（ユニット列の形式として読めません）。ヘッダ行（ユニット, No, 役職, 氏名, 1, 2, …）と氏名列を確かめてから、もう一度取り込んでください。";
            LogOp("W", "勤務表CSV(ユニット列形式)取込 失敗: 解析不能");
            return;
        }
        if (_state is null)
        {
            Ui.MessageIsError = true;
            Ui.Message = "このCSVを取り込めませんでした（開いているデータがありません。勤務表だけのCSVは、開いているデータに重ねて取り込みます）。先に『データを開く』で基本データを読み込むか、病院の勤務表の書式（テンプレート）のCSVをご利用ください。";
            return;
        }
        // [3.282.0相当] 修復済みテキストをそのまま渡す（旧: rawText を渡し ImportCsv 内で二重に repair＝
        //   結果は同一だが無駄な再修復と非対称があった）。
        ImportCsv(text);
    }

    /// <summary>
    /// 勤務表テンプレCSVを、利用者の選択（勤務表 or 希望シフト）で新規データとして取り込む。
    ///  - asWishes=false: 本表を初期割り当て(勤務表)として読み込む。
    ///  - asWishes=true : 本表をスタッフの希望として読み込み、勤務表は空(全公休)で開始（最適化で尊重）。
    /// </summary>
    public void ImportRosterAs(string rawText, bool asWishes)
    {
        var text = MojibakeRepair.Repair(rawText);
        MagiState? st;
        var unknownSym = new List<string>();
        try { st = RosterCsvImport.Parse(text, asWishes, unknownSym); } catch { st = null; }
        if (st is null)
        {
            Ui.MessageIsError = true;
            var quote = CsvUtil.ParseCsvFull(text).UnclosedQuote ? "引用符（\"）が閉じていない行があります。" : "";
            Ui.Message = $"{(asWishes ? "希望シフト" : "勤務表")}としてCSVを取り込めませんでした（形式を読めません）。{quote}病院の勤務表の書式（テンプレート）のCSVか、形式をご確認ください。";
            return;
        }
        if (st.ShiftCount <= 1)
        {
            Ui.MessageIsError = true;
            Ui.Message = "CSVを取り込めませんでした。シフト記号（凡例）が見つかりません。テンプレCSV末尾の『記号 / 時刻 …』一覧は、Excelで保存すると消えることがあります。元のファイルをそのまま取り込んでください。";
            LogOp("W", $"{(asWishes ? "希望シフト" : "勤務表")}CSV取込 中止: 凡例なし（シフト{st.ShiftCount}種のみ）");
            return;
        }
        var kind = asWishes ? "希望シフト" : "勤務表";
        LogOp("I", $"{kind}として新規取込: {st.StaffCount}名 / {st.DayCount}日 / {st.ShiftCount}シフト / {st.GroupCount}ユニット / 期間{st.StartDate}〜{st.EndDate}" +
            (asWishes ? $"（希望{st.Wishes.Count}件）" : ""));
        Load(StateJsonSerializer.Serialize(st, st.Schedule.ToIntArray2D()), PeriodNote(st.StartDate) + RosterUnknownNote(unknownSym));
    }

    /// <summary>[テスト可視性のための追加] 直近の <see cref="ImportCsv"/> 呼出しが背後で走らせる Task。</summary>
    internal Task? LastImportCsvTask { get; private set; }

    public void ImportCsv(string rawText)
    {
        // [3.404.0相当] 旧: 入口ガードが無く、「job = viewModelScope.launch」が走行中の最適化の参照を
        //   キャンセルせずに上書きしていた＝その最適化は「やめる」で止められないゾンビになる
        //   （3.271.0 が GenerateSmartInitial で直したのと同型の取り残し）。
        if (RunBlockedByInFlight("CSV取込")) return;
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null) return;
        RunCsvImport(st, sched, partial: false, ct => ParseCsvOrAskAsync(st, sched, rawText, ct));
    }

    /// <summary>確認待ちの部分取込。<see cref="UiState.CsvPartialPrompt"/> と同時に立て外す（<see cref="DropCsvPartial"/>）。保存しない。</summary>
    private CsvPartialImport.Pending? _csvPartialPending;

    /// <summary>「この部分だけ取り込む」。指紋が作成時と同じときだけ、通常の取込と同じ適用（<see cref="RunCsvImport"/>）へ渡す。</summary>
    public void ConfirmCsvPartialImport()
    {
        var pending = _csvPartialPending;
        DropCsvPartial();
        if (pending is null) return;
        if (RunBlockedByInFlight("CSV取込")) return;
        var st = _state;
        var sched = _currentSchedule;
        CsvPartialImport.Resolution resolution = st is not null && sched is not null
            ? CsvPartialImport.Resolve(pending, StateKey(st), BoardKey(sched))
            : CsvPartialImport.Resolution.Stale.Instance;
        if (resolution is CsvPartialImport.Resolution.Apply apply && st is not null && sched is not null)
            RunCsvImport(st, sched, partial: true, _ => Task.FromResult<ScheduleRunResult?>(apply.Pending.Ask.Result));
        else Notify(CsvPartialImport.Stale, "W");
    }

    public void CancelCsvPartialImport()
    {
        var had = _csvPartialPending is not null;
        DropCsvPartial();
        if (had) Notify(CsvPartialImport.Cancelled);
    }

    private void DropCsvPartial()
    {
        _csvPartialPending = null;
        if (Ui.CsvPartialPrompt is not null) Ui.CsvPartialPrompt = null;
    }

    /// <summary>[Android 3.727.1] 反映前の確認待ちの取込（結果と、作った時点の設定・盤面の指紋）。<see cref="UiState.CsvImportPrompt"/> と同時に立て外す。保存しない。</summary>
    private sealed record CsvImportPending(ScheduleRunResult Result, long StateKey, long BoardKey);
    private CsvImportPending? _csvImportPending;

    private void DropCsvImport()
    {
        _csvImportPending = null;
        if (Ui.CsvImportPrompt is not null) Ui.CsvImportPrompt = null;
    }

    /// <summary>確認の「取り込む」。指紋が作成時と同じときだけ、確認済みとして同じ結果を当てる（Kotlin <c>confirmCsvImport</c>）。</summary>
    public void ConfirmCsvImport()
    {
        var pending = _csvImportPending;
        DropCsvImport();
        if (pending is null) return;
        if (RunBlockedByInFlight("CSV取込")) return;
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null || StateKey(st) != pending.StateKey || BoardKey(sched) != pending.BoardKey) { Notify(CsvPartialImport.Stale, "W"); return; }
        RunCsvImport(st, sched, partial: false, _ => Task.FromResult<ScheduleRunResult?>(pending.Result), confirmed: true);
    }

    public void CancelCsvImport()
    {
        var had = _csvImportPending is not null;
        DropCsvImport();
        if (had) Notify(CsvPartialImport.Cancelled);
    }

    /// <summary>適用してよい結果を返す。引用符が閉じていないときは確認待ち／断りを画面に出して null。</summary>
    private async Task<ScheduleRunResult?> ParseCsvOrAskAsync(MagiState st, int[][] sched, string rawText, CancellationToken ct)
    {
        var text = MojibakeRepair.Repair(rawText);
        // [3.282.0相当] JSON側(LoadAsync)と同じ是正: BOM除去だけの健全なCSVで誤警告しない。
        if (MojibakeRepair.WasDecoded(rawText, text))
        {
            LogOp("W", "文字化け（二重エンコード）を自動修復してCSVを取り込みました。元のファイル自体は修復されません");
        }
        switch (await OffUi(() => CsvPartialImport.Judge(text, st, sched), ct))
        {
            case CsvPartialImport.Verdict.Ask ask:
                _csvPartialPending = new CsvPartialImport.Pending(ask, StateKey(st), BoardKey(sched));
                Ui.Running = false;
                Ui.MessageIsError = false;
                Ui.Message = null;
                Ui.CsvPartialPrompt = ask.Prompt;
                LogOp("I", $"CSV取込 確認待ち: 引用符が閉じていません（{ask.EndLine}行目まで {ask.Matched}名分が読めました）");
                return null;
            case CsvPartialImport.Verdict.NothingReadable:
                Ui.MessageIsError = true;
                Ui.Running = false;
                Ui.Message = $"CSVを取り込めませんでした。{CsvPartialImport.NothingReadable}。引用符（\"）の閉じ忘れを直してから、もう一度取り込んでください";
                LogOp("W", "CSV取込 失敗: 引用符が閉じていなくて読めた職員の行がないため取込を中止しました");
                return null;
        }
        return await OffUi(() => ScheduleCsvBridge.Parse(text, st, sched), ct);
    }

    /// <summary>
    /// 裏で計算し、その間に止められていたら投げる＝確認も断りも画面に出さない。<c>Task.Run(…, ct)</c> だけでは、始まったあとの中止は見られない
    /// （Kotlin の <c>withContext</c> は戻るときに見る）。
    /// </summary>
    private static async Task<T> OffUi<T>(Func<T> work, CancellationToken ct)
    {
        var result = await Task.Run(work, ct);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>取込の適用本体。<paramref name="produce"/> が null なら適用しない。<paramref name="partial"/>＝確認済みの部分取込（結果メッセージに注意を残す）。</summary>
    private void RunCsvImport(MagiState st, int[][] sched, bool partial, Func<CancellationToken, Task<ScheduleRunResult?>> produce, bool confirmed = false)
    {
        Ui.MessageIsError = false;
        Ui.Running = true;
        Ui.Message = "CSV取込中…";
        // 取り込まずに終わったとき（確認待ち・氏名の不一致・中止・失敗）は盤面が変わらない＝始めに外す代行の記録を戻す
        var record = Ui.AgentRecord;
        var boardToken = BeginBoardJob("CSV取込");
        var cts = new CancellationTokenSource();
        _job = cts;
        LastImportCsvTask = ImportCsvCoreAsync(st, sched, partial, produce, boardToken, cts.Token, confirmed, record);
    }

    private async Task ImportCsvCoreAsync(
        MagiState st, int[][] sched, bool partial, Func<CancellationToken, Task<ScheduleRunResult?>> produce,
        int boardToken, CancellationToken ct, bool confirmed = false, AgentRecord? record = null)
    {
        var pushedUndo = false;
        var applied = false;
        var ui0 = KeepUi(); var result0 = _resultSchedule;
        try
        {
            var res = await produce(ct);
            if (res is null) return;
            // 取込失敗の明示: 氏名が1件も一致しなければ適用せず、オペレーターに原因を表示する。
            if (res.Matched == 0)
            {
                Ui.MessageIsError = true;
                Ui.Running = false;
                Ui.Message = res.AmbiguousNames.Count > 0
                    ? $"CSVを取り込めませんでした。{ScheduleCsvBridge.AmbiguousText(res.AmbiguousNames)}。条件タブ＞職員管理とCSVの両方で名前を区別してから、もう一度取り込んでください"
                    : "CSVを取り込めませんでした。一致する職員名がありません。CSVの1列目の氏名と列の並び（氏名, 1日目, 2日目, …）を今のデータに合わせてから、もう一度取り込んでください";
                LogOp("W", "CSV取込 失敗: 職員名が0件一致のため取込を中止しました（氏名/列レイアウトを確認）");
                return;
            }
            // [Android 3.727.1] 反映の前に件数と注意を見せる（部分取込は引用符の確認で既に 1 度聞いた＝重ねて聞かない）。
            if (!partial && !confirmed)
            {
                var hardNow = await OffUi(() => UnifiedViolationChecker.Check(st, sched.Copy2D()).Hard, ct);
                _csvImportPending = new CsvImportPending(res, StateKey(st), BoardKey(sched));
                Ui.Running = false;
                Ui.MessageIsError = false;
                Ui.Message = null;
                Ui.CsvImportPrompt = CsvImportPreview.CsvImportPreviewLines(res, st.StaffCount, sched, hardNow);
                LogOp("I", $"CSV取込 確認待ち: {res.Matched}/{st.StaffCount}名一致 必須={res.Report.Hard}");
                return;
            }
            ui0 = KeepUi(); result0 = _resultSchedule;
            PushUndo();
            pushedUndo = true;
            _boardReplaceRev++;
            _currentSchedule = res.Schedule.Copy2D();
            AutoSave();
            _resultSchedule = res.Schedule.Copy2D();
            // 取込で値が変わったセルの手動固定は取り込んだ値へ追従させる（手の編集 SetCell と同じ規約）。同じ undo 段。
            var (followed, pinsMoved) = st.WithPinsFollowingBoard(sched, res.Schedule);
            _state = followed.WithSchedule(res.Schedule);
            var pinNote = pinsMoved > 0 ? $"｜手動固定 {pinsMoved} 件を取り込んだ値に合わせました" : "";
            var total = st.StaffCount;
            // [3.410.0/I-01相当] シフト一覧に無い記号は取り込めない。旧: 黙って読み飛ばしていたため、
            //   誤字や凡例漏れが「休のまま」「元のまま」として静かに混入した。件数と記号を必ず出す。
            // [3.413.0/I-08相当] 引用符が閉じないCSVは残りの行が丸ごと消える＝「氏名不一致でスキップ」と
            //   区別が付かず部分的な成功に見える。必ず名指しする。
            var quoteWarn = partial ? CsvPartialImport.AppliedWarning : "";
            var unk = res.UnknownCells > 0
                ? $"｜読めない記号 {res.UnknownCells}セル({string.Join("・", res.UnknownSymbols)})は取り込めませんでした"
                : "";
            var dateWarn = res.HeaderDateMismatches > 0
                ? $"｜⚠ CSVヘッダの日付が今の期間と{res.HeaderDateMismatches}列ズレています（列の位置で取り込みました）" : "";
            var dupWarn = (res.AmbiguousNames.Count > 0 ? $"｜⚠ {ScheduleCsvBridge.AmbiguousText(res.AmbiguousNames)}" : "") +
                (res.DuplicateRowNames.Count > 0 ? $"｜⚠ 同じ職員の行が複数あり、後の行で上書きしました: {string.Join("・", res.DuplicateRowNames)}" : "");
            var lost = CsvImportPreview.CsvLostNotes(res, "取り込みませんでした");
            var msg = $"{CsvImportPreview.CsvImportDoneHead(res, total)}｜必須={res.Report.Hard} 合計={res.Report.Total}{string.Concat(lost.Select(n => $"｜⚠ {n}"))}{unk}{quoteWarn}{dateWarn}{dupWarn}{pinNote}";
            await PushReportAsync(_state ?? st, res.Schedule, res.Report, transform: ui =>
            {
                ui.MessageIsError = res.UnknownCells > 0 || partial || res.HeaderDateMismatches > 0 || dupWarn.Length > 0 || lost.Count > 0;
                ui.Running = false;
                ui.HasResult = true;
                ui.EngineRan = false;
                ui.RanBeforeEdit = false;
                ui.RelaxedBoard = false;
                ui.KeptPrevious = false;
                ui.Message = msg;
            }, ct: ct);
            applied = true;
            DropPreDraft();
            if (res.Matched >= 1 && res.Matched < total)
            {
                LogOp("W", $"CSV取込 一部のみ反映: {res.Matched}/{total}名一致" + (CsvImportPreview.CsvSkipNote(res, total) is { } skip ? $"（{skip}）" : ""));
            }
            if (lost.Count > 0) LogOp("W", "CSV取込 " + string.Join(" / ", lost));
            if (partial) LogOp("W", "CSV取込 引用符が閉じていないため、読めた部分だけを取り込みました");
            if (res.UnknownCells > 0)
            {
                LogOp("W", $"CSV取込 読めない記号 {res.UnknownCells}セル: {string.Join("・", res.UnknownSymbols)}（シフト一覧に無い記号）");
            }
            if (dupWarn.Length > 0) LogOp("W", "CSV取込 " + dupWarn.Substring("｜⚠ ".Length).Replace("｜⚠ ", " / "));
            LogOp("I", $"CSV取込 完了 {res.Matched}名一致 必須={res.Report.Hard} 合計={res.Report.Total}");
        }
        catch (OperationCanceledException)
        {
            // [Android 3.592.0] PushUndo 済み（＝盤面を既に書き換え済み）なら取込前へ戻す。旧 C#: 診断の中止・例外を
            //   捕まえても内部盤面・自動保存は書き換えたままだった。
            if (pushedUndo) RollbackBoardCommit(st, sched, result0, ui0);
            Ui.MessageIsError = false;
            Ui.Running = false;
            Ui.Message = "CSV取込を中止しました";   // [3.404.0相当]
            throw;
        }
        catch (Exception e)
        {
            if (pushedUndo) RollbackBoardCommit(st, sched, result0, ui0);
            Ui.Running = false;
            Ui.Message = $"CSVを取り込めませんでした（{FailureWords.Of(e, FailureKind.Load)}）。ファイルの中身を確認して、もう一度お試しください";
            Ui.MessageIsError = true;
        }
        finally
        {
            if (EndBoardJob(boardToken) && !applied) Ui.AgentRecord = record;
        }
    }

    /// <summary><see cref="PushUndo"/> と開始時の書き込みが外す画面の表示の控え（Kotlin は <c>UiState</c> の写し <c>ui0</c> をそのまま渡す。C# の UiState は書き換える作りなので、戻す項目だけを控える）。</summary>
    private sealed record UiBefore(bool HasResult, bool EngineRan, bool RanBeforeEdit, bool RelaxedBoard, ChangeSummary? RunSummary, string? RunDelta,
        IReadOnlyList<FixSuggestion> FixSuggestions, FixTierView? FixTiers, bool FixSearched, string FixFocusName, string FixDoneKey, string FixFailedKey,
        IReadOnlyList<string> StalledHardFamilies, V6FinalPort.StopSummary? StopSummary, AgentRecord? AgentRecord, string? PreDraftNotice, bool KeptPrevious,
        V6FinalPort.BoundSummary? BoundSummary, IReadOnlyList<HardCauseText.Block> HardCauses);

    private UiBefore KeepUi() => new(Ui.HasResult, Ui.EngineRan, Ui.RanBeforeEdit, Ui.RelaxedBoard, Ui.RunSummary, Ui.RunDelta,
        Ui.FixSuggestions, Ui.FixTiers, Ui.FixSearched, Ui.FixFocusName, Ui.FixDoneKey, Ui.FixFailedKey,
        Ui.StalledHardFamilies, Ui.StopSummary, Ui.AgentRecord, Ui.PreDraftNotice, Ui.KeptPrevious, Ui.BoundSummary, Ui.HardCauses);

    /// <summary>[Android 3.592.0] CSV取込・下書きづくりの中止や失敗のとき、PushUndo 直後の状態（st/sched）へ戻す。PushUndo が積んだ段も外し、消えたやり直しの段と画面の表示 <paramref name="ui0"/> を戻す。
    /// 置き換え前の勤務表のカードは、控え（<see cref="_preDraft"/>）が残っているときだけ（取込は、入れ終えてから控えを捨てる）。</summary>
    private void RollbackBoardCommit(MagiState st, int[][] sched, int[][]? result, UiBefore ui0)
    {
        _currentSchedule = sched;
        _state = st;
        _resultSchedule = result;
        // 外した段の盤面へ戻る＝元に戻すと同じく、その段に退避した「他の案」も戻す。
        var own = _undoStack.Last?.Value;
        if (own is not null) _undoStack.RemoveLast();
        if (_pushLoss is { } loss && loss.Serial == own?.Serial)
        {
            foreach (var old in loss.Oldest.Reverse()) _undoStack.AddFirst(old);
            _redoStack.Clear();
            foreach (var redo in loss.Redo) _redoStack.AddLast(redo);
        }
        _pushLoss = null;
        RestoreAlts(own?.Alts);
        Ui.CanUndo = _undoStack.Count > 0;
        Ui.CanRedo = _redoStack.Count > 0;
        Ui.HasResult = ui0.HasResult; Ui.EngineRan = ui0.EngineRan; Ui.RanBeforeEdit = ui0.RanBeforeEdit; Ui.RelaxedBoard = ui0.RelaxedBoard; Ui.KeptPrevious = ui0.KeptPrevious;
        Ui.RunSummary = ui0.RunSummary; Ui.RunDelta = ui0.RunDelta; Ui.StopSummary = ui0.StopSummary; Ui.StalledHardFamilies = ui0.StalledHardFamilies;
        Ui.BoundSummary = ui0.BoundSummary; Ui.HardCauses = ui0.HardCauses;   // StopSummary を入れると消えるので後
        Ui.FixSuggestions = ui0.FixSuggestions; Ui.FixTiers = ui0.FixTiers; Ui.FixSearched = ui0.FixSearched;
        Ui.FixFocusName = ui0.FixFocusName; Ui.FixDoneKey = ui0.FixDoneKey; Ui.FixFailedKey = ui0.FixFailedKey;
        Ui.AgentRecord = ui0.AgentRecord; Ui.PreDraftNotice = _preDraft is null ? null : ui0.PreDraftNotice;
        AutoSave();
    }

    /// <summary>取込種別を取り違えた可能性の判定: 勤務表(スケジュール)CSVらしいか。</summary>
    private static bool LooksLikeScheduleCsv(string t)
    {
        var lines = t.Split('\n');
        if (lines.Length == 0) return false;
        // ScheduleCsvBridge.Build のヘッダ「スタッフ \ 日付,…」、または集計ブロック「集計,…」。
        var head = lines[0].Trim();
        if (head.StartsWith("スタッフ") && head.Contains("日付")) return true;
        return lines.Any(l => l.TrimStart().StartsWith("集計,"));
    }

    /// <summary>種類別取込で別形式CSVの取り違えを推定して利用者向けヒントを返す（無ければ空）。職員一覧は取込の前、ほかは0件のとき。
    /// 案内先はこのアプリの設定タブにあるボタン名（Android の取込種別・出力タブの語は C# の画面に無い）。</summary>
    private static string ComponentImportMismatchHint(string repairedText, string what = "希望・制約", string buttons = "『希望シフトCSVを書き出す』『各制約CSVを書き出す』")
    {
        // 未閉引用符は「取り込める行が0件」ではなく書式の誤り（Android 3.475.0）。
        if (CsvUtil.ParseCsvFull(repairedText).UnclosedQuote)
            return "引用符（\"）が閉じていない行があります。開いた引用符から後ろが1つのセルにまとめて入ってしまうため、書式を直してから取り込んでください。";
        if (RosterCsvImport.Detect(repairedText) || FlatRosterCsvImport.Detect(repairedText))
            return "これは勤務表全体（病院の勤務表の書式）のCSVのようです。設定タブの『名簿CSVを新規データとして取り込む』で取り込んでください。";
        if (LooksLikeScheduleCsv(repairedText))
            return $"これは勤務表（スケジュール）CSVのようで、{what}は含まれていません。専用CSVを、設定タブの『データ（種類別のCSV）』にある{buttons}で出して取り込んでください。";
        return "";
    }

    /// <summary>[コンポーネント別取込] スタッフ一覧CSV（氏名,グループ,スキル）。既存は所属群/スキルを更新、未知の氏名は新規追加（勤務表に休の行を追加）。</summary>
    public void ImportStaffCsv(string rawText)
    {
        var st = _state;
        var sched = _currentSchedule;
        if (st is null || sched is null)
        {
            Ui.MessageIsError = false;
            Ui.Message = "職員一覧を取り込めませんでした（開いているデータがありません）。職員一覧は既存データに追加・更新するので、先に『データを開く』でデータを開いてください";
            return;
        }
        var text = MojibakeRepair.Repair(rawText);
        // 未知の氏名を新規追加する経路なので、別形式のCSVは0件を待たずに断る（見出し・集計行・種別タグが職員として入る）。
        var mis = ComponentImportMismatchHint(text, what: "職員一覧", buttons: "『職員一覧CSVを書き出す』");
        if (mis.Length == 0 && StaffCsvIO.OtherKindOf(text) is { } other)
            mis = $"これは{other}のCSVのようです。" + $"『{other}CSVを取り込む』で取り込んでください。";
        if (mis.Length > 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"職員一覧の取込を中止しました。{mis}";
            LogOp("W", "職員一覧CSV取込 中止: 別形式CSVの取り違えの可能性");
            return;
        }
        StaffCsvIO.StaffUpsertResult? res;
        try { res = StaffCsvIO.ParseUpsert(text, st, sched); } catch { res = null; }
        if (res is null)
        {
            Ui.MessageIsError = true;
            Ui.Message = "職員一覧を取り込めませんでした（追加0・更新0）。形式『氏名,グループ,スキル』（1行=1名）に直してから、もう一度取り込んでください。";
            LogOp("W", "職員一覧CSV取込 失敗: 0件");
            return;
        }
        if (res.Updated == 0 && res.Added == 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"職員一覧を取り込めませんでした。同姓同名で対象を決められない氏名 {string.Join("・", (res.AmbiguousNames ?? Array.Empty<string>()).Take(3))}（その行は変更しません）";
            LogOp("W", $"職員一覧CSV取込 失敗: 同姓同名{res.AmbiguousNames?.Count ?? 0}件のみ");
            return;
        }
        var parts = new List<string>();
        if (res.Added > 0) parts.Add($"{res.Added}名を新規追加");
        if (res.Updated > 0) parts.Add($"{res.Updated}名を更新");

        // [3.413.0/I-07相当] 空でないのに解決できなかった群/スキル記号を必ず知らせる。旧: 新規は先頭
        //   グループ、既存は現状維持へ黙って落ち、空欄と誤記が見分けられなかった。所属グループは
        //   担当できるシフトを決めるので、誤記が通ると説明のつかない盤面になる。
        var badG = res.UnknownGroups;
        var ambiguousTail = res.AmbiguousNames is { Count: > 0 } an ? $"。同姓同名で対象を決められない氏名 {string.Join("・", an.Take(3))}（その行は変更しません）" : "";
        var badS = res.UnknownSkills;
        var warn = new List<string>();
        if (badG.Count > 0)
            warn.Add($"グループ記号 {string.Join("・", badG.Take(3).Select(kv => $"「{kv.Key}」{kv.Value}件"))}{(badG.Count > 3 ? "ほか" : "")}");
        if (badS.Count > 0)
            warn.Add($"スキル記号 {string.Join("・", badS.Take(3).Select(kv => $"「{kv.Key}」{kv.Value}件"))}{(badS.Count > 3 ? "ほか" : "")}");

        var tailWarn = warn.Count == 0
            ? ""
            : $"。⚠ 見つからない{string.Join("／", warn)}（新規は先頭グループ・既存は元のまま。記号をご確認ください）";
        var msg = "職員一覧を取込: " + string.Join("・", parts) + tailWarn + ambiguousTail;
        LogOp(warn.Count == 0 ? "I" : "W",
            $"職員一覧CSV取込: 追加{res.Added} 更新{res.Updated}" +
            (badG.Count > 0 ? $" 未知グループ{badG.Values.Sum()}件" : "") +
            (badS.Count > 0 ? $" 未知スキル{badS.Values.Sum()}件" : ""));
        ApplyStructureWithMessage(new Ws1Result(res.State, res.Schedule), msg);
    }

    /// <summary>[コンポーネント別取込] 希望シフトCSV（氏名,日,希望シフト）。氏名一致で希望を全置換。</summary>
    public void ImportWishesCsv(string rawText)
    {
        var st = _state;
        if (st is null)
        {
            Ui.MessageIsError = false;
            Ui.Message = "希望シフトを取り込めませんでした（開いているデータがありません）。希望シフトは既存データに重ねるので、先に『データを開く』でデータを開いてください";
            return;
        }
        var text = MojibakeRepair.Repair(rawText);
        ComponentImport? res;
        try { res = WishesCsvIO.Parse(text, st); } catch { res = null; }
        if (res is null)
        {
            var hint = ComponentImportMismatchHint(text);
            var tail = hint.Length == 0
                ? "形式は『氏名,日,希望シフト』（例: 古泉 健一,5,休）です。氏名とシフト記号を今のデータに合わせてから、もう一度取り込んでください。"
                : hint;
            Ui.MessageIsError = true;
            Ui.Message = $"希望シフトを取り込めませんでした。取り込める行がありません。{tail}";
            LogOp("W", $"希望シフトCSV取込 失敗: 0件{(hint.Length == 0 ? "" : "（別形式CSVの取り違えの可能性）")}");
            return;
        }
        // [3.329.0/外部レビューH-02相当] この取込は既存の希望を全置換する。中身のある行を1つでも
        //   解釈できなかったら置換しない（旧: 誤記の行を黙って捨て、1行でも有効なら残りの希望を消していた）。
        if (res.Rejected > 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"希望シフトの取込を中止しました（読めない行が{res.Rejected}件）。この取込は既存の希望を置き換えるため、全部読めたときだけ実行します。読めない行を直して、もう一度取り込んでください。例: {string.Join(" ／ ", res.Samples)}";
            LogOp("W", $"希望シフトCSV取込 中止: 読めない行{res.Rejected}件（取込可{res.Accepted}件）例: {string.Join(" ／ ", res.Samples)}");
            return;
        }
        LogOp("I", $"希望シフトCSV取込: {res.Accepted}件を反映（全置換）");
        ApplyStructureWithMessage(res.State, $"希望シフトを取込: {res.Accepted}件を反映（既存の希望は置換）");
    }

    /// <summary>[コンポーネント別取込] 各制約CSV（種別タグ付き）。制約一式＋個人レンジを置換。</summary>
    public void ImportConstraintsCsv(string rawText)
    {
        var st = _state;
        if (st is null)
        {
            Ui.MessageIsError = false;
            Ui.Message = "各制約を取り込めませんでした（開いているデータがありません）。各制約は既存データに重ねるので、先に『データを開く』でデータを開いてください";
            return;
        }
        var text = MojibakeRepair.Repair(rawText);
        ComponentImport? res;
        try { res = ConstraintsCsvIO.Parse(text, st); } catch { res = null; }
        if (res is null)
        {
            var hint = ComponentImportMismatchHint(text);
            var tail = hint.Length == 0
                ? "1列目の種別（連勤/禁止連続/群組合せ禁止/個人レンジ 等）を直してから、もう一度取り込んでください。例: 連勤,5,休,14 ／ 個人レンジ,古泉 健一,A4,6,8"
                : hint;
            Ui.MessageIsError = true;
            Ui.Message = $"各制約を取り込めませんでした。取り込める行がありません。{tail}";
            LogOp("W", $"各制約CSV取込 失敗: 0件{(hint.Length == 0 ? "" : "（別形式CSVの取り違えの可能性）")}");
            return;
        }
        // [3.329.0/外部レビューH-02相当] 制約一式と個人レンジを全置換するので、希望と同じ扱いにする。
        if (res.Rejected > 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = $"各制約の取込を中止しました（読めない行が{res.Rejected}件）。この取込は既存の制約・個人の回数の下限・上限を置き換えるため、全部読めたときだけ実行します。読めない行を直して、もう一度取り込んでください。例: {string.Join(" ／ ", res.Samples)}";
            LogOp("W", $"各制約CSV取込 中止: 読めない行{res.Rejected}件（取込可{res.Accepted}件）例: {string.Join(" ／ ", res.Samples)}");
            return;
        }
        LogOp("I", $"各制約CSV取込: {res.Accepted}件を反映（制約一式を置換）");
        ApplyStructureWithMessage(res.State, $"各制約を取込: {res.Accepted}件を反映（既存の制約・個人の回数の下限・上限は置換）" + MagiConstraintsView.PeriodOverflowNote(res.State));
    }

    /// <summary>[コンポーネント別取込] シフトの色 CSV（記号,色）。載っている記号だけ上書きし、載っていない記号の色は変えない。</summary>
    public void ImportShiftColorsCsv(string rawText)
    {
        var st = _state;
        if (st is null)
        {
            Ui.MessageIsError = false;
            Ui.Message = "シフト色を取り込めませんでした（開いているデータがありません）。シフト色は既存データに重ねるので、先に『データを開く』でデータを開いてください";
            return;
        }
        var text = MojibakeRepair.Repair(rawText);
        ShiftColorsCsvIO.UpsertResult? res;
        try { res = ShiftColorsCsvIO.ParseUpsert(text, st); } catch { res = null; }
        if (res is null)
        {
            var hint = ComponentImportMismatchHint(text);
            Ui.MessageIsError = true;
            Ui.Message = "シフト色を取り込めませんでした。形式を読めません。"
                + (hint.Length == 0 ? "形式『記号,色』（例: 休,#ced1d5）に直してから、もう一度取り込んでください。" : hint);
            LogOp("W", "シフト色CSV取込 失敗: 解析不能");
            return;
        }
        static string Rows(IReadOnlyDictionary<string, int> bad) =>
            string.Join("・", bad.Take(3).Select(kv => $"「{kv.Key}」{kv.Value}件")) + (bad.Count > 3 ? "ほか" : "");
        var warn = new List<string>();
        if (res.UnknownKigou.Count > 0) warn.Add($"未知の記号 {Rows(res.UnknownKigou)}");
        if (res.InvalidHex.Count > 0) warn.Add($"不正な色 {Rows(res.InvalidHex)}");
        var warnText = string.Join("／", warn);
        var logTail = warn.Count == 0 ? "" : $" ({warnText})";
        if (res.Updated == 0)
        {
            Ui.MessageIsError = true;
            Ui.Message = "シフト色の取込失敗（反映0件）。" + (warn.Count == 0
                ? "形式『記号,色』（例: 休,#ced1d5）をご確認ください。"
                : $"⚠ {warnText}。記号はシフトの記号と同じに、色は #ced1d5 の形にしてください。");
            LogOp("W", $"シフト色CSV取込 失敗: 0件{logTail}");
            return;
        }
        LogOp("I", $"シフト色CSV取込: {res.Updated}件を反映{logTail}");
        ApplyStructureWithMessage(res.State, $"シフト色を取込: {res.Updated}件を反映（掲載されない記号の色は現状維持）"
            + (warn.Count == 0 ? "" : $"。⚠ {warnText}（該当行は反映せず現状維持）"));
    }

    // ===== ファイル入出力の通知ヘルパー =====

    /// <summary>
    /// [Result&lt;*&gt; の代替] Kotlin原本の <c>kotlin.Result&lt;*&gt;</c>（ペイロード型は
    /// <see cref="NotifySave"/>/<see cref="NotifyOpenFailure"/> のどちらでも使われないため消去済み）に
    /// 相当する最小の成功/失敗値。WinUI3側の実ファイル保存・読込コード（<c>SettingsView.xaml.cs</c>、
    /// <c>FileOpenPicker</c>/<c>FileSavePicker</c> 経由・2026-09-02にエラーハンドリングを実装済み）が
    /// この型を組み立てて渡す。
    /// </summary>
    public readonly struct IoOutcome
    {
        public bool Success { get; }
        public Exception? Error { get; }
        private IoOutcome(bool success, Exception? error) { Success = success; Error = error; }
        public static IoOutcome Ok() => new(true, null);
        public static IoOutcome Fail(Exception? error) => new(false, error);
    }

    /// <summary>[3.644.0/仕様 5.4] 勤務表 CSV の保存済みの印（純粋な部分は <see cref="CsvSavedMark"/>）。</summary>
    private readonly CsvSavedMark _csvMark = new();
    private void NoteCsvExport(MagiState st, int[][] sched, string csv) => _csvMark.NoteExport(st, sched, csv);
    /// <summary>別のデータや別の月に移ったら、前の CSV の保存は今の内容と関係がない＝印を消す。</summary>
    internal void ClearCsvSaved() { _csvMark.Clear(); Ui.CsvSavedAt = null; }
    /// <summary>[3.643.0→3.644.0] 保存した内容と今の内容を区別する（仕様 5.4）: 同じなら「この内容で保存済み」、違えば「保存した CSV は今の内容と違う」。</summary>
    /// <summary>今月の流れ（<see cref="MonthFlow"/>）の今の 4 段。</summary>
    public IReadOnlyList<FlowStep> MonthFlowNow() => MonthFlow.Steps(Ui.Running, Ui.HasResult, Ui.BestHard, AnalysisTriage.HardText(Ui.Breakdown, Ui.BestHard),
        MagiEngine.V6.SettingIssues.FixItems(Ui.SettingIssues).Count,
        CellSheetLogic.BoardStatusLines(Ui.EngineRan, Ui.HasResult, Ui.CheckRev > 0, Ui.BestHard, Ui.BestSoft, Ui.Breakdown, Ui.RanBeforeEdit).First,
        _csvMark.SavedMatches(_state, _currentSchedule) == true);

    public string? CsvSavedLine() => _csvMark.Line(Ui.CsvSavedAt, _state, _currentSchedule);

    /// <summary>
    /// ファイル書き込みの結果を1行で返す。成功も必ず返すのが肝で、旧実装は成功時も無反応だったため
    /// 「保存できたのか」を画面で確かめる手段が無かった。
    /// </summary>
    public void NotifySave(IoOutcome result, string what)
    {
        if (result.Success)
        {
            Notify($"{what}を保存しました");
            if (what == "勤務表CSV")
            {
                _csvMark.NoteSaved(_state, _currentSchedule);
                Ui.CsvSavedAt = DateTime.Now.ToString("HH:mm");
            }
        }
        else
        {
            LogOp("W", $"{what}の保存に失敗: {ErrorLogText(result.Error)}");
            Notify($"{what}を保存できませんでした（{IoReason(result.Error, saving: true)}）。もう一度お試しください", "W");
        }
    }

    /// <summary>ファイル読み込みの失敗を1行で返す（成功時は呼ばない＝読み込めた事実は中身の表示が示す）。</summary>
    public void NotifyOpenFailure(IoOutcome result, string what)
    {
        LogOp("W", $"{what}の読込に失敗: {ErrorLogText(result.Error)}");
        Notify($"{what}を開けませんでした（{IoReason(result.Error, saving: false)}）。ファイルを確認して、もう一度お試しください", "W");
    }

    /// <summary>ログ用の例外の表記（種類と文）。画面へは出さない（画面は <see cref="IoReason"/> の利用者の言葉）。</summary>
    private static string ErrorLogText(Exception? e) => e is null ? "例外なし" : $"{e.GetType().FullName}: {e.Message}";

    /// <summary>ファイル入出力の失敗を利用者の言葉へ（<see cref="FailureWords"/>。詳しい原因は <see cref="NotifySave"/>/<see cref="NotifyOpenFailure"/> が LogOp へ流す）。</summary>
    private static string IoReason(Exception? e, bool saving) => FailureWords.Of(e, saving ? FailureKind.Save : FailureKind.Load);
}
