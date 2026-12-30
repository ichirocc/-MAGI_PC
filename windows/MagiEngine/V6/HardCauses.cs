using System.Diagnostics;
using Google.OrTools.Sat;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 必須違反の原因（C++ <c>magi_cpsat::HardExplainer</c>、Kotlin <c>HardCauses</c>）。どの核も「この中のどれか 1 件を緩めない限り、必須違反が少なくとも 1 件残る」の証明で、
/// 核どうしは互いに素＝核の数は必須の件数の下限（上限 0 の日に置かない前提。最終段 <see cref="DayCapHardRelief"/> がその日に置くと下回り得る）。
/// </summary>
public static class HardCauses
{
    public enum Kind { Wish, Pin, Need, ForbiddenSeq, Outside, DayCap }

    /// <summary>Staff・Day・Shift は無ければ -1。Need の Rule は必要人数、ForbiddenSeq の Rule は禁止の並びの行（Day は始まりの日）。</summary>
    public sealed record Cause(Kind Kind, int Staff, int Day, int Shift, int Rule);

    /// <summary>Minimal＝どの 1 件を外しても証明が成り立たなくなる（それ以上小さくできない）と確かめた核。</summary>
    public sealed record Core(IReadOnlyList<Cause> Causes, bool Minimal);

    /// <summary><paramref name="board"/> を入力の値として原因を探す。CP-SAT が使えない所では null。</summary>
    public static IReadOnlyList<Core>? Explain(Problem problem, int[][] board, int maxCores = 10, double totalSeconds = 20.0, Func<bool>? stop = null) =>
        CpsatBridge.Available ? new Explainer(problem, CpsatSolver.Flatten(board, problem.T)).Run(maxCores, 5.0, 2, totalSeconds, stop) : null;

    /// <summary>相談する希望の段: <paramref name="Wishes"/> を外すと必須違反は <paramref name="Hard"/> 件になる組み方がある（この件数の希望を外して届く最少と証明済み）。
    /// CapDays＝その組み方が「上限 0 の日」に置く (日, シフト) の数（最終段 <see cref="DayCapHardRelief"/> と同じ扱い）。</summary>
    public sealed record WishRung(int Hard, int CapDays, IReadOnlyList<Cause> Wishes);
    /// <summary>Rungs は必須が減る段だけ（先頭は希望を外さないときの最少）。Complete＝最後の段より減らないことも証明した。</summary>
    public sealed record WishLadder(IReadOnlyList<WishRung> Rungs, bool Complete);

    /// <summary>希望を何件外せば必須違反が何件まで減るか。<paramref name="board"/> に残る上限 0 のセルは外してから解く（最適化器はそこへ置かない）。
    /// CP-SAT が使えない所・1 段も証明できなかったときは null。</summary>
    public static WishLadder? FindWishLadder(MagiState state, int[][] board, double seconds = 15.0, Func<bool>? stop = null)
    {
        if (!CpsatBridge.Available) return null;
        var problem = ScheduleUtil.CachedProblem(state);
        var (input, _) = V6NativeOptimizer.ClearCappedCells(state, board);
        var ladder = new Explainer(problem, CpsatSolver.Flatten(input, problem.T), counting: true).Ladder(seconds, Math.Clamp(Environment.ProcessorCount, 1, 4), stop);
        return ladder.Rungs.Count == 0 ? null : ladder;
    }

    private sealed class Explainer
    {
        private readonly Problem _p;
        private readonly CpBuilder _cp = new();
        private readonly List<BVar> _lits = new();
        private readonly List<Cause> _desc = new();
        private readonly List<(int K, BVar V)>[] _vars;
        private readonly bool _counting;
        private readonly Lin _hard = new();   // counting のとき、必須違反（必要人数の不足・禁止の並び・希望の前日の禁止）の件数

        /// <param name="counting"><see cref="Ladder"/> 用（守れない件数を数える変数を足す。<see cref="Run"/> には要らないので既定は足さない）。</param>
        public Explainer(Problem p, int[] input, bool counting = false) { _p = p; _counting = counting; _vars = new List<(int, BVar)>[p.S * p.T]; Build(input); }

