using System.Net;
using System.Security.Cryptography;
using MagiApp.ViewModels;

namespace MagiApp.ViewModels.Tests;

public class AppUpdateTest : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "magi-update-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _setup = RandomNumberGenerator.GetBytes(300_000);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(answer(request));
        }
    }

    private sealed class HangingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) { }
    }

    private string Json(string version = "1.0.8", string? digest = null, string? url = null, string? tag = null, long? size = null)
    {
        var name = $"MagiShiftOptimizer-Setup-{version}-x64.exe";
        digest ??= "sha256:" + Convert.ToHexString(SHA256.HashData(_setup)).ToLowerInvariant();
        url ??= $"https://github.com/ichirocc/-MAGI_PC/releases/download/win-v{version}/{name}";
        return $$"""{"tag_name":"{{tag ?? "win-v" + version}}","assets":[{"name":"MagiShiftOptimizer-Setup-x64.exe","size":1,"digest":null,"browser_download_url":"x"},{"name":"{{name}}","size":{{size ?? _setup.Length}},"digest":"{{digest}}","browser_download_url":"{{url}}"}]}""";
    }

    private (AppUpdate, Server) Make(string json, byte[]? body = null, string current = "1.0.7.0")
    {
        var server = new Server(q => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = q.RequestUri!.Host == "api.github.com" ? new StringContent(json) : new ByteArrayContent(body ?? _setup),
        });
        return (new AppUpdate(new HttpClient(server), _dir, Version.Parse(current)), server);
    }

    [Theory]
    [InlineData("1.0.7", false)]
    [InlineData("1.0.6", false)]
    [InlineData("1.0.8", true)]
    [InlineData("1.0.10", true)]   // 文字の順では 1.0.7 より小さい
    [InlineData("2.0.0", true)]
    public async Task OnlyNewerVersionIsOffered(string latest, bool offered)
    {
        var (u, _) = Make(Json(latest));
        await u.CheckAsync();
        Assert.Equal(offered, u.Release is not null);
        Assert.Equal(offered ? UpdateStage.Available : UpdateStage.UpToDate, u.Stage);
    }

    [Fact]
    public void UnexpectedReleaseShapesAreRefused()
    {
        Assert.NotNull(AppUpdate.Parse(Json()));
        Assert.Null(AppUpdate.Parse(Json(tag: "v3.0.0")));
        Assert.Null(AppUpdate.Parse(Json(digest: "")));
        Assert.Null(AppUpdate.Parse(Json(digest: "md5:00")));
        Assert.Null(AppUpdate.Parse(Json(url: "https://example.com/a.exe")));
        Assert.Null(AppUpdate.Parse(Json(url: "http://github.com/ichirocc/-MAGI_PC/releases/download/a.exe")));
        Assert.Null(AppUpdate.Parse(Json(size: 0)));
        Assert.Null(AppUpdate.Parse("""{"tag_name":"win-v1.0.8","assets":[]}"""));
        Assert.Null(AppUpdate.Parse("{}"));
        Assert.Null(AppUpdate.Parse("<html>"));
    }

    [Fact]
    public async Task DownloadedInstallerMatchesAndIsReused()
    {
        var (u, server) = Make(Json());
        await u.CheckAsync();
        var path = await u.DownloadAsync();
        Assert.NotNull(path);
        Assert.Equal(_setup, File.ReadAllBytes(path!));
        Assert.Equal(path, await u.DownloadAsync());
        Assert.Equal(2, server.Asked.Count);   // 調べる 1 回＋落とす 1 回
    }

    [Fact]
    public async Task TamperedOrOversizedDownloadIsDiscarded()
    {
        var changed = (byte[])_setup.Clone();
        changed[1000] ^= 1;
        foreach (var body in new[] { changed, _setup.Concat(new byte[9]).ToArray(), _setup[..1000] })
        {
            var (u, _) = Make(Json(), body);
            await u.CheckAsync();
            Assert.Null(await u.DownloadAsync());
            Assert.Equal(UpdateStage.Failed, u.Stage);
            Assert.NotNull(u.Release);   // もう一度押せる
            Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "updates")));
        }
    }

    [Fact]
    public async Task FileChangedAfterDownloadIsFetchedAgain()
    {
        var (u, server) = Make(Json());
        await u.CheckAsync();
        var path = await u.DownloadAsync();
        var bad = (byte[])_setup.Clone();
        bad[0] ^= 1;
        File.WriteAllBytes(path!, bad);
        Assert.Equal(path, await u.DownloadAsync());
        Assert.Equal(_setup, File.ReadAllBytes(path!));
        Assert.Equal(3, server.Asked.Count);
    }

    [Fact]
    public async Task OfflineCheckFailsQuietly()
    {
        var u = new AppUpdate(new HttpClient(new Server(_ => throw new HttpRequestException("offline"))), _dir, new Version(1, 0, 7));
        await u.CheckAsync();
        Assert.Equal(UpdateStage.Failed, u.Stage);
        Assert.Null(u.Release);
    }

    [Fact]
    public async Task StalledDownloadGivesUp()
    {
        var server = new Server(q => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = q.RequestUri!.Host == "api.github.com" ? new StringContent(Json()) : new StreamContent(new HangingStream()),
        });
        var u = new AppUpdate(new HttpClient(server), _dir, new Version(1, 0, 7), TimeSpan.FromMilliseconds(200));
        await u.CheckAsync();
        Assert.Null(await u.DownloadAsync());
        Assert.Equal(UpdateStage.Failed, u.Stage);
    }

    [Fact]
    public async Task DevelopmentBuildNeverAsks()
    {
        var (u, server) = Make(Json(), current: "0.0.0.0");
        await u.CheckAsync();
        Assert.False(u.Supported);
        Assert.Empty(server.Asked);
    }

    [Fact]
    public async Task OldInstallersAreRemovedOnceUpToDate()
    {
        var (u, _) = Make(Json("1.0.7"));
        Directory.CreateDirectory(Path.Combine(_dir, "updates"));
        File.WriteAllText(Path.Combine(_dir, "updates", "MagiShiftOptimizer-Setup-1.0.7-x64.exe"), "x");
        await u.CheckAsync();
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "updates")));
    }

    [Fact]
    public async Task PreparedVersionIsInstalledAtNextStartOnlyOnce()
    {
        var (u, _) = Make(Json());
        Assert.Null(u.TakePending());
        await u.PrepareAsync();
        Assert.Contains("次にアプリを開いたとき", u.StatusText);
        var next = Make(Json()).Item1;
        var setup = next.TakePending();
        Assert.Equal(_setup, File.ReadAllBytes(setup!));
        Assert.Null(Make(Json()).Item1.TakePending());
        // 入れ替えに失敗して古い版のまま開いた: 自動ではもう試さず、ボタンの知らせだけ。
        await next.PrepareAsync();
        Assert.Null(Make(Json()).Item1.TakePending());
        Assert.Equal(UpdateStage.Available, next.Stage);
        // もっと新しい版なら、また自動で入れる。
        await Make(Json("1.0.9")).Item1.PrepareAsync();
        Assert.EndsWith("1.0.9-x64.exe", Make(Json()).Item1.TakePending());
    }

    [Fact]
    public async Task PreparedVersionIsSkippedWhenUnusable()
    {
        await Make(Json()).Item1.PrepareAsync();
        Assert.Null(Make(Json(), current: "1.0.8").Item1.TakePending());   // もう入っている

        await Make(Json()).Item1.PrepareAsync();
        File.WriteAllText(Path.Combine(_dir, "updates", "MagiShiftOptimizer-Setup-1.0.8-x64.exe"), "x");
        Assert.Null(Make(Json()).Item1.TakePending());

        await Make(Json()).Item1.PrepareAsync();
        File.WriteAllText(Path.Combine(_dir, "updates", "pending.json"), "{");
        Assert.Null(Make(Json()).Item1.TakePending());

        var (off, _) = Make(Json());
        await off.PrepareAsync();
        off.SetAutoCheck(false);
        Assert.Null(off.TakePending());
        off.SetAutoCheck(true);
        Assert.NotNull(off.TakePending());
    }

    [Fact]
    public async Task FailedPreparationLeavesTheButton()
    {
        var (u, _) = Make(Json(), new byte[10]);
        await u.PrepareAsync();
        Assert.Equal(UpdateStage.Available, u.Stage);
        Assert.NotNull(u.Release);
        Assert.False(u.Preparing);
        Assert.Null(u.TakePending());
    }

    [Fact]
    public void AutoCheckChoiceIsRemembered()
    {
        var (u, _) = Make(Json());
        Assert.True(u.AutoCheck);
        Assert.True(u.SetAutoCheck(false));
        Assert.False(Make(Json()).Item1.AutoCheck);
        Assert.True(u.SetAutoCheck(true));
        Assert.True(u.AutoCheck);
    }
}
