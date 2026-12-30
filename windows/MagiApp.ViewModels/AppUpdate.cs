using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MagiApp.ViewModels;

/// <summary>公開済みの新しい版。<see cref="Sha256"/> は GitHub が添付ファイルごとに返す値（小文字の 16 進）。</summary>
public sealed record AppRelease(Version Version, string FileName, Uri Url, string Sha256, long Size);

public enum UpdateStage { Idle, Checking, UpToDate, Available, Downloading, Failed }

/// <summary>
/// アプリの更新（Windows 版だけ）。GitHub Releases の最新版を調べ、インストーラを <c>%LOCALAPPDATA%\Magi\updates</c> へ落として
/// SHA-256 を照合する。勤務表などのデータは送らない。インストーラの起動とアプリの終了は画面側（MainWindow）が行う。
/// </summary>
public sealed partial class AppUpdate : ObservableObject
{
    public const string LatestUrl = "https://api.github.com/repos/ichirocc/-MAGI_PC/releases/latest";
    private const string DownloadPrefix = "https://github.com/ichirocc/-MAGI_PC/releases/download/";
    private const long MaxBytes = 500L * 1024 * 1024;
    private const string PendingName = "pending.json";

    private readonly HttpClient _http;
    private readonly string _dir;
    private readonly string _offFile;
    private readonly string _pendingFile;
    private readonly string _triedFile;
    private readonly Version _current;
    private readonly TimeSpan _stall;

    [ObservableProperty] private UpdateStage _stage;
    [ObservableProperty] private int _percent;
    /// <summary>今の版より新しい公開済みの版。無い・まだ調べていないときは null。</summary>
    [ObservableProperty] private AppRelease? _release;
    [ObservableProperty] private string _statusText = "";
    /// <summary>開いたときの自動の確認と用意の途中（画面の知らせは、用意が済んでから出す）。</summary>
    [ObservableProperty] private bool _preparing;

    /// <param name="stall">通信がこの時間止まったら、あきらめる。</param>
    public AppUpdate(HttpClient http, string dataDir, Version current, TimeSpan? stall = null)
    {
        _http = http;
        _dir = Path.Combine(dataDir, "updates");
        _offFile = Path.Combine(dataDir, "update_check_off");
        _pendingFile = Path.Combine(_dir, PendingName);
        _triedFile = Path.Combine(dataDir, "update_tried");
        _current = Normalize(current);
        _stall = stall ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>インストーラで入れた版か（開発用のビルドと MSIX は版が 0.0.0 のまま＝更新の対象外）。</summary>
    public bool Supported => _current > new Version(0, 0, 0);

    public string CurrentText => Supported ? _current.ToString(3) : "開発用";

    /// <summary>起動したときに調べるか。切ったときだけ印のファイルを置く（既定は調べる）。</summary>
    public bool AutoCheck => !File.Exists(_offFile);

    /// <returns>書けたか。</returns>
    public bool SetAutoCheck(bool on)
    {
        try
        {
            if (on) File.Delete(_offFile);
            else { Directory.CreateDirectory(Path.GetDirectoryName(_offFile)!); File.WriteAllText(_offFile, ""); }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>releases/latest の応答から、入れられる版を読む。タグ・添付・照合の値のどれかが約束の形でなければ null。</summary>
    public static AppRelease? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var tag = Regex.Match(doc.RootElement.GetProperty("tag_name").GetString() ?? "", @"^win-v(\d{1,5}\.\d{1,5}\.\d{1,5})$");
            if (!tag.Success) return null;
            var name = $"MagiShiftOptimizer-Setup-{tag.Groups[1].Value}-x64.exe";
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != name) continue;
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                var digest = Regex.Match(a.GetProperty("digest").GetString() ?? "", "^sha256:([0-9a-fA-F]{64})$");
                var size = a.GetProperty("size").GetInt64();
                if (!url.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase) || !digest.Success || size is <= 0 or > MaxBytes) return null;
                return new AppRelease(Version.Parse(tag.Groups[1].Value), name, new Uri(url), digest.Groups[1].Value.ToLowerInvariant(), size);
            }
            return null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>新しい版があるか調べる。失敗しても例外は出さず、<see cref="Stage"/> と <see cref="StatusText"/> に残す。</summary>
    public async Task CheckAsync()
    {
        if (!Supported || Stage is UpdateStage.Checking or UpdateStage.Downloading) return;
        Stage = UpdateStage.Checking;
        StatusText = "新しい版があるか調べています…";
        try
        {
            using var cts = new CancellationTokenSource(_stall);
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            req.Headers.UserAgent.ParseAdd("MagiShiftOptimizer");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await _http.SendAsync(req, cts.Token);
            res.EnsureSuccessStatusCode();
            var latest = Parse(await res.Content.ReadAsStringAsync(cts.Token));
            if (latest is null)
            {
                Release = null;
                Fail("新しい版の情報を読めませんでした。時間をおいて、もう一度お試しください");
                return;
            }
            Release = latest.Version > _current ? latest : null;
            StatusText = Release is null ? "最新の版です" : $"新しい版 {latest.Version} があります";
            Stage = Release is null ? UpdateStage.UpToDate : UpdateStage.Available;
            if (Release is null) CleanUp(null);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            Fail("新しい版を調べられませんでした。インターネットにつながっているか確かめてください");
        }
    }

