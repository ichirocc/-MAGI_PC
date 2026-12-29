namespace MagiApp.ViewModels;

/// <summary>
/// 画面全体の大きさ（ブラウザの縮小と同じ）。既定は自動: 1 か月と右の欄が並ぶ広さ（<see cref="FitWidth"/>）まで縮める。
/// 自動では、Windows の拡大率を打ち消す所より小さくしない＝字の画素は拡大率 100% のパソコンと同じまで。
/// </summary>
public sealed class UiZoom
{
    public const int Auto = 0;
    public static readonly IReadOnlyList<int> Steps = new[] { 70, 80, 90, 100, 110, 125 };

    private const double FitWidth = 1920, AutoFloor = 0.8;

    private readonly string _file;

    public UiZoom(string dataDir)
    {
        _file = Path.Combine(dataDir, "ui_zoom");
        try { if (int.TryParse(File.ReadAllText(_file), out var p) && Steps.Contains(p)) Percent = p; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>選んだ大きさ（%）。<see cref="Auto"/>＝自動。</summary>
    public int Percent { get; private set; }

    public event Action? Changed;

    /// <returns>書けたか（書けなくても、開いている間は効く）。</returns>
    public bool Set(int percent)
    {
        if (percent == Percent) return true;
        Percent = percent;
        Changed?.Invoke();
        try
        {
            if (percent == Auto) File.Delete(_file);
            else { Directory.CreateDirectory(Path.GetDirectoryName(_file)!); File.WriteAllText(_file, percent.ToString()); }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <param name="width">ウィンドウの幅（Windows の拡大率で割った単位）。</param>
    /// <param name="systemScale">Windows の拡大率（125% なら 1.25）。</param>
    public double ScaleFor(double width, double systemScale)
    {
        if (Percent != Auto) return Percent / 100.0;
        var floor = Math.Max(AutoFloor, Math.Min(1, 1 / Math.Max(systemScale, 0.1)));
        // 5% 刻み＝ウィンドウの幅を変えている間に、字の大きさが細かく揺れない。
        return Math.Clamp(Math.Floor(width / FitWidth * 20 + 1e-6) / 20, floor, 1);
    }

    /// <summary>いま見えている大きさから 1 段だけ大きく（<paramref name="up"/>）または小さくした値。</summary>
    public static int Next(double scale, bool up)
    {
        var now = scale * 100;
        return up ? Steps.Where(s => s > now + 0.5).DefaultIfEmpty(Steps[^1]).First() : Steps.Where(s => s < now - 0.5).DefaultIfEmpty(Steps[0]).Last();
    }
}
