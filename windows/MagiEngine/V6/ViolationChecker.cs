using System.Linq;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>Faithful port of Kotlin's <c>MirrorLog</c> data class.</summary>
public sealed record MirrorLog
{
    public long Ts { get; init; }
    public long Iter { get; init; }
    public string Level { get; init; }
    public string Tag { get; init; }
    public string Message { get; init; }

    public MirrorLog(string tag, string message, long iter = 0, string level = "I", long? ts = null)
    {
        Tag = tag;
        Message = message;
        Iter = iter;
        Level = level;
        Ts = ts ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}

/// <summary>
/// Faithful port of Kotlin's <c>ViolationReport</c> data class — the return type of
/// <see cref="UnifiedViolationChecker.Check"/>.
///
/// Parameter order here (required fields first, then the ones with a default value) differs
/// from the Kotlin declaration's textual order (which freely interleaves defaulted and
/// non-defaulted parameters, something Kotlin allows but C# does not for a single constructor
/// signature) — every field's name, type, and default value is otherwise identical; this is a
/// pure declaration-order accommodation, not a behavioral change. The one production call site
/// (<see cref="UnifiedViolationChecker.Check"/>) supplies every field explicitly regardless.
/// </summary>
public sealed record ViolationReport(
    IReadOnlyDictionary<string, string> Violations,
    IReadOnlyDictionary<string, string> NeedViolations,
    IReadOnlyDictionary<string, string> CountViolations,
    IReadOnlyDictionary<string, int> Breakdown,
    int Total,
    int Hard,
    int Soft,
    double WeightedScore,
    // [Set化 移植元] セル("i,j")に重なった全違反クラスを重み降順で保持（Violations は最重1クラス＝
    //   後方互換）。先頭は常に Violations[key] と一致する（不変条件）。
    IReadOnlyDictionary<string, IReadOnlyList<string>>? CellFamilies = null,
    // [3.353.0 移植元] 回数キー("i,k")版。
    IReadOnlyDictionary<string, IReadOnlyList<string>>? CountFamilies = null,
    // [/code-review 移植元] 被覆キー("k,j")版。
    IReadOnlyDictionary<string, IReadOnlyList<string>>? NeedFamilies = null,
    // [場所表示 移植元] fair/weekly はセル単位でなく職員/群×シフト単位の偏りのため violations(mark)
    //   に出せない。"weekly" -> [[staffIdx, dev], ...] / "fair" -> [[staffIdx, shiftIdx, dev], ...]（dev降順）。
    IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>>>? DistLocations = null,
    IReadOnlyList<MirrorLog>? Logs = null,
    // [Kotlin c1Runs 移植元] 期間の制約(c1)の違反窓ラン [職員, 先頭窓の開始日, 窓数, 窓幅]。画面の表示専用の元データ
    //   （Violations はランの先頭 1 セルだけ＝探索の手掛かりは不変）。
    IReadOnlyList<IReadOnlyList<int>>? C1Runs = null,
    // 拡張希望の違反セル（"i,j"）。Breakdown["extWish"]（必須、3.653.0）と同じ集合＝画面の×の違反色が読む。
    IReadOnlyList<string>? ExtWishCells = null)
{
    // Kotlin's emptyMap()/emptyList() defaults, realized as non-null accessors (records can't
    // default a reference-typed positional parameter to a *shared* non-null instance without
    // this null-coalescing indirection, since default parameter values must be compile-time
    // constants in C#).
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CellFamilies { get; init; } =
        CellFamilies ?? EmptyFamilies;
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CountFamilies { get; init; } =
        CountFamilies ?? EmptyFamilies;
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NeedFamilies { get; init; } =
        NeedFamilies ?? EmptyFamilies;
    public IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>>> DistLocations { get; init; } =
        DistLocations ?? EmptyLocations;
    public IReadOnlyList<MirrorLog> Logs { get; init; } = Logs ?? Array.Empty<MirrorLog>();
    public IReadOnlyList<IReadOnlyList<int>> C1Runs { get; init; } = C1Runs ?? Array.Empty<IReadOnlyList<int>>();
    public IReadOnlyList<string> ExtWishCells { get; init; } = ExtWishCells ?? Array.Empty<string>();

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyFamilies =
        new Dictionary<string, IReadOnlyList<string>>();
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyList<int>>> EmptyLocations =
        new Dictionary<string, IReadOnlyList<IReadOnlyList<int>>>();
}

/// <summary>Faithful port of Kotlin's <c>UnifiedViolationChecker</c> object.</summary>
public static class UnifiedViolationChecker
{
    // [3.395.0/高速化 移植元] mark 系の重み優先比較のための事前表。VioClass を先に確定させてから
    // ClassWeight を導出する（Kotlin の `by lazy` は宣言順ではなく初回アクセス順で安全だったが、
    // C# の静的フィールド初期化は宣言順で確定的に走るため lazy にする必要が無い）。
    private static readonly Dictionary<string, string> VioClass = new()
    {
        ["c1"] = "vio-c1", ["c2"] = "vio-c2", ["c3"] = "vio-c3", ["c3n"] = "vio-c3n", ["c3w"] = "vio-c3w",
        ["c3m"] = "vio-c3m", ["c3mn"] = "vio-c3mn", ["c41"] = "vio-c41", ["c42"] = "vio-c42",
        ["c41s"] = "vio-c41s", ["c42s"] = "vio-c42s",
        ["covU"] = "vio-covU", ["covO"] = "vio-covO", ["pref"] = "vio-pref",
        ["low"] = "vio-low", ["high"] = "vio-high", ["groupViol"] = "vio-groupViol",
        ["aptLow"] = "vio-aptLow", ["aptHigh"] = "vio-aptHigh",
        ["extWish"] = "vio-extWish", ["gap"] = "vio-gap", ["freeDay"] = "vio-freeDay", ["allHands"] = "vio-allHands",
    };

