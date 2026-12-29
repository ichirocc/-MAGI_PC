using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>
/// [2026-09-11, ItemsView化] <see cref="ScheduleView"/> の勤務表マトリックス1セル分のビューモデル。
/// 旧実装（<c>RenderSchedule</c>が毎回 <see cref="Microsoft.UI.Xaml.Controls.Border"/> を直接
/// 組み立てて<c>Grid.Children</c>へ積む）を、<c>ItemsView</c>のデータバインディングへ置き換えるための型。
///
/// 行・列の位置(<see cref="Row"/>/<see cref="Col"/>)とスケジュール上の論理位置(<see cref="I"/>/<see cref="J"/>、
/// ヘッダーセルは-1)は別＝見た目の座標と業務データの座標を混同しない（旧実装の<c>AddCell(row,col,...)</c>と
/// <c>AddDataCell(row,col,i,j,k)</c>の呼び分けと同じ区別）。
///
/// [インスタンス再利用] <see cref="ScheduleView.RenderSchedule"/>は行・セルのコレクションを再利用し
/// （行数・列数が変わらない限り）、既存インスタンスのプロパティを書き換える。新しい参照を作って
/// <c>ItemsView.ItemsSource</c>を丸ごと差し替えると、<c>ItemsView</c>内蔵の<c>ScrollView</c>が
/// スクロール位置を失う（旧実装は<c>ScheduleGridHost</c>という同一の<see cref="Microsoft.UI.Xaml.Controls.Grid"/>
/// インスタンスの<c>Children</c>だけを差し替えていたため、外側の<c>ScrollViewer</c>の位置は毎回の
/// 再描画で失われなかった＝同じ体験を保つための対応）。
/// </summary>
public sealed partial class ScheduleCellVm : ObservableObject
{
    /// <summary>ヘッダー行・ヘッダー列も含めた見た目上の座標（0=ヘッダー行/列）。生成後は不変。</summary>
    public int Row { get; init; }
    public int Col { get; init; }

    /// <summary>業務データ上の座標。ヘッダーセルは -1。日ヘッダー(row=0,col>0)は I=-1・J=col-1。
    /// 職員名ヘッダー(row>0,col=0)は I=row-1・J=-1。</summary>
    public int I { get; set; } = -1;
    public int J { get; set; } = -1;

    public bool IsHeader { get; set; }
    public bool IsDataCell => !IsHeader && I >= 0 && J >= 0;

    [ObservableProperty] private string text = "";
    [ObservableProperty] private TextAlignment textAlignment = TextAlignment.Center;
    // [CS0246対策] TextBlock.FontWeight の実体は Windows.UI.Text.FontWeight（Microsoft.UI.Text 名前空間
    //   には再定義されていない）。型・既定値とも完全修飾で参照する（経緯は README レビュー対応の記録）。
    [ObservableProperty] private Windows.UI.Text.FontWeight fontWeight = Microsoft.UI.Text.FontWeights.Normal;
    [ObservableProperty] private Brush foreground = new SolidColorBrush(Colors.Black);
    [ObservableProperty] private Brush background = new SolidColorBrush(Colors.Transparent);
    [ObservableProperty] private Brush borderBrush = new SolidColorBrush(Colors.Transparent);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Edge)), NotifyPropertyChangedFor(nameof(NameEdge))] private Thickness borderThickness = new(0);
    /// <summary>四辺の枠の太さ。職員名の列は左の帯だけ（<see cref="NameEdge"/>）なので 0。</summary>
    public double Edge => Col == 0 ? 0 : BorderThickness.Left;
    public Thickness NameEdge => Col == 0 ? BorderThickness : new Thickness(0);
    [ObservableProperty] private double opacity = 1.0;
    [ObservableProperty] private double width = 32;
    [ObservableProperty] private double textSize = 14;
    // [x:Bindの自動bool→Visibility変換に依存しないため、Visibility型そのものを持つ]
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWishDot))] private Visibility wishDotVisibility = Visibility.Collapsed;
    /// <summary>希望が反映済み＝マスの下の短い緑の線（未反映の桃の丸とは形でも見分ける）。</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWishLine))] private Visibility wishLineVisibility = Visibility.Collapsed;
    /// <summary>日の見出し: 曜日は小さく、日付は大きく、その下に人員の印。日の見出しでないセルでは部品ごと作らない。</summary>
    [ObservableProperty] private bool isDay;
    [ObservableProperty] private string dayWeek = "";
    [ObservableProperty] private string dayNumber = "";
    [ObservableProperty] private string dayMark = "";
    // 最重の族に隠れた別の族がある＝左上の小さな点（Kotlin FlatCell の secondDot）。
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSecondDot))] private Visibility secondDotVisibility = Visibility.Collapsed;
    [ObservableProperty] private Brush secondDotColor = new SolidColorBrush(Colors.Transparent);
    // 期間の制約の帯＝セルの下端の細い線（Kotlin FlatCell の band）。
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBand))] private Visibility bandVisibility = Visibility.Collapsed;
    /// <summary>[#41] 手動固定の錠（左下。希望の丸は右下＝位置と形で区別）。</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPin))] private Visibility pinVisibility = Visibility.Collapsed;
    /// <summary>拡張希望の「×」（指定日は控えめ、割当が禁止のシフトなら違反色）。</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasExt))] private Visibility extVisibility = Visibility.Collapsed;
    [ObservableProperty] private Brush? extBrush;
    [ObservableProperty] private string? tooltip;
    /// <summary>読み上げ名（<see cref="MagiApp.ViewModels.A11y.CellDescription"/>）。</summary>
    [ObservableProperty] private string? automationName;
    /// <summary>重い要調整の破線の枠／軽い要調整の右上の角（Android 3.702.0 G2-8。必須は Border の実線のまま）。</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDash))] private Visibility dashVisibility = Visibility.Collapsed;
    [ObservableProperty] private Brush dashBrush = new SolidColorBrush(Colors.Transparent);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCorner))] private Visibility cornerVisibility = Visibility.Collapsed;
    [ObservableProperty] private Brush cornerBrush = new SolidColorBrush(Colors.Transparent);

    // 印の部品は、出すセルにだけ作る（x:Load。全マスに 10 個ずつ作ると、送るときに引っかかる）。
    public bool HasWishDot => WishDotVisibility == Visibility.Visible;
    public bool HasWishLine => WishLineVisibility == Visibility.Visible;
    public bool HasSecondDot => SecondDotVisibility == Visibility.Visible;
    public bool HasBand => BandVisibility == Visibility.Visible;
    public bool HasPin => PinVisibility == Visibility.Visible;
    public bool HasExt => ExtVisibility == Visibility.Visible;
    public bool HasDash => DashVisibility == Visibility.Visible;
    public bool HasCorner => CornerVisibility == Visibility.Visible;
}

/// <summary>[2026-09-11, ItemsView化] 勤務表の1行分（<see cref="ScheduleCellVm"/>の横並び）。
/// row=0がヘッダー行（<see cref="ScheduleView"/>のItemsSourceの先頭要素）。</summary>
public sealed partial class ScheduleRowVm : ObservableObject
{
    /// <summary>行の高さの下限（0＝中身の高さ）。</summary>
    [ObservableProperty] private double height;
    public ObservableCollection<ScheduleCellVm> Cells { get; } = new();
}
