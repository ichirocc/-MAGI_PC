using System.Globalization;
using Google.OrTools.Sat;

namespace MagiEngine.V6;

/// <summary>
/// CP-SAT の 1 次式。C++ <c>sat::LinearExpr</c> と同じく「変数が 1 つも無い＝定数」を <see cref="IsConst"/> で見分ける
/// （.NET の <c>Google.OrTools.Sat.LinearExpr</c> は中身を外へ出さないので、式は自前で持つ）。
/// </summary>
internal sealed class Lin
{
    public readonly List<(int V, long C)> Terms = new();
    public long Const;

    public Lin(long c = 0) { Const = c; }
    public static Lin Var(int v, long c = 1) { var e = new Lin(); e.Terms.Add((v, c)); return e; }
    public static implicit operator Lin(BVar b) => Var(b.Id);

    public bool IsConst(out long v) { v = Const; return Terms.Count == 0; }

    /// <summary>この式へ mul×e を足す（和を貯める式はこちらを使う＝写しを作らない）。</summary>
    public Lin Add(Lin e, long mul = 1)
    {
        if (mul == 0) return this;
        Const += mul * e.Const;
        foreach (var (v, c) in e.Terms) Terms.Add((v, c * mul));
        return this;
    }

    public static Lin operator +(Lin a, Lin b) => new Lin().Add(a).Add(b);
    public static Lin operator -(Lin a, Lin b) => new Lin().Add(a).Add(b, -1);
    public static Lin operator +(Lin a, long b) { var e = new Lin().Add(a); e.Const += b; return e; }
    public static Lin operator -(Lin a, long b) => a + -b;
    public static Lin operator *(long m, Lin a) => new Lin().Add(a, m);

    public long Eval(IList<long> solution)
    {
        var s = Const;
        foreach (var (v, c) in Terms) s += c * solution[v];
        return s;
    }
}

/// <summary>変数（0/1 または整数）。</summary>
internal readonly record struct BVar(int Id)
{
    /// <summary>否定のリテラル（CP-SAT の proto の決まり: −添字−1）。</summary>
    public int Not => -Id - 1;
    public static Lin operator *(long m, BVar v) => Lin.Var(v.Id, m);
}

/// <summary>C++ <c>sat::CpModelBuilder</c> のうち、モデルの組み立てに使う操作だけを CpModelProto へ直に書く。</summary>
internal sealed class CpBuilder
{
    public readonly CpModelProto Proto;

    public CpBuilder() : this(new CpModelProto()) { }
    private CpBuilder(CpModelProto proto) { Proto = proto; }
    /// <summary>同じモデルへ別々の条件・目的を足して解くための写し。</summary>
    public CpBuilder Copy() => new(Proto.Clone());

    public BVar NewBool() => NewInt(0, 1);
    public BVar NewInt(long lo, long hi)
    {
        var v = new IntegerVariableProto(); v.Domain.Add(lo); v.Domain.Add(hi);
        Proto.Variables.Add(v);
        return new BVar(Proto.Variables.Count - 1);
    }

    public void Fix(BVar v, bool on)
    {
        var d = Proto.Variables[v.Id].Domain; d.Clear(); d.Add(on ? 1 : 0); d.Add(on ? 1 : 0);
    }

    public void Hint(BVar v, bool on)
    {
        Proto.SolutionHint ??= new PartialVariableAssignment();
        Proto.SolutionHint.Vars.Add(v.Id); Proto.SolutionHint.Values.Add(on ? 1 : 0);
    }

    private ConstraintProto New(int[] enforce)
    {
        var c = new ConstraintProto();
        foreach (var l in enforce) c.EnforcementLiteral.Add(l);
        Proto.Constraints.Add(c);
        return c;
    }

    /// <summary>lo ≤ e ≤ hi（<paramref name="enforce"/> のリテラルがすべて真のときだけ）。</summary>
    private void Linear(Lin e, long lo, long hi, int[] enforce)
    {
        var l = new LinearConstraintProto();
        foreach (var (v, c) in e.Terms) { l.Vars.Add(v); l.Coeffs.Add(c); }
        l.Domain.Add(lo == long.MinValue ? lo : lo - e.Const);
        l.Domain.Add(hi == long.MaxValue ? hi : hi - e.Const);
        New(enforce).Linear = l;
    }

    public void Le(Lin e, long b, params int[] enforce) => Linear(e, long.MinValue, b, enforce);
    public void Ge(Lin e, long b, params int[] enforce) => Linear(e, b, long.MaxValue, enforce);
    public void Eq(Lin e, long b, params int[] enforce) => Linear(e, b, b, enforce);
    public void Le(Lin a, Lin b, params int[] enforce) => Le(a - b, 0, enforce);
    public void Ge(Lin a, Lin b, params int[] enforce) => Ge(a - b, 0, enforce);
    public void Eq(Lin a, Lin b, params int[] enforce) => Eq(a - b, 0, enforce);

    public void ExactlyOne(IEnumerable<BVar> xs)
    {
        var a = new BoolArgumentProto(); foreach (var x in xs) a.Literals.Add(x.Id);
        New(Array.Empty<int>()).ExactlyOne = a;
    }

