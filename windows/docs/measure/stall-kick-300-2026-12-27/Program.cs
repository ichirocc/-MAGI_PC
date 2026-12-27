// 300 秒の「おまかせ」を 1 回つくって採点する。同じ道具を 2 つの版の上で組み、同じデータ・同じ種で比べる。
// 使い方: dotnet run -c Release -- <版の名前> <盤面の json> <種> [秒=300] [並列=4]。結果は標準出力の RESULT 行（CSV）。
using System.Diagnostics;
using MagiEngine.Model;
using MagiEngine.V6;

// アプリの起動時（App.xaml.cs）と同じ設定。
ObjectiveWeights.Method = ObjectiveMethod.Priority;
PolishGate.SeesawRelink = true;

var arm = args[0];
var seed = int.Parse(args[2]);
var seconds = args.Length > 3 ? int.Parse(args[3]) : 300;
var workers = args.Length > 4 ? int.Parse(args[4]) : 4;
var name = Path.GetFileNameWithoutExtension(args[1]);
Console.WriteLine($"ENV|cores={Environment.ProcessorCount} cpsat={CpsatBridge.Available}");
if (!CpsatBridge.Available) return 1;

var state = StateJsonSerializer.Parse(File.ReadAllText(args[1]));
var clock = Stopwatch.StartNew();
var r = await V6FinalPort.HandleOptimize(state, seconds, state.Schedule.Select(row => row.ToArray()).ToArray(), workers, allowImpossible: true, seed: 1000L + seed);
var ms = clock.ElapsedMilliseconds;
var check = UnifiedViolationChecker.Check(state, r.Schedule);   // 返した採点でなく、返した表を採点し直す
Console.WriteLine($"RESULT,{name},{seed},{seconds},{arm},{check.Hard},{(long)check.WeightedScore},{check.Total},{ms}");
Console.WriteLine($"LINE|{name},{seed},{arm}|{r.Logs.FirstOrDefault(l => l.Tag.EndsWith("つくって選ぶ"))?.Message}");
return 0;