    private static readonly IReadOnlyDictionary<string, double> ClassWeight =
        VioClass.ToDictionary(kv => kv.Value, kv => MirrorKeys.WeightOf(kv.Key));

    /// <summary>
    /// [3.287.0 keep-best統一 移植元] 全 keep-best 比較器の単一ソース。順序は
    /// hard → weightedScore → total。比較を足すときは写さずこれを使う。
    /// </summary>
    public static readonly IComparer<ViolationReport> ReportComparer = Comparer<ViolationReport>.Create((a, b) =>
        CompareReportKeys(a.Hard, a.WeightedScore, a.Total, b.Hard, b.WeightedScore, b.Total));

    /// <summary>[ReportComparer] の中身（必須→重み→合計）。報告を持たず数だけを覚えている側（置き換え前の勤務表）も同じ順で比べる。</summary>
    public static int CompareReportKeys(long aHard, double aWeighted, int aTotal, long bHard, double bWeighted, int bTotal)
    {
        if (aHard != bHard) return aHard.CompareTo(bHard);
        if (aWeighted != bWeighted) return aWeighted.CompareTo(bWeighted);
        return aTotal.CompareTo(bTotal);
    }

    public static bool BetterReport(ViolationReport a, ViolationReport b) => ReportComparer.Compare(a, b) < 0;

    /// <summary>[3.573.0, Kotlin原本] BetterReportはHARDの合計件数を先頭に見るため、ある HARD 族（例: covU）
    /// を減らす代わりに別の HARD 族（例: c3n＝禁止連）を新規発生させても、合計が同じか減れば「改善」と
    /// 判定されうる。FixSuggester/FixApplyGate（利用者に見せる「1手」の提案・適用境界）だけに使う——
    /// 探索本体（SA/ALNS/Polish）の中間状態はこの限りではない（一時的な族間のトレードを許して大域探索
    /// するのは意図的な設計）。戻り値は最初に見つかった悪化族名（無ければ null）＝拒否理由の表示に使う。</summary>
    public static string? NewHardFamilyViolation(ViolationReport before, ViolationReport after) =>
        MirrorKeys.Hard.FirstOrDefault(fam => after.Breakdown.GetValueOrDefault(fam, 0) > before.Breakdown.GetValueOrDefault(fam, 0));

    public static ViolationReport Check(MagiState state, int[][]? schedule = null, bool quantitativeRangeEval = false)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var p = ScheduleUtil.CachedProblem(state, quantitativeRangeEval);
        var scratch = (t_checkScratch ??= new CheckScratch()).Fit(p);
        var s = scratch.Normalize(schedule ?? state.Schedule.ToIntArray2D(), p);

        // [3.395.0/高速化 移植元] 集計は添字加算の int[] で行い、最後に MirrorKeys.All の順で
        // Dictionary へ起こす（内容も順序も従来と同じ）。
        var bd = new int[MirrorKeys.All.Count];
        void Inc(string key, int amount = 1) => bd[MirrorKeys.Index[key]] += amount;

        // [判読性/レビュー指摘 移植元] 重なった全クラスを蓄積し、末尾で重み降順に整列する
        // （安定ソート＝同重みはマーク順維持 → 先頭は「最重1クラス」と常に一致）。
        //
        // [2026-09-02/監査是正 移植元] ここでの列挙順は表示の一覧順だけでなく、下流の貪欲修復パス
        // （Range/Apt/C3Run/C3n/C3mn）が候補を処理する順序＝keep-best が収束する具体的な局所最適にも
        // 効く（正しさそのもの＝hard/soft/breakdown/weightedScore には影響しない）。素の Dictionary は
        // 削除を一切しない使い方の下では現行 .NET 実装が挿入順を保つが、それは公開契約ではなく将来の
        // BCL 変更で静かに崩れうるため、契約として挿入順を保証する InsertionOrderDictionary で持つ。
        var cellFams = new InsertionOrderDictionary<string, IReadOnlyList<string>>();
        var countFams = new InsertionOrderDictionary<string, IReadOnlyList<string>>();
        var needFams = new InsertionOrderDictionary<string, IReadOnlyList<string>>();
        var canDo = p.CanDoHas;
        var c1Runs = new List<IReadOnlyList<int>>();

        void Mark(int i, int j, string family)
        {
            var cls = VioClass.TryGetValue(family, out var c) ? c : family;
            var key = PairKey(i, j);
            if (!cellFams.TryGetValue(key, out var fams0)) cellFams[key] = fams0 = new List<string>(2);
            var fams = (List<string>)fams0;
            if (!fams.Contains(cls)) fams.Add(cls);
        }

        void MarkNeed(int k, int j, string family)
        {
            var cls = VioClass.TryGetValue(family, out var c) ? c : family;
            var key = PairKey(k, j);
            if (!needFams.TryGetValue(key, out var fams0)) needFams[key] = fams0 = new List<string>(2);
            var fams = (List<string>)fams0;
            if (!fams.Contains(cls)) fams.Add(cls);
        }

        void MarkCount(int i, int k, string family)
        {
            var cls = VioClass.TryGetValue(family, out var c) ? c : family;
            var key = PairKey(i, k);
            if (!countFams.TryGetValue(key, out var fams0)) countFams[key] = fams0 = new List<string>(2);
            var fams = (List<string>)fams0;
            if (!fams.Contains(cls)) fams.Add(cls);
        }

        bool CellIs(int i, int j, int k) => i >= 0 && i < p.S && j >= 0 && j < p.T && s[i][j] == k;