        /// <summary>外す希望を 0 件から 1 件ずつ増やし、必須の合計の最少が減る段を並べる。0 件になるか、全部外しても減らない所まで。
        /// 同じ合計なら、上限 0 の日に置く数が少ない → 1 人に重ならない組を選ぶ。必要人数は減らさない。</summary>
        public WishLadder Ladder(double totalSeconds, int workers, Func<bool>? stop)
        {
            var sw = Stopwatch.StartNew();
            double Left() => stop?.Invoke() == true ? 0 : totalSeconds - sw.Elapsed.TotalSeconds;
            var perStaff = new Dictionary<int, List<BVar>>();
            Lin dropped = new(), caps = new(), spread = new();
            for (var a = 0; a < _lits.Count; a++)
            {
                var d = _desc[a];
                if (d.Kind == Kind.Wish)
                {
                    if (!perStaff.TryGetValue(d.Staff, out var own)) perStaff[d.Staff] = own = new List<BVar>();
                    own.Add(_lits[a]); dropped.Add(Not(_lits[a]));
                }
                else if (d.Kind == Kind.DayCap) caps.Add(Not(_lits[a]));
                else if (d.Kind is Kind.Pin or Kind.Outside) _cp.Fix(_lits[a], true);
            }
            foreach (var own in perStaff.Values.Where(x => x.Count > 1))
            {
                var over = _cp.NewInt(0, own.Count - 1);
                var sum = new Lin(); foreach (var v in own) sum.Add(Not(v));
                _cp.Ge(over, sum - 1);
                spread.Add(over);
            }
            var nWish = perStaff.Values.Sum(x => x.Count);
            WishRung Read(CpSolverResponse r) => new((int)_hard.Eval(r.Solution), (int)caps.Eval(r.Solution),
                Enumerable.Range(0, _lits.Count).Where(a => _desc[a].Kind == Kind.Wish && r.Solution[_lits[a].Id] == 0).Select(a => _desc[a]).ToList());
            // 外す希望を limit 件まで（-1 は制限なし）にした必須の最少。証明できなければ null。
            WishRung? FewestHard(int limit)
            {
                if (Left() <= 0.05) return null;
                var m = _cp.Copy();
                if (limit >= 0) m.Le(dropped, limit);
                m.Minimize(_hard);
                var r = CpRun.Solve(m.Proto, new CpRun.Params(Left(), workers, 1), stop);
                return r.Status == CpSolverStatus.Optimal ? Read(r) : null;
            }
            // 必須の件数と外す数はそのままで、上限 0 の日に置く数 → 1 人への重なり を減らす。1 段 1 秒まで（最適でなくてもよい）。
            WishRung Tidy(WishRung rung)
            {
                if (Left() <= 0.05) return rung;
                var m = _cp.Copy();
                m.Le(dropped, rung.Wishes.Count);
                m.Le(_hard, rung.Hard);
                m.Minimize((nWish + 1) * caps + spread);
                var r = CpRun.Solve(m.Proto, new CpRun.Params(Math.Min(Left(), 1.0), workers, 1), stop);
                return CpRun.HasSolution(r) ? Read(r) : rung;
            }
            var rungs = new List<WishRung>();
            var last = FewestHard(-1);
            for (var n = 0; n <= nWish; n++)
            {
                if (FewestHard(n) is not { } rung) break;
                if (rungs.Count == 0 || rung.Hard < rungs[^1].Hard) rungs.Add(n > 0 ? Tidy(rung) : rung);
                if (last is not null && rung.Hard <= last.Hard) return new WishLadder(rungs, true);
            }
            return new WishLadder(rungs, false);
        }

        private static Lin Not(BVar v) => new Lin(1).Add(v, -1);