    public void BoolOr(IEnumerable<BVar> xs)
    {
        var a = new BoolArgumentProto(); foreach (var x in xs) a.Literals.Add(x.Id);
        New(Array.Empty<int>()).BoolOr = a;
    }

    /// <summary>リテラル <paramref name="a"/> が真なら <paramref name="b"/> も真。</summary>
    public void Implies(int a, int b)
    {
        var x = new BoolArgumentProto(); x.Literals.Add(b);
        New(new[] { a }).BoolAnd = x;
    }

    private static LinearExpressionProto Expr(Lin e, long mul = 1)
    {
        var x = new LinearExpressionProto { Offset = mul * e.Const };
        foreach (var (v, c) in e.Terms) { x.Vars.Add(v); x.Coeffs.Add(c * mul); }
        return x;
    }

    private void LinMax(Lin target, long mul, Lin[] es)
    {
        var a = new LinearArgumentProto { Target = Expr(target, mul) };
        foreach (var e in es) a.Exprs.Add(Expr(e, mul));
        New(Array.Empty<int>()).LinMax = a;
    }

    public void MaxEq(Lin target, params Lin[] es) => LinMax(target, 1, es);
    public void MinEq(Lin target, params Lin[] es) => LinMax(target, -1, es);

    public void MulEq(Lin target, Lin a, Lin b)
    {
        var x = new LinearArgumentProto { Target = Expr(target) };
        x.Exprs.Add(Expr(a)); x.Exprs.Add(Expr(b));
        New(Array.Empty<int>()).IntProd = x;
    }

    public void Minimize(Lin e)
    {
        var sum = new SortedDictionary<int, long>();
        foreach (var (v, c) in e.Terms) sum[v] = sum.GetValueOrDefault(v) + c;
        var o = new CpObjectiveProto { Offset = e.Const };
        foreach (var (v, c) in sum) if (c != 0) { o.Vars.Add(v); o.Coeffs.Add(c); }
        Proto.Objective = o;
    }
}

/// <summary>CP-SAT の 1 回の求解（C++ <c>sat::SatParameters</c>＋<c>SolveCpModel</c>＋<c>StopRelay</c>）。</summary>
internal static class CpRun
{
    internal sealed record Params(double Seconds, int Workers, long Seed, int? Linearization = null, IReadOnlyList<string>? Subsolvers = null, bool FixToHint = false)
    {
        public string Text()
        {
            var s = FormattableString.Invariant($"num_workers:{Math.Max(1, Workers)} max_time_in_seconds:{Math.Max(0.05, Seconds).ToString("0.0###", CultureInfo.InvariantCulture)} random_seed:{(int)(Seed & 0x7fffffff)} log_search_progress:false");
            if (Linearization is { } l) s += $" linearization_level:{l}";
            foreach (var n in Subsolvers ?? Array.Empty<string>()) s += $" subsolvers:\"{n}\"";
            if (FixToHint) s += " fix_variables_to_their_hinted_value:true";
            return s;
        }
    }

    public static bool HasSolution(CpSolverResponse r) => r.Status is CpSolverStatus.Optimal or CpSolverStatus.Feasible;

    /// <summary>
    /// 解く。<paramref name="stop"/> は 20 ms ごとに見て、真になったら戻るまで止める合図を送り続ける（始まる前に届いた合図を CP-SAT が落としても効く）。
    /// <paramref name="onSolution"/>・<paramref name="onBound"/> はネイティブのスレッドから呼ばれる＝例外を外へ出さない（出すとプロセスごと落ちる）。
    /// </summary>
    public static CpSolverResponse Solve(CpModelProto proto, Params prm, Func<bool>? stop = null, Action<Func<int, long>>? onSolution = null, Action<double>? onBound = null)
    {
        using var w = new SolveWrapper();
        w.SetStringParameters(prm.Text());
        using var sol = onSolution is null ? null : new SolutionRelay(onSolution);
        using var bound = onBound is null ? null : new BoundRelay(onBound);
        if (sol is not null) w.AddSolutionCallback(sol);
        if (bound is not null) w.AddBestBoundCallbackFromClass(bound);
        using var done = new ManualResetEventSlim(false);
        Thread? watch = null;
        if (stop is not null)
        {
            watch = new Thread(() => { while (!done.Wait(20)) if (stop()) w.StopSearch(); }) { IsBackground = true, Name = "magi-cpsat-stop" };
            watch.Start();
        }
        try { return w.Solve(proto); }
        finally
        {
            done.Set(); watch?.Join();
            if (sol is not null) w.ClearSolutionCallback(sol);
        }
    }

    private sealed class SolutionRelay : SolutionCallback
    {
        private readonly Action<Func<int, long>> _f;
        public SolutionRelay(Action<Func<int, long>> f) { _f = f; }
        public override void OnSolutionCallback() { try { _f(SolutionIntegerValue); } catch (Exception) { } }
    }

    private sealed class BoundRelay : BestBoundCallback
    {
        private readonly Action<double> _f;
        public BoundRelay(Action<double> f) { _f = f; }
        public override void NewBestBound(double bound) { try { _f(bound); } catch (Exception) { } }
    }
}