        // ---- c1: window requirement --------------------------------------------------
        foreach (var c in p.Cons1)
        {
            for (int i = 0; i < p.S; i++)
            {
                if (!p.C1Applies(i, c.ShiftIdx)) continue;
                int j = 0;
                bool prevViol = false;
                int runStart = 0;
                // [3.412.0/P-04 と同型] c.Day1 が i に依存しない判定だが、Kotlin 原本の位置
                // （canDo ガードの後、i ループの内側）をそのまま保つ。
                if (c.Day1 > p.T) continue;
                var row = s[i];
                int z = 0;
                for (int l = 0; l < c.Day1; l++) if (row[l] == c.ShiftIdx) z++;
                // [3.395.0/高速化 移植元] 窓は1日ずつ滑るので「出た日を引き、入った日を足す」だけ
                // （O(T)）。数える値は再スキャンと同じ＝結果は不変。
                var acc = new C1Cost.Acc();
                while (j <= p.T - c.Day1)
                {
                    if (j > 0)
                    {
                        if (row[j - 1] == c.ShiftIdx) z--;
                        if (row[j + c.Day1 - 1] == c.ShiftIdx) z++;
                    }
                    bool viol = z < c.Day2;
                    acc.Add(c.Day2 - z);
                    if (viol)
                    {
                        if (!prevViol) { Mark(i, j, "c1"); runStart = j; }
                    }
                    else if (prevViol) c1Runs.Add(new[] { i, runStart, j - runStart, c.Day1 });
                    prevViol = viol;
                    j++;
                }
                if (prevViol) c1Runs.Add(new[] { i, runStart, j - runStart, c.Day1 });
                var cost = acc.End();
                if (cost > 0) Inc("c1", (int)cost);
            }
        }

        // ---- c2: per-staff total --------------------------------------------------------
        var counts = scratch.CountMatrix(s, p);
        foreach (var c in p.Cons2)
        {
            for (int i = 0; i < p.S; i++)
            {
                if (!p.CanDo(i, c.ShiftIdx)) continue;
                if (quantitativeRangeEval)
                {
                    var amt = Evaluator.C2Amount(counts[i][c.ShiftIdx], c.Count);
                    if (amt > 0) { Inc("c2", (int)amt); MarkCount(i, c.ShiftIdx, "c2"); }
                }
                else if (counts[i][c.ShiftIdx] < c.Count)
                {
                    Inc("c2");
                    MarkCount(i, c.ShiftIdx, "c2");
                }
            }
        }

        // ---- c41: group/day range --------------------------------------------------------
        // 日ごとの (グループ, シフト) 人数を 1 回だけ数え、c41/c42 の規則ごとの職員走査を表引きにする。
        var grpDay = p.Cons41.Count == 0 && p.Cons42.Count == 0 ? null : scratch.GroupDayCounts(s, p, p.Sgrp, p.G, skill: false);
        foreach (var c in p.Cons41)
        {
            for (int j = 0; j < p.T; j++)
            {
                int z = CheckScratch.GroupDay(grpDay!, p.G, c.GroupIdx, c.ShiftIdx, j, p);
                if (quantitativeRangeEval)
                {
                    var amt = Evaluator.RangeDistance(z, c.L, c.U);
                    if (amt > 0) { Inc("c41", (int)amt); MarkNeed(c.ShiftIdx, j, "c41"); }
                }
                else if (z < c.L || z > c.U)
                {
                    Inc("c41");
                    MarkNeed(c.ShiftIdx, j, "c41");
                }
            }
        }

        // ---- c42: group pair --------------------------------------------------------------
        // [3.395.0/高速化 移植元] 使い回しの int[] ＋件数（違反が出るのは稀＝大半は片側が空）。
        var pairL = new int[p.S];
        var pairR = new int[p.S];
        foreach (var c in p.Cons42)
        {
            for (int j = 0; j < p.T; j++)
            {
                // 片側が 0 人の日は組が無い（大半の日）＝職員を走査しない。
                if (CheckScratch.GroupDay(grpDay!, p.G, c.G1, c.S1, j, p) == 0 || CheckScratch.GroupDay(grpDay!, p.G, c.G2, c.S2, j, p) == 0) continue;
                int nL = 0, nR = 0;
                for (int i = 0; i < p.S; i++)
                {
                    if (p.Sgrp[i] == c.G1 && CellIs(i, j, c.S1)) pairL[nL++] = i;
                    if (p.Sgrp[i] == c.G2 && CellIs(i, j, c.S2)) pairR[nR++] = i;
                }
                if (nL == 0 || nR == 0) continue;
                // [3.318.0 移植元] 自己ペア／同一集合の順序重複を数えない。
                bool sameSet = c.G1 == c.G2 && c.S1 == c.S2;
                for (int a = 0; a < nL; a++)
                {
                    for (int b = 0; b < nR; b++)
                    {
                        int i = pairL[a];
                        int i2 = pairR[b];
                        if (i == i2) continue;
                        if (sameSet && i2 < i) continue;
                        Inc("c42");
                        Mark(i, j, "c42");
                        Mark(i2, j, "c42");
                    }
                }
            }
        }

