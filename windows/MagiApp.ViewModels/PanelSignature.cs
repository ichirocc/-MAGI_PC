using System.Text.Encodings.Web;
using System.Text.Json;

namespace MagiApp.ViewModels;

/// <summary>
/// パネルの中身を決める値を 1 つの文字列にする（前回と同じ中身かを比べるため）。
/// レコードの <c>==</c> は中のリストを参照で比べ、<c>ToString</c> はリストの中身を出さないので、どちらも比較には使えない。
/// </summary>
public static class PanelSignature
{
    // IncludeFields: 名前つきタプルの値はフィールド＝既定では {} になり、違いが消える。
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Of(params object?[] inputs) => JsonSerializer.Serialize(inputs, Options);
}