        public IReadOnlyList<Core> Run(int maxCores, double secondsPerSolve, int workers, double totalSeconds, Func<bool>? stop)
        {
            var cores = new List<Core>();
            var sw = Stopwatch.StartNew();
            double Left() => stop?.Invoke() == true ? 0 : totalSeconds - sw.Elapsed.TotalSeconds;
            // 仮定をすべて守ると成り立つか（true）・成り立たないか（false、core に矛盾の核）・時間内に分からないか（null）。
            bool? Check(IReadOnlyList<int> assume, List<int>? core)
            {
                if (Left() <= 0) return null;
                _cp.Proto.Assumptions.Clear();
                foreach (var a in assume) _cp.Proto.Assumptions.Add(_lits[a].Id);
                var r = CpRun.Solve(_cp.Proto, new CpRun.Params(Math.Min(secondsPerSolve, Left()), workers, 1), stop);
                if (CpRun.HasSolution(r)) return true;
                if (r.Status != CpSolverStatus.Infeasible) return null;
                if (core is not null)
                {
                    var used = r.SufficientAssumptionsForInfeasibility.ToHashSet();
                    core.AddRange(assume.Where(a => used.Contains(_lits[a].Id)));
                }
                return false;
            }
            var active = Enumerable.Range(0, _lits.Count).ToList();
            for (var round = 0; round < maxCores; round++)
            {
                var core = new List<int>();
                if (Check(active, core) != false || core.Count == 0) break;
                // 削って最小化: 1 件ずつ外して、まだ成り立たないなら外したままにする。時間切れで分からなかった件が残れば minimal=false。
                var minimal = true;
                for (var x = 0; x < core.Count;)
                {
                    var trial = core.Where((_, n) => n != x).ToList();
                    var v = trial.Count == 0 ? true : Check(trial, null);
                    if (v == false) { core = trial; continue; }
                    if (v is null) minimal = false;
                    x++;
                }
                cores.Add(new Core(core.Select(a => _desc[a]).ToList(), minimal));
                active = active.Except(core).ToList();
            }
            return cores;
        }

        private Lin X(int i, int j, int k)
        {
            foreach (var kv in _vars[i * _p.T + j]) if (kv.K == k) return kv.V;
            return new Lin();
        }

        private int AddLit(Kind kind, int i, int j, int k, int rule) { _lits.Add(_cp.NewBool()); _desc.Add(new Cause(kind, i, j, k, rule)); return _lits.Count - 1; }

