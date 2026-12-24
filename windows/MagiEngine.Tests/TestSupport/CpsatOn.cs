using MagiEngine.V6;

namespace MagiEngine.Tests.TestSupport;

/// <summary>この間だけ CP-SAT を使えるようにする（テストの既定は止めてある）。</summary>
internal sealed class CpsatOn : IDisposable
{
    public CpsatOn() => CpsatBridge.ForceUnavailable = false;
    public void Dispose() => CpsatBridge.ForceUnavailable = true;
}