        // ---- c41s / c42s: skill-group variants ---------------------------------------------
        int nSkill = SkillGroupSpan(p);
        var skDay = nSkill == 0 ? null : scratch.GroupDayCounts(s, p, p.Ssk, nSkill, skill: true);
        foreach (var c in p.Cons41s)
        {
            for (int j = 0; j < p.T; j++)
            {
                int z = CheckScratch.GroupDay(skDay!, nSkill, c.GroupIdx, c.ShiftIdx, j, p);
                if (quantitativeRangeEval)
                {
                    var amt = Evaluator.RangeDistance(z, c.L, c.U);
                    if (amt > 0) { Inc("c41s", (int)amt); MarkNeed(c.ShiftIdx, j, "c41s"); }
                }
                else if (z < c.L || z > c.U) { Inc("c41s"); MarkNeed(c.ShiftIdx, j, "c41s"); }
            }
        }
        foreach (var c in p.Cons42s)
        {
            for (int j = 0; j < p.T; j++)
            {
                if (CheckScratch.GroupDay(skDay!, nSkill, c.G1, c.S1, j, p) == 0 || CheckScratch.GroupDay(skDay!, nSkill, c.G2, c.S2, j, p) == 0) continue;
                int nL = 0, nR = 0;
                for (int i = 0; i < p.S; i++)
                {
                    if (p.Ssk[i] == c.G1 && CellIs(i, j, c.S1)) pairL[nL++] = i;
                    if (p.Ssk[i] == c.G2 && CellIs(i, j, c.S2)) pairR[nR++] = i;
                }
                if (nL == 0 || nR == 0) continue;
                bool sameSet = c.G1 == c.G2 && c.S1 == c.S2;
                for (int a = 0; a < nL; a++)
                {
                    for (int b = 0; b < nR; b++)
                    {
                        int i = pairL[a];
                        int i2 = pairR[b];
                        if (i == i2) continue;
                        if (sameSet && i2 < i) continue;
                        Inc("c42s"); Mark(i, j, "c42s"); Mark(i2, j, "c42s");
                    }
                }
            }
        }

        // ---- c3 family (want / forbidden, x2 pattern variants) -----------------------------
        // Kotlin の `{ key, amt -> inc(key, amt) }` と同様に、Inc の既定引数(amount=1)は delegate
        // 変換では引き継がれない（C# の仕様上）ため、両引数を明示するラッパを渡す。Mark は既定引数を
        // 持たないので直接 delegate へ変換できる（Kotlin の `::mark` と同じ理由）。
        // 並びの窓の照合に使う職員×シフトの勤務日ビット（4 族で共有、T≤64 で盤面が揃っているときだけ）。
        var c3Masks = !ForceScalarC3 && (p.Cons3n.Count > 0 || p.Cons3mn.Count > 0 || p.Cons3.Count > 0 || p.Cons3m.Count > 0)
            && C3nBitScan.Usable(p) && s.Length >= p.S && Enumerable.Range(0, p.S).All(r => s[r].Length >= p.T) ? C3RowMasks(p, s) : null;
        CheckC3Family(p, s, c3Masks, p.Cons3, "c3", forbidden: false, (key, amt) => Inc(key, amt), Mark);
        CheckC3Family(p, s, c3Masks, p.Cons3n, "c3n", forbidden: true, (key, amt) => Inc(key, amt), Mark);
        CheckC3Family(p, s, c3Masks, p.Cons3m, "c3m", forbidden: false, (key, amt) => Inc(key, amt), Mark);
        CheckC3Family(p, s, c3Masks, p.Cons3mn, "c3mn", forbidden: true, (key, amt) => Inc(key, amt), Mark);

        // ---- c3w: 希望の前日に禁止（HARD, 3.542.0） ------------------------------------------
        // 前日側のセル（動かせる側）を違反箇所にする。静的表 Problem.C3wBan を引くだけ。
        if (p.C3wBan != null)
        {
            for (int i = 0; i < p.S; i++)
                for (int j = 0; j < p.T; j++)
                    if (p.C3wBanned(i, j, s[i][j])) { Inc("c3w"); Mark(i, j, "c3w"); }
        }
        // ---- extWish: 拡張希望の違反（HARD, 3.653.0）。静的な禁止表でセル単位に数える＝ExtWishCells と同じ集合。
        if (p.HasExtBan)
        {
            for (int i = 0; i < p.S; i++)
                for (int j = 0; j < p.T; j++)
                    if (p.ExtWishBanned(i, j, s[i][j])) { Inc("extWish"); Mark(i, j, "extWish"); }
        }
        // ---- gap: シフトの間隔（SOFT, 3.727.109）。近すぎるかたまりの最初の日を違反箇所にする。
        foreach (var c in p.ConsGap)
        {
            for (int i = 0; i < p.S; i++)
            {
                if (!p.C1Applies(i, c.ShiftIdx)) continue;
                int d = GapRule.Deficit(s[i], c.ShiftIdx, c.Days);
                if (d <= 0) continue;
                Inc("gap", d);
                int ii = i;
                GapRule.ViolatingStarts(s[i], c.ShiftIdx, c.Days, j => Mark(ii, j, "gap"));
            }
        }
        // ---- freeDay: 指定シフト以外の日（SOFT, 3.727.146）。足りない期間の、指定シフトの日を違反箇所にする。
        foreach (var c in p.ConsFreeDay)
        {
            foreach (var i in p.GroupMembers[c.GroupIdx])
            {
                int d = FreeDayRule.Deficit(s[i], c);
                if (d <= 0) continue;
                Inc("freeDay", d);
                int ii = i;
                FreeDayRule.ViolatingCells(s[i], c, j => Mark(ii, j, "freeDay"));
            }
        }
        // ---- allHands: 全員がそろう日（SOFT, 3.727.156）。足りない期間の、いちばんそろいに近い日の出勤していない人を違反箇所にする。
        foreach (var c in p.ConsAllHands)
        {
            var m = p.GroupMembers[c.GroupIdx];
            int d = AllHandsRule.Deficit(s, m, c);
            if (d <= 0) continue;
            Inc("allHands", d);
            AllHandsRule.ViolatingCells(s, m, c, (i, j) => Mark(i, j, "allHands"));
        }