        private void Build(int[] input)
        {
            int S = _p.S, T = _p.T, K = _p.K;
            var wishLit = new int[S * T]; Array.Fill(wishLit, -1);
            var outside = new int[S]; Array.Fill(outside, -1);
            var cap = new int[T * K]; Array.Fill(cap, -1);   // 日の上限 0（日×シフトごとに 1 つの仮定）
            var capPlaced = new Lin?[T * K];
            for (var i = 0; i < S; i++)
                for (var j = 0; j < T; j++)
                {
                    var c = i * T + j;
                    var dom = _p.Placeable[i].Where(k => !_p.ExtWishBanned(i, j, k)).ToList();
                    int w = _p.Wish[i][j], pin = _p.Pin[i][j], h = input[c];
                    foreach (var extra in new[] { w, pin, h }) if (extra >= 0 && extra < K && !dom.Contains(extra)) dom.Add(extra);
                    if (dom.Count == 0) dom.Add(_p.RestIdx ?? -1);
                    _vars[c] = dom.Select(k => (k, _cp.NewBool())).ToList();
                    _cp.ExactlyOne(_vars[c].Select(kv => kv.V));
                    foreach (var k in dom)
                    {
                        if (!_p.CanDo(i, k) || _p.ExtWishBanned(i, j, k))
                        {
                            if (outside[i] < 0) outside[i] = AddLit(Kind.Outside, i, -1, -1, -1);
                            _cp.Eq(X(i, j, k), 0, _lits[outside[i]].Id);
                        }
                        if (_p.DayCapBanned(i, j, k) && k != h)
                        {
                            if (cap[j * K + k] < 0) cap[j * K + k] = AddLit(Kind.DayCap, -1, j, k, 0);
                            _cp.Eq(X(i, j, k), 0, _lits[cap[j * K + k]].Id);
                            (capPlaced[j * K + k] ??= new Lin()).Add(X(i, j, k));
                        }
                    }
                    if (_p.WishFixed(i, j))
                    {
                        wishLit[c] = AddLit(Kind.Wish, i, j, w, -1);
                        _cp.Eq(X(i, j, w), 1, _lits[wishLit[c]].Id);
                        // 前日の禁止（c3w）に関わらない希望は、外して同じ勤務のままにしても得が無い＝「外す」を「違う勤務にする」と同じにして探す範囲を狭める。
                        if (_counting && _p.Cons3w.All(r => r.WishIdx != w)) _cp.Eq(X(i, j, w), _lits[wishLit[c]]);
                        // 希望だから置けていた値（個人の上限 0 など）は、希望を外したら置けない。
                        if (!_p.Placeable[i].Contains(w) && w != h && w != pin) _cp.Eq(X(i, j, w), 0, _lits[wishLit[c]].Not);
                    }
                    if (pin >= 0) _cp.Eq(X(i, j, pin), 1, _lits[AddLit(Kind.Pin, i, j, pin, -1)].Id);
                }
            // 上限 0 の日に誰も置かないなら「置いた」と数えない。
            if (_counting)
                for (var c = 0; c < cap.Length; c++) if (cap[c] >= 0) _cp.Ge(capPlaced[c]!, 1, _lits[cap[c]].Not);
            // 希望の前日に禁止（c3w）: 翌日の希望を守るなら前日に禁止のシフトを置かない。
            foreach (var r in _p.Cons3w)
                for (var i = 0; i < S; i++)
                    for (var j = 0; j + 1 < T; j++)
                    {
                        var a = wishLit[i * T + j + 1];
                        if (a < 0 || _p.Wish[i][j + 1] != r.WishIdx) continue;
                        if (_counting) _cp.Le(X(i, j, r.PrevIdx), Broken(1), _lits[a].Id);
                        else _cp.Eq(X(i, j, r.PrevIdx), 0, _lits[a].Id);
                    }
            // 禁止の並び（c3n）: 規則×始まりの日ごとに 1 つの仮定（規則ごと 1 つだと、最初の核が規則を使い切り、別の日の同じ規則の核が見つからない）。
            for (var e = 0; e < _p.Cons3n.Count; e++)
            {
                var seq = _p.Cons3n[e].Seq;
                if (seq.Length == 0) continue;
                for (var j = 0; j + seq.Length <= T; j++)
                {
                    var a = _counting ? -1 : AddLit(Kind.ForbiddenSeq, -1, j, -1, e);
                    for (var i = 0; i < S; i++)
                    {
                        var m = new Lin();
                        for (var l = 0; l < seq.Length; l++) m.Add(X(i, j + l, seq[l]));
                        if (_counting) _cp.Le(m, Broken(1) + (seq.Length - 1));
                        else _cp.Le(m, seq.Length - 1, _lits[a].Id);
                    }
                }
            }
            // 必要人数（covU）: 日×シフトごとの仮定。
            for (var k = 0; k < K; k++)
                for (var j = 0; j < T; j++)
                {
                    if (!CpsatModel.NeedRange(_p, k, j, out var lmin, out _) || lmin <= 0) continue;
                    var got = new Lin();
                    for (var i = 0; i < S; i++) got.Add(X(i, j, k));
                    if (_counting) _cp.Ge(got.Add(Broken(lmin)), lmin);
                    else _cp.Ge(got, lmin, _lits[AddLit(Kind.Need, -1, j, k, lmin)].Id);
                }
        }

        /// <summary>必須違反の件数へ足す変数（0〜<paramref name="max"/> 件）。</summary>
        private Lin Broken(int max) { Lin v = _cp.NewInt(0, max); _hard.Add(v); return v; }
    }
}
