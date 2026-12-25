using HidSharp;

namespace Kanko.Sensors;

record FanSample(int[] Rpm, int[] Pct);

/// <summary>
/// ARCTIC 10 kanallı fan kontrolcüsü. Cihaz devirleri saniyede bir kendisi gönderir; bu sürüm yalnızca dinler,
/// cihaza hiçbir şey yazmaz.
/// Protokol: Linux çekirdeği, drivers/hwmon/arctic_fan_controller.c
/// </summary>
sealed class ArcticFans : IDisposable
{
    const int Vid = 0x3904, Pid = 0xF001, Channels = 10;
    readonly CancellationTokenSource _stop = new();
    volatile FanSample? _current;

    public FanSample? Current => _current;

    public ArcticFans() => new Thread(Loop) { IsBackground = true, Name = "ArcticFans" }.Start();

    void Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { Listen(); }
            catch (Exception e) { Log.Error("Fan kontrolcüsü", e); }
            _current = null;
            _stop.Token.WaitHandle.WaitOne(5000);
        }
    }

    void Listen()
    {
        var device = DeviceList.Local.GetHidDevices(Vid, Pid).FirstOrDefault();
        if (device is null || !device.TryOpen(out var stream)) return;
        using (stream)
        {
            stream.ReadTimeout = 4000;
            var buffer = new byte[Math.Max(32, device.GetMaxInputReportLength())];
            while (!_stop.IsCancellationRequested)
            {
                var n = stream.Read(buffer, 0, buffer.Length);
                if (Parse(buffer.AsSpan(0, n)) is { } s) _current = s;
            }
        }
    }

    /// <summary>Durum raporu: [0]=1, [1..10]=PWM %, [11..30]=10 adet uint16 LE devir.</summary>
    public static FanSample? Parse(ReadOnlySpan<byte> r)
    {
        if (r.Length < 31 || r[0] != 1) return null;
        var rpm = new int[Channels];
        var pct = new int[Channels];
        for (var i = 0; i < Channels; i++)
        {
            pct[i] = r[1 + i];
            rpm[i] = r[11 + i * 2] | r[12 + i * 2] << 8;
        }
        return new(rpm, pct);
    }

    public void Dispose() => _stop.Cancel();
}
