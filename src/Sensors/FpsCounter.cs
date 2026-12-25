using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Kanko.Sensors;

/// <summary>
/// Programların ekrana kaç kare gönderdiğini Windows'un kendi olay kayıtlarından (ETW) sayar.
/// Oyuna bir şey eklemez, oyun sürecini açmaz. Yönetici izni ister, sürücü istemez.
/// DirectX 9, 10, 11 ve 12 oyunlarını görür; Vulkan ve OpenGL oyunları görünmeyebilir.
/// </summary>
sealed class FpsCounter : IDisposable
{
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"), D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    const int DxgiPresent = 42, DxgiPresentOverlay = 55, D3D9Present = 1;

    readonly TraceEventSession _session = new("KankoFps") { StopOnDispose = true };
    readonly Dictionary<int, Queue<double>> _times = [];
    double _latest;

    public FpsCounter()
    {
        _session.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue, new TraceEventProviderOptions { EventIDsToEnable = [DxgiPresent, DxgiPresentOverlay] });
        _session.EnableProvider(D3D9, TraceEventLevel.Informational, ulong.MaxValue, new TraceEventProviderOptions { EventIDsToEnable = [D3D9Present] });
        _session.Source.AllEvents += OnEvent;
        new Thread(() => { try { _session.Source.Process(); } catch (Exception) { } }) { IsBackground = true, Name = "Fps" }.Start();
    }

    void OnEvent(TraceEvent e)
    {
        var id = (int)e.ID;
        if (e.ProviderGuid == Dxgi ? id is not (DxgiPresent or DxgiPresentOverlay) : e.ProviderGuid != D3D9 || id != D3D9Present) return;
        // DXGI_PRESENT_TEST ekrana kare göndermez, yalnızca durum sorar.
        if (id == DxgiPresent && e.EventDataLength >= e.PointerSize + 4 && (Marshal.ReadInt32(e.DataStart, e.PointerSize) & 1) != 0) return;
        lock (_times)
        {
            if (!_times.TryGetValue(e.ProcessID, out var q)) _times[e.ProcessID] = q = new();
            _latest = Math.Max(_latest, e.TimeStampRelativeMSec);
            q.Enqueue(e.TimeStampRelativeMSec);
            while (q.Count > 0 && e.TimeStampRelativeMSec - q.Peek() > 1000) q.Dequeue();
        }
    }

    /// <summary>Süreç numarasına göre son bir saniyedeki kare hızı.</summary>
    public Dictionary<int, double> Read()
    {
        lock (_times)
        {
            foreach (var pid in _times.Where(x => _latest - x.Value.Last() > 3000).Select(x => x.Key).ToList()) _times.Remove(pid);
            return _times.Where(x => x.Value.Count > 1).ToDictionary(x => x.Key, x => Rate(x.Value));
        }
    }

    public static double Rate(IReadOnlyCollection<double> times)
    {
        var span = times.Last() - times.First();
        return span > 0 ? (times.Count - 1) * 1000 / span : 0;
    }

    public void Dispose() => _session.Dispose();
}