        // ---- pref: wished cell not honored ---------------------------------------------------
        for (int i = 0; i < p.S; i++)
        {
            for (int j = 0; j < p.T; j++)
            {
                int w = p.Wish[i][j];
                // [監査#11② 移植元] 実現可能な希望の未充足のみ HARD(pref) 計上・着色。
                if (w >= 0 && w < p.K && canDo[i][w] && s[i][j] != w)
                {
                    Inc("pref");
                    Mark(i, j, "pref");
                }
            }
        }

        // ---- range (low/high) + apt --------------------------------------------------------
        for (int i = 0; i < p.S; i++)
        {
            for (int k = 0; k < p.K; k++)
            {
                int lo = p.RangeLo[i][k];
                int hi = p.RangeHi[i][k];
                int n = counts[i][k];
                if (lo != int.MinValue && lo != 0 && canDo[i][k] && n < lo)
                {
                    Inc("low", lo - n);
                    MarkCount(i, k, "low");
                }
                if (hi != int.MaxValue && n > hi)
                {
                    Inc("high", n - hi);
                    MarkCount(i, k, "high");
                }
                // [統一apt 移植元] 適切回数(群単位の双方向目標)。SOFT・L1偏差|n-t|。
                int t = p.Apt[i][k];
                if (t >= 0 && n != t)
                {
                    Inc("apt", Math.Abs(n - t));
                    MarkCount(i, k, n > t ? "aptHigh" : "aptLow");
                }
            }
        }

        // ---- fair: within-group equalization --------------------------------------------------
        // [統一fair/3.538.0] グループ内公平化: 群×担当ONシフトごと、Problem.FairDevOfBucket（達成率モード、
        // 全員に基準が無ければ従来の生回数round(平均)方式）からのL1偏差和。SOFT。最適化器(Evaluator/Delta)と同一指標。
        var fairLocs = new List<List<int>>();
        for (int g = 0; g < p.G; g++)
        {
            var mem = p.GroupMembers[g];
            if (mem.Length < 2) continue;
            foreach (var k in p.Bucket[g])
            {
                var res = p.FairDevOfBucket(g, k, x => counts[x][k]);
                foreach (var (x, dx) in res.PerMember) fairLocs.Add(new List<int> { x, k, dx });
                if (res.Total > 0) Inc("fair", res.Total);
            }
        }

        // ---- weekly: 7-day-cycle shift equalization ---------------------------------------------
        var weeklyLocs = new List<List<int>>();
        var wd = scratch.Wd;
        for (int i = 0; i < p.S; i++)
        {
            foreach (var w in wd) Array.Clear(w);
            for (int j = 0; j < p.T; j++)
            {
                int k = s[i][j];
                if (k >= 0 && k < p.K) wd[k][(p.Dow0 + j) % 7]++;
            }
            for (int k = 0; k < p.K; k++)
            {
                int d = ScheduleUtil.WeeklyDevOfBucket(wd[k]);
                if (d > 0) { Inc("weekly", d); weeklyLocs.Add(new List<int> { i, k, d }); }
            }
        }
        var distLocations = new Dictionary<string, IReadOnlyList<IReadOnlyList<int>>>
        {
            ["weekly"] = weeklyLocs.OrderByDescending(x => x[2]).ToList(),
            ["fair"] = fairLocs.OrderByDescending(x => x[2]).ToList(),
        };

        // ---- covU / covO --------------------------------------------------------------------
        var cov = scratch.Coverage(s, p);
        for (int j = 0; j < p.T; j++)
        {
            for (int k = 0; k < p.K; k++)
            {
                int got = cov[j][k];
                int u = p.CovUCell(k, j, got);
                if (u > 0) { Inc("covU", u); MarkNeed(k, j, "covU"); }
                int o = p.CovOCell(k, j, got);
                if (o > 0) { Inc("covO", o); MarkNeed(k, j, "covO"); }
            }
        }

        // ---- groupViol: assigned to a shift the staff cannot take -----------------------------
        for (int i = 0; i < p.S; i++)
        {
            for (int j = 0; j < p.T; j++)
            {
                int k = s[i][j];
                if (k >= 0 && k < p.K && !canDo[i][k])
                {
                    Inc("groupViol");
                    Mark(i, j, "groupViol");
                }
            }
        }

        // ---- aggregate ------------------------------------------------------------------------
        var breakdown = new Dictionary<string, int>();
        for (int bi = 0; bi < MirrorKeys.All.Count; bi++) breakdown[MirrorKeys.All[bi]] = bd[bi];

        int total = 0;
        foreach (var v in breakdown.Values) total += v;
        int hard = 0;
        foreach (var key0 in MirrorKeys.Hard) hard += breakdown.TryGetValue(key0, out var hv) ? hv : 0;
        int soft = total - hard;
        long elapsedMs = (long)(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);

        string level = total == 0 ? "I" : "W";

        var cellFamilies = BuildFamilyMaps(cellFams, out var violations);
        var countFamilies = BuildFamilyMaps(countFams, out var countViolations);
        var needFamilies = BuildFamilyMaps(needFams, out var needViolations);

