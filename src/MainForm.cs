using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kanko.Sensors;
using Kanko.Widgets;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Kanko;

sealed class MainForm : Form
{
    const string Host = "kanko.app";
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14, 17, 19) };
    readonly CancellationTokenSource _stop = new();
    readonly Settings _settings = Settings.Load();
    readonly Updater _updater;
    readonly ExtraSensors _extra;
    readonly GameTracker _games;
    readonly NotifyIcon _tray = new() { Text = "Kanko PC Hardware" };
    readonly EventWaitHandle _showSignal;
    readonly AutoResetEvent _batteryNow = new(false);
    readonly string? _smoke;
    // Arayüz sonradan açılırsa son durumları kaçırmasın diye tür başına son ileti saklanır.
    readonly ConcurrentDictionary<string, string> _state = new();
    MiniWindow? _mini;
    Island? _island;
    List<Device> _devices = [];
    volatile List<BatterySample> _batteries = [];
    volatile bool _layoutChanged = true;
    string _catalog = "";
    bool _begun, _mayShow, _pageReady, _quitting, _extraStarted;

    public MainForm(bool hidden, string? smoke, EventWaitHandle showSignal)
    {
        _smoke = smoke;
        _showSignal = showSignal;
        _mayShow = !hidden;
        _extra = new(s => Post(s.Type, s), Settings.DataFolder);
        _updater = new(s => Post(s.Type, s), _extra.Stop);
        _games = new(Path.Combine(Settings.DataFolder, "reports.json"), OnGame);
        Text = "Kanko PC Hardware";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        BackColor = Color.FromArgb(14, 17, 19);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(900, 620);
        ClientSize = new Size(1320, 860);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);

        _tray.Icon = Icon;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Aç", null, (_, _) => ShowMain());
        menu.Items.Add("Mini pencere", null, (_, _) => Set("mini", !_settings.Mini));
        menu.Items.Add("Ada", null, (_, _) => Set("island", !_settings.Island));
        menu.Items.Add("Çıkış", null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMain(); };
        _tray.BalloonTipClicked += (_, _) => ShowMain();
    }

    // Tepside başlarken pencere hiç gösterilmez, WebView2 de ilk açılışa kadar yüklenmez.
    protected override void SetVisibleCore(bool value)
    {
        if (!_begun)
        {
            _begun = true;
            if (!IsHandleCreated) CreateHandle();
            Begin();
        }
        base.SetVisibleCore(value && _mayShow);
    }

    void Begin()
    {
        Post("app", new { type = "app", version = Application.ProductVersion.Split('+')[0] });
        if (_smoke is not null) { _settings.Mini = _settings.Island = _settings.Report = true; _settings.IslandSmall = ["cpuLoad", "mem", "fps"]; _settings.IslandBig = [.. _settings.IslandBig, "fps", "cpuClock", "memGb", "free:C:", "netUp"]; _ = SmokeAsync(_smoke); }
        ApplySettings();
        PostReports();
        new Thread(SensorLoop) { IsBackground = true, Name = "Sensors" }.Start();
        new Thread(BatteryLoop) { IsBackground = true, Name = "Batteries" }.Start();
        _ = Task.Run(() => { _devices = Inventory.Collect(); Post("inventory", new { type = "inventory", devices = _devices }); });
        _ = UpdateLoop();
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Ui(ShowMain), null, -1, false);
    }

    void ShowMain()
    {
        if (_quitting) return;
        _mayShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void Quit()
    {
        Shutdown();
        Application.ExitThread();
    }

    void Shutdown()
    {
        if (_quitting) return;
        _quitting = true;
        _games.Stop();
        _stop.Cancel();
        _batteryNow.Set();
        _tray.Visible = false;
        _tray.Dispose();
        _extra.Stop();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, 4); // koyu başlık çubuğu
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try { await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Settings.DataFolder)); }
        catch (Exception ex)
        {
            if (_smoke is not null) { File.WriteAllText(_smoke + ".error.txt", ex.ToString()); Environment.Exit(1); }
            MessageBox.Show($"Arayüz açılamadı. Microsoft Edge WebView2 kurulu olmayabilir.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Quit();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, a) => a.Cancel = !a.Uri.StartsWith($"https://{Host}/");
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.WebMessageReceived += (_, a) => OnMessage(a.TryGetWebMessageAsString());
        core.Navigate($"https://{Host}/index.html");
    }

    void OnMessage(string message)
    {
        var parts = message.Split(':', 3);
        switch (parts[0])
        {
            case "ready":
                _pageReady = true;
                foreach (var json in _state.Values) _web.CoreWebView2.PostWebMessageAsJson(json);
                // Yönetici izni penceresi bilgisayar açılırken değil, uygulama görününce sorulur.
                if (_extraStarted) break;
                _extraStarted = true;
                if (_smoke is not null) _extra.Enable();
                _extra.Apply(_settings.WantsFps);
                break;
            case "check": _ = _updater.CheckAsync(); break;
            case "extras-on": _extra.Enable(); break;
            case "fps-retry": _extra.Apply(_settings.WantsFps, true); break;
            case "item": SetItem(message.Split(':', 4)); break;
            case "island-screen": _settings.IslandScreen = message.Split(':', 2)[1]; ApplySettings(); break;
            case "fan-name" when parts.Length == 3 && int.TryParse(parts[1], out var fan) && fan is >= 0 and < 10: SetFanName(fan, parts[2]); break;
            case "extras-off": _extra.Disable(); break;
            case "install": _ = _updater.InstallAsync(); break;
            case "repo": Process.Start(new ProcessStartInfo(Updater.Repo) { UseShellExecute = true }); break;
            case "set" when parts.Length == 3: Set(parts[1], parts[2] == "1"); break;
            case "game-add" when parts.Length > 1: AddGame(string.Join(':', parts[1..])); break;
            case "game-remove" when parts.Length > 1: _settings.Games.Remove(parts[1]); ApplySettings(); break;
            case "reports-clear": _games.Clear(); break;
        }
    }

    void Set(string name, bool on)
    {
        switch (name)
        {
            case "tray": _settings.Tray = on; break;
            case "mini": _settings.Mini = on; break;
            case "island": _settings.Island = on; break;
            case "islandHide": _settings.IslandHide = on; break;
            case "islandHideFullscreen": _settings.IslandHideFullscreen = on; break;
            case "battery": _settings.Battery = on; _batteryNow.Set(); break;
            case "report": _settings.Report = on; if (!on) _games.Stop(); break;
            case "autostart": Log.Try("Windows ile açılma", 0, () => { Settings.Autostart = on; return 0; }); break;
        }
        ApplySettings();
    }

    // Biçim: item:<liste>:<0|1>:<değer anahtarı>
    void SetItem(string[] p)
    {
        if (p.Length != 4) return;
        List<string> Change(List<string> list, int max) =>
            p[2] != "1" ? [.. list.Where(k => k != p[3])] : list.Contains(p[3]) || list.Count >= max ? list : [.. list, p[3]];
        switch (p[1])
        {
            case "mini": _settings.MiniItems = Change(_settings.MiniItems, 40); break;
            case "small": _settings.IslandSmall = Change(_settings.IslandSmall, 3); break;
            case "big": _settings.IslandBig = Change(_settings.IslandBig, 40); break;
        }
        ApplySettings();
    }

    void SetFanName(int fan, string name)
    {
        name = name.Trim();
        var names = new Dictionary<int, string>(_settings.FanNames);
        if (name.Length == 0) names.Remove(fan); else names[fan] = name[..Math.Min(24, name.Length)];
        _settings.FanNames = names;
        ApplySettings();
    }

    void AddGame(string name)
    {
        name = name.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length is 0 or > 80 || _settings.Games.Count >= 50 || _settings.Games.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        _settings.Games = [.. _settings.Games, name]; // tarama başka iş parçacığında sürdüğü için liste yerinde değiştirilmez
        ApplySettings();
    }

    void ApplySettings()
    {
        _settings.Save();
        _tray.Visible = _settings.Tray;
        if (_settings.Mini && _mini is null)
        {
            _mini = new MiniWindow(_settings, ShowMain, () => Set("mini", false));
            _mini.Show();
        }
        else if (!_settings.Mini && _mini is not null)
        {
            _mini.Dispose();
            _mini = null;
        }
        if (_settings.Island && _island is null)
        {
            _island = new Island(_settings, ShowMain, () => Set("island", false));
            _island.Show();
        }
        else if (!_settings.Island && _island is not null)
        {
            _island.Dispose();
            _island = null;
        }
        _layoutChanged = true;
        if (_extraStarted) _extra.Apply(_settings.WantsFps);
        Post("settings", new { type = "settings", _settings.Tray, _settings.Mini, _settings.Report, _settings.Battery, autostart = Log.Try("Windows ile açılma", false, () => Settings.Autostart), _settings.Games,
            _settings.MiniItems, _settings.Island, _settings.IslandSmall, _settings.IslandBig, _settings.IslandHide, _settings.IslandHideFullscreen, fanNames = _settings.FanNames.ToDictionary(x => x.Key.ToString(), x => x.Value),
            islandScreen = _settings.IslandScreen ?? Screen.PrimaryScreen?.DeviceName, screens = Screen.AllScreens.Select((s, i) => new { id = s.DeviceName, name = $"Monitör {i + 1}, {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? ", ana" : "")}" }) });
    }

    void SensorLoop()
    {
        using var hub = new SensorHub(() => _extra.Current);
        hub.Read(); // hız sayaçları ilk okumada boştur
        for (var tick = 0; !_stop.Token.WaitHandle.WaitOne(1000); tick++)
        {
            try
            {
                var sample = hub.Read();
                var key = KeyValues.From(sample) with { Fps = ForegroundFps() };
                if (_settings.Report)
                {
                    if (tick % 5 == 0) _games.Scan(GameTracker.RunningProcesses(), _settings.Games, Environment.TickCount64 + Epoch);
                    _games.Add(key, Environment.TickCount64 + Epoch);
                }
                Post("sample", new { type = "sample", data = sample });
                var catalog = WidgetData.Catalog(sample, key, _batteries, i => _devices.Find(d => d.Kind == "disk" && d.Index == i)?.Name ?? $"Disk {i}", _settings.FanName);
                PostCatalog(catalog);
                var (mini, small, big) = (WidgetData.Cells(catalog, _settings.MiniItems), WidgetData.Cells(catalog, _settings.IslandSmall), WidgetData.Cells(catalog, _settings.IslandBig));
                var changed = _layoutChanged;
                _layoutChanged = false;
                var now = tick;
                Ui(() =>
                {
                    _mini?.Set(mini, changed);
                    _island?.Set(small, big, changed);
                    if (now % 3 != 0) return;
                    _mini?.KeepOnTop();
                    _island?.KeepOnTop();
                    _tray.Text = TrayText(key);
                });
            }
            catch (Exception e) { Log.Error("Örnekleme", e); }
        }
    }

    // Ayarlar sayfası seçilebilir değerlerin listesini buradan alır; yalnızca liste değişince gönderilir.
    void PostCatalog(List<WidgetItem> catalog)
    {
        var items = catalog.Select(i => new { i.Key, i.Name, i.Note, group = i.Group.Split(':')[0] }).ToList();
        var json = JsonSerializer.Serialize(items, Program.Json);
        if (json == _catalog) return;
        _catalog = json;
        Post("widgets", new { type = "widgets", items });
    }

    double? ForegroundFps()
    {
        if (_extra.Fps is not { } fps) return null;
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return fps.TryGetValue(pid, out var v) && v >= 1 ? v : null;
    }

    // Saat ayarı değişse de süreler bozulmasın diye açılıştaki fark sabit tutulur.
    static readonly long Epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Environment.TickCount64;

    static string TrayText(KeyValues v) =>
        "Kanko PC Hardware" + (v.GpuTemp is { } g ? $"\nEkran kartı {g:0} °C" : "") + (v.CpuTemp is { } c ? $"\nİşlemci {c:0} °C" : $"\nİşlemci %{v.CpuLoad:0}");

    void BatteryLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var devices = _settings.Battery ? Log.Try("Piller", [], Batteries.Read) : [];
            _batteries = devices;
            Post("battery", new { type = "battery", devices });
            // Uyuyan cihaz uyanınca değer çabuk gelsin; yanıt varken cihazı boşuna meşgul etme.
            _batteryNow.WaitOne(TimeSpan.FromSeconds(devices.Any(d => !d.Online) ? 30 : 120));
        }
    }

    void OnGame(GameReport? finished)
    {
        PostReports();
        if (finished is null) return;
        Ui(() => { if (_settings.Tray && !_quitting) _tray.ShowBalloonTip(8000, $"{finished.Game} raporu", GameTracker.Summary(finished), ToolTipIcon.None); });
    }

    void PostReports() => Post("reports", new { type = "reports", active = _games.Active, items = _games.Reports });

    async Task UpdateLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            await _updater.CheckAsync();
            try { await Task.Delay(TimeSpan.FromHours(4), _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Otomatik test: tepside başlar, sonra pencereyi açar, sayfaların yazılarını ve görüntüsünü kaydeder.</summary>
    async Task SmokeAsync(string file)
    {
        await Task.Delay(4000);
        ShowMain();
        await Task.Delay(40000);
        async Task<string> Text() => JsonSerializer.Deserialize<string>(await _web.CoreWebView2.ExecuteScriptAsync("document.body.innerText"))!;
        using (var f = File.Create(file))
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
        var text = await Text();
        await _web.CoreWebView2.ExecuteScriptAsync("open('settings')");
        await Task.Delay(1500);
        File.WriteAllText(file + ".txt", text + "\n----\n" + await Text());
        void Save(Overlay? o, string name) => o?.LastFrame?.Save(Path.Combine(Path.GetDirectoryName(file)!, name));
        _settings.IslandHideFullscreen = false;
        foreach (var o in new Overlay?[] { _mini, _island }) if (o is not null) { o.KeepFrames = true; o.Redraw(); }
        Save(_mini, "mini.png");
        Save(_island, "ada-kucuk.png");
        if (_island is not null) { _island.ForceOpen = true; await Task.Delay(1500); Save(_island, "ada-buyuk.png"); }
        Quit();
    }

    void Post(string type, object message)
    {
        var json = JsonSerializer.Serialize(message, message.GetType(), Program.Json);
        if (type != "sample") _state[type] = json;
        Ui(() => { if (_pageReady) _web.CoreWebView2?.PostWebMessageAsJson(json); });
    }

    void Ui(Action action)
    {
        if (_quitting || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!_quitting && !IsDisposed) action(); }); }
        catch (InvalidOperationException) { } // pencere bu arada kapandı
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && _settings.Tray && !_quitting)
        {
            e.Cancel = true;
            Hide();
            if (!_settings.TrayHintShown)
            {
                _settings.TrayHintShown = true;
                _settings.Save();
                _tray.ShowBalloonTip(6000, "Kanko arka planda çalışıyor", "Tamamen kapatmak için tepsideki simgeye sağ tıklayıp Çıkış'ı seç.", ToolTipIcon.None);
            }
        }
        else Shutdown();
        base.OnFormClosing(e);
    }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
