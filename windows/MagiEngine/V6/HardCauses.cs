using System.Diagnostics;
using Google.OrTools.Sat;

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

    private sealed class Explainer
    {
        private readonly Problem _p;
        private readonly CpBuilder _cp = new();
        private readonly List<BVar> _lits = new();
        private readonly List<Cause> _desc = new();
        private readonly List<(int K, BVar V)>[] _vars;

        public Explainer(Problem p, int[] input) { _p = p; _vars = new List<(int, BVar)>[p.S * p.T]; Build(input); }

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
                        }
                    }
                    if (_p.WishFixed(i, j))
                    {
                        wishLit[c] = AddLit(Kind.Wish, i, j, w, -1);
                        _cp.Eq(X(i, j, w), 1, _lits[wishLit[c]].Id);
                    }
                    if (pin >= 0) _cp.Eq(X(i, j, pin), 1, _lits[AddLit(Kind.Pin, i, j, pin, -1)].Id);
                }
            // 希望の前日に禁止（c3w）: 翌日の希望を守るなら前日に禁止のシフトを置かない。
            foreach (var r in _p.Cons3w)
                for (var i = 0; i < S; i++)
                    for (var j = 0; j + 1 < T; j++)
                    {
                        var a = wishLit[i * T + j + 1];
                        if (a >= 0 && _p.Wish[i][j + 1] == r.WishIdx) _cp.Eq(X(i, j, r.PrevIdx), 0, _lits[a].Id);
                    }
            // 禁止の並び（c3n）: 規則×始まりの日ごとに 1 つの仮定（規則ごと 1 つだと、最初の核が規則を使い切り、別の日の同じ規則の核が見つからない）。
            for (var e = 0; e < _p.Cons3n.Count; e++)
            {
                var seq = _p.Cons3n[e].Seq;
                if (seq.Length == 0) continue;
                for (var j = 0; j + seq.Length <= T; j++)
                {
                    var a = AddLit(Kind.ForbiddenSeq, -1, j, -1, e);
                    for (var i = 0; i < S; i++)
                    {
                        var m = new Lin();
                        for (var l = 0; l < seq.Length; l++) m.Add(X(i, j + l, seq[l]));
                        _cp.Le(m, seq.Length - 1, _lits[a].Id);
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
                    _cp.Ge(got, lmin, _lits[AddLit(Kind.Need, -1, j, k, lmin)].Id);
                }
        }
    }
}