        return new ViolationReport(
            Violations: violations,
            NeedViolations: needViolations,
            CountViolations: countViolations,
            Breakdown: breakdown,
            Total: total,
            Hard: hard,
            Soft: soft,
            WeightedScore: WeightedScore(breakdown))
        {
            CellFamilies = cellFamilies,
            CountFamilies = countFamilies,
            NeedFamilies = needFamilies,
            DistLocations = distLocations,
            C1Runs = c1Runs,
            ExtWishCells = ExtWishRules.Violations(p.ExtBan, s, p.K),
            Logs = new CheckLog(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), level, bd, total, hard, soft, elapsedMs),
        };
    }

    /// <summary>check のログ 1 行。研磨の候補評価では読まれないので文面は初回の読み取りで作る（時刻・中身は即時と同じ）。
    /// <c>bd</c> は Check の局所配列＝返した後に書き換わらない。</summary>
    private sealed class CheckLog : IReadOnlyList<MirrorLog>
    {
        private readonly long _ts, _elapsedMs;
        private readonly string _level;
        private readonly int[] _bd;
        private readonly int _total, _hard, _soft;
        private MirrorLog? _log;

        public CheckLog(long ts, string level, int[] bd, int total, int hard, int soft, long elapsedMs)
        {
            _ts = ts; _level = level; _bd = bd; _total = total; _hard = hard; _soft = soft; _elapsedMs = elapsedMs;
        }

        private MirrorLog Log => LazyInitializer.EnsureInitialized(ref _log,
            () => new MirrorLog("UnifiedCheck", $"{Message()} ({_elapsedMs}ms)", iter: 0, level: _level, ts: _ts));
        public int Count => 1;
        public MirrorLog this[int index] => index == 0 ? Log : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<MirrorLog> GetEnumerator() { yield return Log; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private string Message()
        {
            if (_total == 0) return "違反なし";
            int N(string key) => _bd[MirrorKeys.Index[key]];
            var hardStr = string.Join(" ", MirrorKeys.Hard.Select(k => $"{k}={N(k)}"));
            var softStr = string.Join(" ", MirrorKeys.Soft.Where(k => N(k) > 0).Select(k => $"{k}={N(k)}"));
            return $"合計={_total} | HARD={_hard} [{hardStr}]" + (_soft > 0 ? $" | SOFT={_soft} [{softStr}]" : "");
        }
    }

    /// <summary>c41s/c42s の規則が指すスキルグループの添字の上限+1（規則が無ければ 0）。これ以外の所属の職員はどの規則にも数えられない。</summary>
    private static int SkillGroupSpan(Problem p)
    {
        int n = 0;
        foreach (var c in p.Cons41s) n = Math.Max(n, c.GroupIdx + 1);
        foreach (var c in p.Cons42s) n = Math.Max(n, Math.Max(c.G1, c.G2) + 1);
        return n;
    }

    /// <summary>
    /// [Set化 移植元] 重なった全クラスを重み降順に整列した族マップと、その先頭（最重1クラス）だけの
    /// 単一クラスマップを同時に作る。両方が同じ元データから同時に生成されるため、
    /// 「先頭は単一クラスマップの値と常に一致する」不変条件が構造的に保たれる。
    /// [2026-09-02/監査是正 移植元] 戻り値の2マップも <see cref="InsertionOrderDictionary{TKey,TValue}"/>
    /// で持つ（<c>fams</c> の挿入順＝下流修復パスの処理順をここでも保つ理由は呼出元コメント参照）。
    /// </summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildFamilyMaps(
        InsertionOrderDictionary<string, IReadOnlyList<string>> fams, out IReadOnlyDictionary<string, string> singleFamily)
    {
        var single = new InsertionOrderDictionary<string, string>();
        foreach (var ck in fams.Keys)
        {
            var cv = fams[ck];
            //   1 件の列も読み取り専用で包み直す＝蓄積用の可変 List を外へ出さない（型の契約、出力は同じ）。
            var sorted = cv.Count <= 1 ? (IReadOnlyList<string>)Array.AsReadOnly(new[] { cv[0] }) : cv.OrderByDescending(x => ClassWeight.TryGetValue(x, out var w) ? w : 0.0).ToList();
            fams[ck] = sorted;
            single[ck] = sorted[0];
        }
        singleFamily = single;
        return fams;
    }

    /// <summary>Check() 内だけで使う作業配列（戻り値へ出ない）。1 スレッド 1 組を寸法が合う限り使い回す。</summary>
    private sealed class CheckScratch
    {
        private int[][] _s = Array.Empty<int[]>(), _counts = Array.Empty<int[]>(), _cov = Array.Empty<int[]>();
        public int[][] Wd = Array.Empty<int[]>();

        private static int[][] Fit(int[][] a, int rows, int cols)
        {
            if (a.Length == rows && (rows == 0 || a[0].Length == cols)) return a;
            var r = new int[rows][];
            for (int x = 0; x < rows; x++) r[x] = new int[cols];
            return r;
        }

        public CheckScratch Fit(Problem p)
        {
            _s = Fit(_s, p.S, p.T); _counts = Fit(_counts, p.S, p.K); _cov = Fit(_cov, p.T, p.K); Wd = Fit(Wd, p.K, 7);
            return this;
        }

        /// <summary><see cref="ScheduleUtil.NormalizeSchedule"/> と同じ値を書く。</summary>
        public int[][] Normalize(int[][] schedule, Problem p)
        {
            for (int i = 0; i < p.S; i++)
            {
                var src = i < schedule.Length ? schedule[i] : null;
                var row = _s[i];
                for (int j = 0; j < p.T; j++)
                {
                    int k = (src is not null && j < src.Length) ? src[j] : -1;
                    row[j] = (k >= 0 && k < p.K) ? k : -1;
                }
            }
            return _s;
        }

        /// <summary><see cref="ScheduleUtil.CountMatrix"/> と同じ値を書く。</summary>
        public int[][] CountMatrix(int[][] sc, Problem p)
        {
            foreach (var r in _counts) Array.Clear(r);
            for (int i = 0; i < p.S; i++)
                for (int j = 0; j < p.T; j++) { int k = sc[i][j]; if (k >= 0 && k < p.K) _counts[i][k]++; }
            return _counts;
        }

        /// <summary><see cref="ScheduleUtil.Coverage"/> と同じ値を書く。</summary>
        public int[][] Coverage(int[][] sc, Problem p)
        {
            foreach (var r in _cov) Array.Clear(r);
            for (int i = 0; i < p.S; i++)
                for (int j = 0; j < p.T; j++) { int k = sc[i][j]; if (k >= 0 && k < p.K) _cov[j][k]++; }
            return _cov;
        }

        private int[] _grpTab = Array.Empty<int>(), _skTab = Array.Empty<int>();

        /// <summary>日 j に所属 <c>grp</c> が g でシフト k の人数を <c>[(g*K+k)*T+j]</c> へ数えた表。範囲外の所属は数えない。</summary>
        public int[] GroupDayCounts(int[][] sc, Problem p, int[] grp, int nG, bool skill)
        {
            int n = nG * p.K * p.T;
            var tab = skill ? _skTab : _grpTab;
            if (tab.Length < n) { tab = new int[n]; if (skill) _skTab = tab; else _grpTab = tab; }
            else Array.Clear(tab, 0, n);
            for (int i = 0; i < p.S; i++)
            {
                int g = grp[i];
                if (g < 0 || g >= nG) continue;
                var row = sc[i]; int bse = g * p.K;
                for (int j = 0; j < p.T; j++) { int k = row[j]; if (k >= 0) tab[(bse + k) * p.T + j]++; }
            }
            return tab;
        }

        /// <summary><see cref="GroupDayCounts"/> の表引き。範囲外のグループ・シフトは 0 人（<c>CellIs</c> と同じ）。</summary>
        public static int GroupDay(int[] tab, int nG, int g, int k, int j, Problem p) =>
            g < 0 || g >= nG || k < 0 || k >= p.K ? 0 : tab[(g * p.K + k) * p.T + j];
    }

    [ThreadStatic] private static CheckScratch? t_checkScratch;

    private const int PairKeyN = 64;
    private static readonly string[] PairKeys = BuildPairKeys();
    private static string[] BuildPairKeys()
    {
        var a = new string[PairKeyN * PairKeyN];
        for (int x = 0; x < a.Length; x++) a[x] = $"{x / PairKeyN},{x % PairKeyN}";
        return a;
    }

    /// <summary>違反マップのキー "a,b"。業務上限（30 名・31 日）の範囲は作り置きを返す。</summary>
    internal static string PairKey(int a, int b) =>
        a >= 0 && a < PairKeyN && b >= 0 && b < PairKeyN ? PairKeys[a * PairKeyN + b] : $"{a},{b}";

    /// <summary>職員 i・シフト k の勤務日ビットを [i * K + k] に並べた 1 本の配列（範囲外のセルはどこにも立てない）。</summary>
    private static long[] C3RowMasks(Problem p, int[][] s)
    {
        var outMasks = new long[p.S * p.K];
        for (int i = 0; i < p.S; i++)
        {
            var row = s[i]; int bas = i * p.K;
            for (int j = 0; j < p.T; j++) { int k = row[j]; if (k >= 0 && k < p.K) outMasks[bas + k] |= 1L << j; }
        }
        return outMasks;
    }

    /// <summary>テスト専用: 並びの窓の照合をスカラーの走査に固定する（ビット経路との一致の検査に使う）。</summary>
    internal static volatile bool ForceScalarC3;

    private static void CheckC3Family(
        Problem p, int[][] schedule, long[]? masks, IReadOnlyList<C3> list, string key, bool forbidden,
        Action<string, int> inc, Action<int, int, string> mark)
    {
        foreach (var c in list)
        {
            var seq = c.Seq;
            int d = seq.Length;
            if (d == 0 || d > p.T) continue;
            // [統一: Evaluator の HF507 と一致 移植元] 非forbidden の単一シフト連は run-deficit で評価する。
            if (!forbidden && C3Run.IsSingleShiftSeq(seq))
            {
                int first = seq[0];
                for (int i = 0; i < p.S; i++)
                {
                    var row = schedule[i];
                    int t = row.Length;
                    int runStart = -1;
                    int r = 0;
                    int j = 0;
                    while (j <= t)
                    {
                        bool on = j < t && row[j] == first;
                        if (on)
                        {
                            if (r == 0) runStart = j;
                            r++;
                        }
                        else if (r > 0)
                        {
                            int deficit = d - r;
                            if (deficit > 0)
                            {
                                inc(key, deficit);
                                mark(i, runStart, key);
                            }
                            r = 0; runStart = -1;
                        }
                        j++;
                    }
                }
                continue;
            }
            // 窓の照合は職員×シフトの勤務日ビットの AND と popcount で（T≤64・シフトが範囲内のとき）。窓の開始日の昇順に
            //   inc/mark を呼ぶので、数も印の順もスカラーの走査と同じ。`C3FamilyBitTest` が両者の一致を固定する。
            if (masks is not null && list.All(r => r.Seq.All(x => x >= 0 && x < p.K)))
            {
                int kk = p.K;
                int n = p.T - d + 1;
                long starts = n >= 64 ? -1L : (1L << n) - 1;
                var covers = forbidden ? Array.Empty<int>() : C3Run.CoverRules(list, seq);
                for (int i = 0; i < p.S; i++)
                {
                    int bas = i * kk;
                    long fires = masks[bas + seq[0]] & starts;
                    if (forbidden) { for (int l = 1; l < d; l++) fires &= masks[bas + seq[l]] >>> l; }
                    else foreach (int e in covers)
                    {
                        var q = list[e].Seq;
                        long full = -1L;
                        for (int l = 0; l < q.Length; l++) full &= masks[bas + q[l]] >>> l;
                        fires &= ~C3Run.CoverMask(full, q.Length);
                    }
                    while (fires != 0L)
                    {
                        int j = System.Numerics.BitOperations.TrailingZeroCount(fires);
                        fires &= fires - 1;
                        inc(key, 1);
                        if (forbidden) { for (int l = 0; l < d; l++) mark(i, j + l, key); }
                        else mark(i, j, key);
                    }
                }
                continue;
            }
            for (int i = 0; i < p.S; i++)
            {
                int j = 0;
                while (j <= p.T - d)
                {
                    if (schedule[i][j] == seq[0])
                    {
                        int z = 0;
                        for (int l = 1; l < d; l++) if (schedule[i][j + l] == seq[l]) z++;
                        bool fire = forbidden ? (z == d - 1) : C3Run.WantFires(schedule[i], j, seq, list);
                        if (fire)
                        {
                            inc(key, 1);
                            if (forbidden) { for (int l = 0; l < d; l++) mark(i, j + l, key); }
                            else mark(i, j, key);
                        }
                    }
                    j++;
                }
            }
        }
    }

    /// <summary><see cref="Check"/> の breakdown から total/hard/soft/weightedScore だけを同じ式で起こす（場所マップ・ログは空）。</summary>
    internal static ViolationReport SummaryReport(IReadOnlyDictionary<string, int> breakdown)
    {
        int total = 0;
        foreach (var v in breakdown.Values) total += v;
        int hard = 0;
        foreach (var key0 in MirrorKeys.Hard) hard += breakdown.TryGetValue(key0, out var hv) ? hv : 0;
        var empty = new Dictionary<string, string>();
        return new ViolationReport(
            Violations: empty, NeedViolations: empty, CountViolations: empty,
            Breakdown: breakdown, Total: total, Hard: hard, Soft: total - hard,
            WeightedScore: WeightedScore(breakdown));
    }

    private static double WeightedScore(IReadOnlyDictionary<string, int> b)
    {
        // [N2/⛏11 移植元] 重みは MirrorKeys.Weights を単一の真実として参照。列挙順を保持しているため
        // 加算順は Kotlin と同一＝Double 結果は不変。
        double outVal = 0.0;
        // 採点の重みは方式で切り替わる（ObjectiveWeights）。表示の優先は MirrorKeys.Weights のまま。
        foreach (var (key, weight) in ObjectiveWeights.Table())
            outVal += (b.TryGetValue(key, out var v) ? v : 0) * weight;
        return outVal;
    }
}