    /// <summary>インストーラを落とし、SHA-256 が合ったファイルの場所を返す。合わない・途中で止まったら null（今の版はそのまま）。</summary>
    public async Task<string?> DownloadAsync()
    {
        if (Release is not { } r || Stage is UpdateStage.Checking or UpdateStage.Downloading) return null;
        Percent = 0;
        Stage = UpdateStage.Downloading;
        StatusText = $"新しい版 {r.Version} をダウンロードしています…";
        var progress = new Progress<int>(p => { if (Stage == UpdateStage.Downloading) Percent = p; });
        try
        {
            var path = await Task.Run(() => FetchAsync(r, progress));
            if (path is null) { Fail("ダウンロードしたファイルが公開されたものと一致しません。もう一度お試しください"); return null; }
            StatusText = $"新しい版 {r.Version} の準備ができました";
            Stage = UpdateStage.Available;
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Fail("ダウンロードが途中で止まりました。インターネットにつながっているか確かめてください");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail("ダウンロードしたファイルを保存できませんでした。PCの空き容量を確かめてください");
        }
        return null;
    }

    /// <summary>
    /// 開いたときの自動の更新の前半: 新しい版があれば裏で落として照合し、次に開いたときに入れる印を置く。
    /// 自動で入れるのは版ごとに 1 回だけ（失敗し続けてアプリが開けなくなるのを防ぐ。あとは画面のボタン）。
    /// </summary>
    public async Task PrepareAsync()
    {
        if (Preparing) return;
        Preparing = true;
        try
        {
            await CheckAsync();
            if (Release is not { } r || Stage != UpdateStage.Available || Tried(r.Version)) return;
            var ready = await DownloadAsync() is not null && TryWrite(_pendingFile, JsonSerializer.Serialize(r));
            StatusText = ready ? $"新しい版 {r.Version} の準備ができました。次にアプリを開いたとき、自動で入れ替わります" : $"新しい版 {r.Version} があります";
            Stage = UpdateStage.Available;
        }
        finally { Preparing = false; }
    }

    /// <summary>自動の更新の後半（画面を出す前に呼ぶ）: 用意できていて照合も合うインストーラの場所。1 回返した版は、もう返さない。</summary>
    public string? TakePending()
    {
        if (!Supported || !AutoCheck || !File.Exists(_pendingFile)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<AppRelease>(File.ReadAllText(_pendingFile));
            File.Delete(_pendingFile);
            if (r is null || r.Version <= _current || Tried(r.Version) || r.FileName != Path.GetFileName(r.FileName)) return null;
            var path = Path.Combine(_dir, r.FileName);
            if (!File.Exists(path) || !Task.Run(() => MatchesAsync(path, r)).GetAwaiter().GetResult()) return null;
            return TryWrite(_triedFile, r.Version.ToString()) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private bool Tried(Version v)
    {
        try { return File.Exists(_triedFile) && File.ReadAllText(_triedFile) == v.ToString(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static bool TryWrite(string path, string text)
    {
        try { File.WriteAllText(path, text); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>更新を始められなかったときの知らせ（ダウンロードしたファイルは残り、次はすぐ始められる）。</summary>
    public void Fail(string text)
    {
        StatusText = text;
        Stage = UpdateStage.Failed;
    }

    private async Task<string?> FetchAsync(AppRelease r, IProgress<int> progress)
    {
        Directory.CreateDirectory(_dir);
        CleanUp(r.FileName);
        var path = Path.Combine(_dir, r.FileName);
        if (File.Exists(path) && await MatchesAsync(path, r)) return path;
        var part = path + ".part";
        using var cts = new CancellationTokenSource(_stall);
        using var res = await _http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        res.EnsureSuccessStatusCode();
        await using (var src = await res.Content.ReadAsStreamAsync(cts.Token))
        await using (var dst = File.Create(part))
        {
            var buf = new byte[128 * 1024];
            long total = 0;
            var shown = 0;
            while (true)
            {
                cts.CancelAfter(_stall);
                int n;
                // 本文の途中で切れると IOException になる。保存の失敗と言い分けるため、通信の失敗に直す。
                try { n = await src.ReadAsync(buf, cts.Token); }
                catch (IOException e) { throw new HttpRequestException(e.Message, e); }
                if (n == 0) break;
                total += n;
                if (total > r.Size) break;
                await dst.WriteAsync(buf.AsMemory(0, n));
                var pct = (int)(100 * total / r.Size);
                if (pct > shown) progress.Report(shown = pct);
            }
        }
        if (!await MatchesAsync(part, r)) { File.Delete(part); return null; }
        File.Move(part, path, overwrite: true);
        return path;
    }

    private static async Task<bool> MatchesAsync(string path, AppRelease r)
    {
        if (new FileInfo(path).Length != r.Size) return false;
        await using var s = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(s)).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>前の更新で使ったインストーラを消す（<paramref name="keep"/> だけ残す）。使用中などで消せなければ次の機会に。</summary>
    private void CleanUp(string? keep)
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            foreach (var f in Directory.GetFiles(_dir))
                if (Path.GetFileName(f) != keep) File.Delete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
