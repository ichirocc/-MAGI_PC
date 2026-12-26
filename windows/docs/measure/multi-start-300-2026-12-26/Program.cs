// 「3 回つくって選ぶ」（おまかせの 211 秒以上）と、その前の「方式ミックス 1 回」を、同じデータ・同じ種・同じ時間で比べる。
// 使い方: dotnet run -c Release -- <盤面の json> <種> [秒=300] [並列=4]。結果は標準出力の RESULT 行（CSV）。
using System.Diagnostics;
using MagiEngine.Model;
using MagiEngine.V6;

// アプリの起動時（App.xaml.cs）と同じ設定。
ObjectiveWeights.Method = ObjectiveMethod.Priority;
PolishGate.SeesawRelink = true;

var seed = int.Parse(args[1]);
var seconds = args.Length > 2 ? int.Parse(args[2]) : 300;
var workers = args.Length > 3 ? int.Parse(args[3]) : 4;
var name = Path.GetFileNameWithoutExtension(args[0]);
Console.WriteLine($"ENV|cores={Environment.ProcessorCount} cpsat={CpsatBridge.Available}");
if (!CpsatBridge.Available) return 1;

// 先に走らせた側が暖まりなどで得をしないよう、種の偶奇で順番を替える。
var arms = new[] { ("mix", V6Algorithm.Portfolio), ("multi", V6Algorithm.Auto) };
if (seed % 2 == 0) Array.Reverse(arms);
foreach (var (arm, algorithm) in arms)
{
    var state = StateJsonSerializer.Parse(File.ReadAllText(args[0]));
    var clock = Stopwatch.StartNew();
    var r = await V6FinalPort.HandleOptimize(state, seconds, state.Schedule.Select(row => row.ToArray()).ToArray(), workers,
        requestedAlgorithm: algorithm, allowImpossible: true, seed: 1000L + seed);
    var ms = clock.ElapsedMilliseconds;
    var check = UnifiedViolationChecker.Check(state, r.Schedule);   // 返した採点でなく、返した表を採点し直す
    Console.WriteLine($"RESULT,{name},{seed},{seconds},{arm},{check.Hard},{(long)check.WeightedScore},{check.Total},{ms}");
    Console.WriteLine($"TIME|{name},{seed},{arm}|{string.Join(" ", r.Time?.Phases.Select(s => $"{s.Item1}={s.Item2 / 1000}s") ?? [])}|{r.Logs.FirstOrDefault(l => l.Tag == "3回つくって選ぶ")?.Message}");
}
return 0;