/// <summary>
/// Faithful port of Kotlin's <c>ScheduleRunResult</c> data class (also declared in
/// <c>MirrorCore.kt</c>). Shared return type of the schedule generators
/// (<see cref="SmartInitialScheduler"/>, <see cref="GreedyMirrorScheduler"/>, phase 4) and later
/// (phase 7) of <c>ScheduleCsvBridge</c>'s CSV import path — hence the 4 CSV-only fields below
/// are ported now (with their Kotlin default values) even though nothing populates them until
/// phase 7, so this record's shape does not need to change again when that phase wires them up.
/// </summary>
public sealed record ScheduleRunResult(
    int[][] Schedule,
    ViolationReport Report,
    /// <summary>CSV取込で氏名が一致したスタッフ行数。最適化系の結果では未使用(-1)。</summary>
    int Matched = -1,
    /// <summary>CSV取込でシフト一覧に無い記号だったセルの数。</summary>
    int UnknownCells = 0,
    /// <summary>その未知記号（多い順・上位）。</summary>
    IReadOnlyList<string>? UnknownSymbols = null,
    /// <summary>引用符が閉じないまま入力が終わった（開いた引用符以降が1セルへ吸い込まれ、残りの行が丸ごと消えた）。旗は <c>CsvPartialImport.Judge</c> が読み、読めた範囲だけ取り込むかの確認（職員の行が無ければ断り）へ振り分ける。</summary>
    bool UnclosedQuote = false,
    /// <summary>同じ名前の職員が複数いるため取り込まなかった CSV の氏名（CSV の表記のまま）。</summary>
    IReadOnlyList<string>? AmbiguousNames = null,
    /// <summary>1人に解決する氏名の行が CSV に2行以上あった職員（後の行が前の行を上書きした）。</summary>
    IReadOnlyList<string>? DuplicateRowNames = null,
    /// <summary>ヘッダが実日付形式（M/D(曜)）のとき、今の期間の同じ列の日付と食い違う列の数。</summary>
    int HeaderDateMismatches = 0,
    /// <summary>CSV にいて今のデータにいない職員（CSV の表記のまま）。この人の行は取り込まない。</summary>
    IReadOnlyList<string>? UnlistedNames = null,
    /// <summary>途中の空行で読み終えたとき、その行（1 始まり）。その後ろにだけ行があった職員の数は StaffAfterBlank。どちらも無ければ 0。</summary>
    int BlankRow = 0,
    int StaffAfterBlank = 0,
    /// <summary>期間の最後の日より後ろの列にあった勤務のセル数（取り込まない）。</summary>
    int CellsBeyondPeriod = 0)
{
    public IReadOnlyList<string> UnknownSymbols { get; init; } = UnknownSymbols ?? Array.Empty<string>();
    public IReadOnlyList<string> AmbiguousNames { get; init; } = AmbiguousNames ?? Array.Empty<string>();
    public IReadOnlyList<string> DuplicateRowNames { get; init; } = DuplicateRowNames ?? Array.Empty<string>();
    public IReadOnlyList<string> UnlistedNames { get; init; } = UnlistedNames ?? Array.Empty<string>();
}

// LightOptimizeResult (also declared in MirrorCore.kt) is deferred to phase 5 (SA optimizer
// results) — not needed by anything in phase 4's scope.
