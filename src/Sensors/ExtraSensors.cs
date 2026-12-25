using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace Kanko.Sensors;

record HwSample(string Id, string Kind, string Name, List<GpuSensor> Sensors);
record ExtraMessage(string State, List<HwSample>? Hardware = null, string? Message = null, Dictionary<int, double>? Fps = null);
record ExtraState(string Type, string State, string? Message = null);

/// <summary>
/// İşlemci ve anakart sensörleri PawnIO sürücüsü ve yönetici izni, FPS ise yalnızca yönetici izni ister. Ana uygulama izinsiz çalışmaya devam eder;
/// yalnızca okuma yapan ayrı bir yardımcı süreç açılır ve değerleri tek yönlü bir boru üzerinden gönderir.
/// </summary>
sealed class ExtraSensors(Action<ExtraState> report, string dataFolder)
{
    readonly string _flag = Path.Combine(dataFolder, "extra-sensors.on");
    readonly Lock _lock = new();
    NamedPipeServerStream? _pipe;
    Process? _process;
    volatile List<HwSample>? _current;
    volatile Dictionary<int, double>? _fps;
    readonly Lock _applying = new();
    bool _wantFps, _tried, _runHardware, _runFps;

    public List<HwSample>? Current => _current;
    /// <summary>Süreç numarasına göre kare hızı; FPS okunmuyorsa boştur.</summary>
    public Dictionary<int, double>? Fps => _fps;
    bool WantHardware => File.Exists(_flag);

    /// <summary>İstenenle çalışan farklıysa yardımcı süreci yeni görevlerle başlatır ya da kapatır.</summary>
    /// <param name="retry">İzin reddedildikten sonra yalnızca kullanıcı isterse yeniden sorulur.</param>
    public void Apply(bool wantFps, bool retry = false) => Task.Run(() =>
    {
        lock (_applying)
        {
            _wantFps = wantFps;
            var hardware = WantHardware;
            bool running;
            lock (_lock) running = _pipe is not null;
            // FPS'ten vazgeçmek için süreci yeniden açıp tekrar izin istemeye değmez.
            var same = hardware == _runHardware && (wantFps == _runFps || running && hardware && !wantFps);
            if (!(_tried && same && (running || !retry)))
            {
                Stop();
                _tried = true;
                (_runHardware, _runFps) = (hardware, wantFps);
                if (hardware || wantFps) Start(hardware, wantFps);
            }
            if (!hardware) Report("extras", "off");
            if (!wantFps) Report("fps", "off");
        }
    });

    public void Enable()
    {
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(_flag, "");
        Apply(_wantFps, true);
    }

    public void Disable()
    {
        File.Delete(_flag);
        Apply(_wantFps);
    }

    /// <summary>Boruyu kapatır; yardımcı süreç bunu en geç bir saniyede fark edip kapanır.</summary>
    public void Stop()
    {
        Process? process;
        lock (_lock)
        {
            if (_pipe is null) return;
            _pipe.Dispose();
            _pipe = null;
            process = _process;
            _process = null;
        }
        _current = null;
        _fps = null;
        try { process?.WaitForExit(5000); }
        catch (Exception) { Thread.Sleep(2500); } // yükseltilmiş süreci beklemeye iznimiz olmayabilir
    }

    void Start(bool hardware, bool fps)
    {
        NamedPipeServerStream pipe;
        var name = "Kanko." + Guid.NewGuid().ToString("N");
        lock (_lock)
        {
            if (_pipe is not null) return;
            _pipe = pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
        ReportRunning(hardware, fps, "starting");
        _ = Task.Run(() => Listen(pipe, name, hardware, fps));
    }

    async Task Listen(NamedPipeServerStream pipe, string name, bool hardware, bool fps)
    {
        string state = "error", message = "Sensörlerle bağlantı koptu. Tekrar deneyebilirsin.";
        try
        {
            var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--sensors", name, (hardware ? "hw" : "") + (fps ? "fps" : "")]) { UseShellExecute = true, Verb = "runas" });
            lock (_lock) if (_pipe == pipe) _process = process;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                await pipe.WaitForConnectionAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            string? last = null;
            while (await reader.ReadLineAsync() is { } line)
            {
                var m = JsonSerializer.Deserialize<ExtraMessage>(line, Program.Json)!;
                if (m.State == "error") { message = m.Message ?? message; break; }
                if (m.Hardware is not null && Active(pipe)) _current = m.Hardware;
                if (m.Fps is not null && Active(pipe)) _fps = m.Fps;
                if (m.State != last && Active(pipe)) ReportRunning(hardware, fps, last = m.State);
            }
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            state = "declined";
            message = "Yönetici izni verilmediği için bu sensörler okunmuyor.";
        }
        catch (Exception e) { Log.Error("Ek sensörler", e); }

        if (!Active(pipe)) return; // bilerek kapatıldı
        Stop();
        ReportRunning(hardware, fps, state, message);
    }

    bool Active(NamedPipeServerStream pipe) { lock (_lock) return _pipe == pipe; }
    void Report(string type, string state, string? message = null) => report(new(type, state, message));
    void ReportRunning(bool hardware, bool fps, string state, string? message = null)
    {
        if (hardware) Report("extras", state, message);
        if (fps) Report("fps", state, message);
    }
}

/// <summary>Yönetici izniyle çalışan taraf. Donanıma ayar yazmaz ve ana uygulamadan komut almaz.</summary>
static class ExtraSensorsHelper
{
    // Resmi PawnIO 2.2.0 kurulumu. Dosya bu özetle birebir eşleşmezse çalıştırılmaz.
    const string DriverUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";
    const string DriverSha256 = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    public static int Run(string pipeName, string features)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        try { pipe.Connect(10000); }
        catch (Exception) { return 1; }
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
        void Send(ExtraMessage m) { writer.WriteLine(JsonSerializer.Serialize(m, Program.Json)); writer.Flush(); }

        try
        {
            bool hardware = features.Contains("hw"), fps = features.Contains("fps");
            if (hardware && !DriverInstalled())
            {
                Send(new("installing"));
                InstallDriver();
            }
            Read(Send, hardware, fps);
        }
        catch (IOException) when (!pipe.IsConnected) { } // ana uygulama kapandı
        catch (Exception e)
        {
            try { Send(new("error", Message: e is DriverException ? e.Message : $"Sensörler okunamadı: {e.Message}")); }
            catch (Exception) { }
            return 1;
        }
        return 0;
    }

    static void Read(Action<ExtraMessage> send, bool hardware, bool fps)
    {
        using var counter = fps ? new FpsCounter() : null;
        var computer = new Computer { IsCpuEnabled = hardware, IsMotherboardEnabled = hardware };
        computer.Open();
        try
        {
            while (true)
            {
                var list = new List<HwSample>();
                foreach (var hw in computer.Hardware)
                {
                    var kind = hw.HardwareType == HardwareType.Cpu ? "cpu" : "board";
                    foreach (var part in hw.SubHardware.Prepend(hw))
                    {
                        part.Update();
                        list.Add(new(part.Identifier.ToString(), kind, part.Name, [.. part.Sensors
                            .Where(s => s.SensorType is SensorType.Temperature or SensorType.Voltage or SensorType.Power
                                or SensorType.Fan or SensorType.Clock)
                            .Where(s => s.Value is { } v && float.IsFinite(v))
                            .Select(s => new GpuSensor(s.Identifier.ToString(), s.SensorType.ToString(), s.Name, s.Value!.Value))]));
                    }
                }
                send(new("on", hardware ? list : null, Fps: counter?.Read()));
                Thread.Sleep(1000);
            }
        }
        finally { computer.Close(); }
    }

    static bool DriverInstalled()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key is not null) return true;
        }
        return false;
    }

    static void InstallDriver()
    {
        byte[] setup;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            setup = http.GetByteArrayAsync(DriverUrl).GetAwaiter().GetResult();
        }
        catch (Exception) { throw new DriverException("Sürücü indirilemedi. İnternet bağlantını kontrol edip tekrar dene."); }
        if (Convert.ToHexString(SHA256.HashData(setup)) != DriverSha256)
            throw new DriverException("İndirilen sürücü beklenen dosya değil, bu yüzden çalıştırılmadı.");

        var file = Path.Combine(Path.GetTempPath(), $"PawnIO_setup_{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(file, setup);
        try
        {
            // Dosya açık tutulur ve yeniden doğrulanır; böylece doğrulama ile çalıştırma arasında değiştirilemez.
            using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(SHA256.HashData(hold)) != DriverSha256) throw new DriverException("Sürücü dosyası doğrulanamadı.");
            using var p = Process.Start(new ProcessStartInfo(file, ["-install", "-silent"]) { UseShellExecute = false })!;
            if (!p.WaitForExit(120000) || !DriverInstalled()) throw new DriverException("Sürücü kurulamadı. Bilgisayarı yeniden başlatıp tekrar dene.");
        }
        finally { try { File.Delete(file); } catch (Exception) { } }
    }

    sealed class DriverException(string message) : Exception(message);
}
