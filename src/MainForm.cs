using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kanko.Clip;
using Kanko.Documents;
using Kanko.Sensors;
using Kanko.Widgets;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Kanko;

sealed class MainForm : Form
{
    const string Host = "kanko.app";
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(22, 19, 16) };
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
    readonly ClipStore _clips;
    readonly ConvertDesk _desk;
    // Office gibi programlar tek kopyada birkaç bildirim gönderir; son bildirimden biraz sonra bir kez okunur.
    readonly System.Windows.Forms.Timer _clipTimer = new() { Interval = 120 };
    int _clipTries;
    bool _clipListening;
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
        _clips = new(_smoke is null ? Path.Combine(Settings.DataFolder, "pano") : smoke + ".pano", OnClips);
        _desk = new(_settings, PrintPdf, OnConvert);
        _clipTimer.Tick += (_, _) => { _clipTimer.Stop(); if (!_clips.Capture() && ++_clipTries < 8) _clipTimer.Start(); };
        _games = new(Path.Combine(Settings.DataFolder, "reports.json"), OnGame);
        Text = "Kanko PC Hardware";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        BackColor = Color.FromArgb(22, 19, 16);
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
        if (_smoke is not null) { _settings.FirstRun = false; _settings.SeenVersion = Version; _settings.Mini = _settings.Island = _settings.Report = true; _settings.IslandHideFullscreen = false; _settings.IslandSmall = ["cpuLoad", "mem", "fps"]; _settings.Clip = true; _settings.ClipPaused = false; _settings.Pages = [new("genel", "Genel", [.. _settings.IslandBig, "fps", "cpuClock", "memGb", "free:C:", "netUp"])]; _settings.ClipPageAdded = false; _settings.ConvertFolder = Path.Combine(Path.GetDirectoryName(_smoke)!, "donusen"); _settings.MiniItems = [.. _settings.MiniItems, "clip", "convert"]; _ = SmokeAsync(_smoke); }
        PostApp();
        ApplySettings();
        PostReports();
        _clips.Expire(_settings.ClipDays);
        OnClips();
        OnConvert();
        new Thread(SensorLoop) { IsBackground = true, Name = "Sensors" }.Start();
        new Thread(BatteryLoop) { IsBackground = true, Name = "Batteries" }.Start();
        _ = Task.Run(() => { _devices = Inventory.Collect(); Post("inventory", new { type = "inventory", devices = _devices }); });
        _ = UpdateLoop();
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Ui(ShowMain), null, -1, false);
    }

    static string Version => Application.ProductVersion.Split('+')[0];
    void PostApp() => Post("app", new { type = "app", version = Version, first = _settings.FirstRun, seen = _settings.SeenVersion });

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
        _clipTimer.Stop();
        if (_clipListening) RemoveClipboardFormatListener(Handle);
        _clips.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _extra.Stop();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, 4); // koyu başlık çubuğu
        var side = 0x0D0F11; // menüyle aynı renk (BGR); Windows 10 yok sayar
        DwmSetWindowAttribute(Handle, 35, ref side, 4);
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
        core.WebMessageReceived += (_, a) => OnMessage(a.TryGetWebMessageAsString(), a.AdditionalObjects);
        core.Navigate($"https://{Host}/index.html");
    }

    void OnMessage(string message, IReadOnlyList<object>? objects = null)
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
            case "seen": (_settings.FirstRun, _settings.SeenVersion) = (false, Version); _settings.Save(); PostApp(); break;
            case "check": _ = _updater.CheckAsync(); break;
            case "extras-on": _extra.Enable(); break;
            case "fps-retry": _extra.Apply(_settings.WantsFps, true); break;
            case "item": SetItem(message.Split(':', 4)); break;
            case "island-screen": _settings.IslandScreen = message.Split(':', 2)[1]; ApplySettings(); break;
            case "fan-name" when parts.Length == 3 && int.TryParse(parts[1], out var fan) && fan is >= 0 and < 10: SetFanName(fan, parts[2]); break;
            case "page-add": _settings.AddPage("Yeni sayfa"); ApplySettings(); break;
            case "page-name" when parts.Length == 3: _settings.RenamePage(parts[1], parts[2]); ApplySettings(); break;
            case "page-move" when parts.Length == 3: _settings.MovePage(parts[1], parts[2] == "1" ? 1 : -1); ApplySettings(); break;
            case "page-remove" when parts.Length == 2: _settings.RemovePage(parts[1]); ApplySettings(); break;
            case "clip-copy" when parts.Length == 2: Post("clipCopied", new { type = "clipCopied", id = parts[1], ok = _clips.Copy(parts[1]) }); break;
            case "clip-pin" when parts.Length == 3: _clips.Pin(parts[1], parts[2] == "1"); break;
            case "clip-delete" when parts.Length == 2: _clips.Remove(parts[1]); break;
            case "clip-clear": _clips.Clear(); break;
            case "clip-days" when parts.Length == 2 && int.TryParse(parts[1], out var days) && days is >= 1 and <= 365: _settings.ClipDays = days; _clips.Expire(days); ApplySettings(); break;
            case "clip-find": { var q = message.Split(':', 2)[^1]; Post("clipFound", new { type = "clipFound", query = q, ids = _clips.Find(q) }); break; }
            case "conv-drop": _desk.Add((objects ?? []).OfType<CoreWebView2File>().Select(f => f.Path).Where(p => p.Length > 0)); break;
            case "conv-pick": PickFiles(this); break;
            case "conv-clear": _desk.Clear(); break;
            case "conv-remove" when parts.Length == 2 && int.TryParse(parts[1], out var at): _desk.Remove(at); break;
            case "conv-up" when parts.Length == 2 && int.TryParse(parts[1], out var up): _desk.Up(up); break;
            case "conv-run" when parts.Length == 2: _ = _desk.Run(parts[1]); break;
            case "conv-open" when parts.Length == 2: _desk.Open(parts[1]); break;
            case "conv-show" when parts.Length == 2: _desk.Show(parts[1]); break;
            case "conv-folder-open": _desk.OpenFolder(); break;
            case "conv-folder": PickFolder(); break;
            case "conv-mb" when parts.Length == 2:
                if (double.TryParse(parts[1].Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var mb) && mb is >= 0.1 and <= 500) { _settings.ConvertMb = Math.Round(mb, 2); _settings.Save(); }
                OnConvert();
                break;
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
            case "clip":
                _settings.Clip = on;
                _settings.ClipPaused = false;
                // İlk açılışta adaya hazır bir Pano sayfası koy; kullanıcı silerse bir daha eklenmez.
                if (on && !_settings.ClipPageAdded)
                {
                    _settings.ClipPageAdded = true;
                    if (!_settings.Pages.Any(p => p.Items.Contains(WidgetData.Clip))) _settings.AddPage("Pano", WidgetData.Clip);
                }
                break;
            case "clipPaused": _settings.ClipPaused = on; break;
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
            case var l when l.StartsWith("page-"): _settings.Pages = [.. _settings.Pages.Select(q => "page-" + q.Id == l ? q with { Items = Change(q.Items, 40) } : q)]; break;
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
        ListenClipboard(_settings.Clip && !_settings.ClipPaused);
        if (_settings.Mini && _mini is null)
        {
            _mini = new MiniWindow(_settings, _clips, _desk, () => PickFiles(null), ShowMain, () => Set("mini", false));
            _mini.Show();
        }
        else if (!_settings.Mini && _mini is not null)
        {
            _mini.Dispose();
            _mini = null;
        }
        if (_settings.Island && _island is null)
        {
            _island = new Island(_settings, _clips, _desk, () => PickFiles(null), ShowMain, () => Set("island", false));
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
            _settings.MiniItems, _settings.Island, _settings.IslandSmall, _settings.Pages, Settings.MaxPages, _settings.Clip, _settings.ClipPaused, _settings.ClipDays, _settings.IslandHide, _settings.IslandHideFullscreen, fanNames = _settings.FanNames.ToDictionary(x => x.Key.ToString(), x => x.Value),
            islandScreen = _settings.IslandScreen ?? Screen.PrimaryScreen?.DeviceName, screens = Screen.AllScreens.Select((s, i) => new { id = s.DeviceName, name = $"Monitör {i + 1}, {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? ", ana" : "")}" }) });
    }

    void ListenClipboard(bool on)
    {
        if (on == _clipListening) return;
        if (on) AddClipboardFormatListener(Handle); else { RemoveClipboardFormatListener(Handle); _clipTimer.Stop(); }
        _clipListening = on;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x031D && _clipListening) { _clipTries = 0; _clipTimer.Stop(); _clipTimer.Start(); } // WM_CLIPBOARDUPDATE
        base.WndProc(ref m);
    }

    void OnClips()
    {
        Post("clips", new { type = "clips", items = _clips.Items.Select(i => new { i.Id, i.Kind, text = i.Kind == "image" ? i.Label : ClipStore.Cut(i.Text, 600), i.Time, i.Pinned, i.Thumb }) });
        _mini?.Redraw();
        _island?.Redraw();
    }

    void OnConvert()
    {
        Post("convert", _desk.State);
        _mini?.Redraw();
        _island?.Redraw();
    }

    /// <summary>Adadan ya da mini pencereden çağrılınca sahibi yoktur; pencere arkada kalmasın diye görünmez bir üst pencere kullanılır.</summary>
    void PickFiles(Form? owner)
    {
        if (_desk.Busy) return;
        using var dialog = new OpenFileDialog { Title = "Dönüştürülecek dosyaları seç", Filter = Converter.Filter, Multiselect = true };
        using var top = owner is null ? new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, Size = new Size(1, 1), Opacity = 0, TopMost = true } : null;
        top?.Show();
        top?.Activate();
        if (dialog.ShowDialog(owner ?? top) == DialogResult.OK) _desk.Add(dialog.FileNames);
    }

    void PickFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Dönüştürülen dosyalar nereye kaydedilsin?", UseDescriptionForTitle = true, InitialDirectory = _desk.Folder };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.ConvertFolder = dialog.SelectedPath;
        _settings.Save();
        OnConvert();
    }

    /// <summary>Belgeyi görünmeyen ayrı bir tarayıcı alanında PDF'e yazdırır. Sayfa bellekten verilir, internete çıkamaz.</summary>
    async Task<byte[]> PrintPdf(string html)
    {
        const string address = "https://belge.kanko/";
        var environment = await CoreWebView2Environment.CreateAsync(null, Settings.DataFolder);
        var controller = await environment.CreateCoreWebView2ControllerAsync(Handle);
        try
        {
            controller.IsVisible = false;
            controller.Bounds = new Rectangle(0, 0, 1200, 900);
            var core = controller.CoreWebView2;
            var page = System.Text.Encoding.UTF8.GetBytes(html);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, a) => a.Response = a.Request.Uri == address
                ? environment.CreateWebResourceResponse(new MemoryStream(page), 200, "OK", "Content-Type: text/html; charset=utf-8")
                : a.Request.Uri.StartsWith("data:") ? null : environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            core.NavigationStarting += (_, a) => a.Cancel = a.Uri != address;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, a) => loaded.TrySetResult(a.IsSuccess);
            core.Navigate(address);
            if (!await loaded.Task.WaitAsync(TimeSpan.FromMinutes(1))) throw new ConvertException("PDF hazırlanamadı.");
            var answer = await core.CallDevToolsProtocolMethodAsync("Page.printToPDF", """{"preferCSSPageSize":true,"printBackground":true}""").WaitAsync(TimeSpan.FromMinutes(3));
            using var json = JsonDocument.Parse(answer);
            return json.RootElement.GetProperty("data").GetBytesFromBase64();
        }
        catch (TimeoutException) { throw new ConvertException("PDF hazırlanırken yanıt alınamadı."); }
        finally { controller.Close(); }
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
                var (mini, small) = (WidgetData.Cells(catalog, _settings.MiniItems), WidgetData.Cells(catalog, _settings.IslandSmall));
                var pages = _settings.Pages.Select(p => new PageView(p.Id, p.Name, WidgetData.Cells(catalog, p.Items), p.Items.Contains(WidgetData.Clip), p.Items.Contains(WidgetData.Convert))).ToList();
                var changed = _layoutChanged;
                _layoutChanged = false;
                var now = tick;
                Ui(() =>
                {
                    _mini?.Set(mini, changed);
                    _island?.Set(small, pages, changed);
                    if (now % 600 == 599) _clips.Expire(_settings.ClipDays);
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
        // Pano: yazı, link, resim kaydedilmeli; parola yöneticisi işareti taşıyan kaydedilmemeli.
        async Task Put(DataObject d) { Clipboard.SetDataObject(d, true, 10, 100); await Task.Delay(700); }
        Set("clip", true);
        await Put(new DataObject(DataFormats.UnicodeText, "Sayın müvekkil,\r\nduruşma günü 14 Ocak saat 10.30"));
        await Put(new DataObject(DataFormats.UnicodeText, "https://github.com/LibertasPopuli/Kanko-PC-Hardware"));
        var hidden = new DataObject(DataFormats.UnicodeText, "GIZLI-PAROLA");
        hidden.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([0, 0, 0, 0]));
        await Put(hidden);
        hidden = new DataObject(DataFormats.UnicodeText, "GIZLI-PAROLA-2");
        hidden.SetData("CanIncludeInClipboardHistory", new MemoryStream([0, 0, 0, 0]));
        await Put(hidden);
        using (var picture = new Bitmap(320, 200))
        {
            using (var g = Graphics.FromImage(picture)) { g.Clear(Color.SteelBlue); g.FillEllipse(Brushes.Gold, 110, 50, 100, 100); }
            var d = new DataObject(); d.SetImage(picture);
            await Put(d);
        }
        if (_clips.Items.LastOrDefault() is { } first) { _clips.Pin(first.Id, true); _clips.Copy(first.Id); await Task.Delay(700); }
        var clipLog = string.Join("|", _clips.Items.Select(i => $"{i.Kind}:{i.Label}:{i.Pinned}")) + "\nPANO GERI: " + Clipboard.GetText().ReplaceLineEndings(" / ");
        await Task.Delay(36000);
        async Task<string> Text() => JsonSerializer.Deserialize<string>(await _web.CoreWebView2.ExecuteScriptAsync("document.body.innerText"))!;
        using (var f = File.Create(file))
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
        async Task Shot(string name)
        {
            using var full = new MemoryStream();
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, full);
            using var page = Image.FromStream(full);
            using var small = new Bitmap(page, page.Width * 2 / 3, page.Height * 2 / 3); // günlüğe sığsın
            small.Save(Path.Combine(Path.GetDirectoryName(file)!, name), System.Drawing.Imaging.ImageFormat.Jpeg);
        }
        async Task<string> Visit(string script, string? shot = null)
        {
            await _web.CoreWebView2.ExecuteScriptAsync(script);
            await Task.Delay(1300);
            if (shot is not null) await Shot(shot);
            return "\n---- " + script + "\n" + await Text();
        }
        // Karşılama ekranları: düğmeler doğru sayfaya götürmeli, sürüm görüldü diye kaydedilmeli.
        _settings.SeenVersion = "1.6.0";
        var welcome = await Visit("app.seen = '1.6.0'; welcome()", "yenilik.png");
        welcome += await Visit("document.getElementById('w-first').click()");
        welcome += $"\nGORULDU={_settings.SeenVersion == Version}";
        welcome += await Visit("app.first = true; welcome()") + await Visit("document.getElementById('w-first').click()", "kilavuz.png");
        File.WriteAllText(file + ".karsilama.txt", welcome);
        var text = await Visit("open('home')", "ana.png") + await Visit("open('hw')", "donanim.png") + await Visit("open('cpu')") + await Visit("open('sensors')");
        foreach (var tab in new[] { "general", "devices", "tools", "windows" }) text += await Visit($"goSettings('{tab}')", tab == "windows" ? "ayarlar.png" : null);
        File.WriteAllText(file + ".pano.txt", "PANO: " + clipLog);
        File.WriteAllText(file + ".txt", text);
        void Save(Overlay? o, string name) => o?.LastFrame?.Save(Path.Combine(Path.GetDirectoryName(file)!, name));
        foreach (var o in new Overlay?[] { _mini, _island }) if (o is not null) { o.KeepFrames = true; o.Redraw(); }
        Save(_mini, "mini.png");
        Save(_island, "ada-kucuk.png");
        if (_island is not null) { _island.ForceOpen = true; await Task.Delay(1500); Save(_island, "ada-buyuk.png"); _island.ShowPage(1); await Task.Delay(1200); Save(_island, "ada-pano.png"); }
        if (_island is not null) File.WriteAllText(file + ".fare.txt", "FARE: " + await MouseTest(_island));
        await _web.CoreWebView2.ExecuteScriptAsync("open('clip')");
        await Task.Delay(1500);
        await Shot("pano-sayfasi.png");
        if (_island is not null) File.WriteAllText(file + ".donusum.txt", "DONUSUM: " + await ConvertTest(_island, Path.GetDirectoryName(file)!));
        Quit();
    }

    /// <summary>Otomatik test: gerçek fareyle adaya dosya sürükler, düğmeye basar, sonra bütün belge türlerini dener.</summary>
    async Task<string> ConvertTest(Island island, string folder)
    {
        // Günlüğe sığsın diye küçültülür.
        void Small(Image page, float scale, string name) { using (page) { using var small = new Bitmap(page, (int)(page.Width * scale), (int)(page.Height * scale)); small.Save(Path.Combine(folder, name), System.Drawing.Imaging.ImageFormat.Jpeg); } }
        void Save(Overlay o, string name) { o.Redraw(); o.LastFrame?.Save(Path.Combine(folder, name)); }
        var log = "";
        island.ForceOpen = false;
        _settings.AddPage("Dönüştür", WidgetData.Convert);
        ApplySettings();
        await Task.Delay(1500);
        var source = Path.Combine(folder, "dilekçe örneği.udf");
        File.WriteAllBytes(source, Udf.Write(Program.SampleDoc()));
        var screen = Screen.PrimaryScreen!.Bounds;
        using (var from = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(screen.Left + 20, screen.Bottom - 320, 200, 200), TopMost = true, FormBorderStyle = FormBorderStyle.None })
        {
            var dropped = DragDropEffects.None;
            from.MouseDown += (_, _) => dropped = from.DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { source }), DragDropEffects.Copy);
            from.Show();
            await Task.Delay(500);
            await Task.Run(async () =>
            {
                async Task Go(int x, int y, int wait) { Cursor.Position = new Point(x, y); mouse_event(0x0001, 1, 0, 0, 0); await Task.Delay(wait); }
                await Go(screen.Left + 120, screen.Bottom - 220, 300);
                mouse_event(0x0002, 0, 0, 0, 0);
                await Task.Delay(400);
                for (var i = 1; i <= 10; i++) await Go(screen.Left + 120 + (screen.Width / 2 - 120) * i / 10, screen.Bottom - 220 - (screen.Height - 220) * i / 10, 30);
                await Go(screen.Left + screen.Width / 2, screen.Top, 900);
                await Go(screen.Left + screen.Width / 2, screen.Top + 60, 700);
                BeginInvoke(() => Save(island, "ada-birak.png"));
                await Task.Delay(300);
                mouse_event(0x0004, 0, 0, 0, 0);
                await Task.Delay(700);
            });
            log += $"suruklendi={dropped == DragDropEffects.Copy && _desk.Files.Count == 1}";
        }
        Save(island, "ada-secenek.png");
        if (_mini is not null) Save(_mini, "mini-secenek.png");
        async Task<bool> Finish() { for (var i = 0; i < 200 && _desk.Busy; i++) await Task.Delay(100); return !_desk.Busy; }
        Cursor.Position = island.HitCenter("conv:pdf");
        await Task.Delay(200);
        mouse_event(0x0002, 0, 0, 0, 0); mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(200);
        log += $" tiklandi={await Finish() && _desk.Results.Count == 1}";
        Save(island, "ada-hazir.png");
        async Task<string?> Make(string target, params string[] files)
        {
            _desk.Clear();
            _desk.Add(files);
            await _desk.Run(target);
            var r = _desk.Results[0].Result;
            log += $"\n{Path.GetExtension(files[0])} -> {target}: {Path.GetFileName(r.Output) ?? "HATA " + r.Error} | {r.Note}";
            return r.Output;
        }
        var pdf = _desk.Results.FirstOrDefault().Result?.Output ?? "yok";
        var docx = await Make("docx", source) ?? "yok";
        var fromWord = await Make("pdf", docx) ?? "yok";
        var text = await Make("txt", fromWord);
        await Make("udf", docx);
        await Make("docx", pdf);
        await Make("merge", pdf, source, docx);
        if (await Make("jpg", pdf) is { } pages) Small(Image.FromFile(Directory.GetFiles(pages).Order().First()), .42f, "belge.png");
        log += "\nMETIN: " + (text is null ? "" : File.ReadAllText(text).ReplaceLineEndings(" / ").Replace('\f', ' '));
        _desk.Clear();
        _desk.Add([pdf, docx]);
        ShowMain();
        await _web.CoreWebView2.ExecuteScriptAsync("open('convert')");
        await Task.Delay(1200);
        using var full = new MemoryStream();
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, full);
        Small(Image.FromStream(full), .66f, "donustur-sayfasi.png");
        return log;
    }

    /// <summary>Otomatik test: gerçek fareyle adayı açar, tekerlekle sayfa değiştirir, pano satırına tıklar.</summary>
    async Task<string> MouseTest(Island island)
    {
        island.ForceOpen = false;
        var screen = Screen.PrimaryScreen!.Bounds;
        Cursor.Position = new Point(screen.Left + 5, screen.Bottom - 200);
        await Task.Delay(1000);
        var closed = !island.IsOpen;
        _settings.LastPage = _settings.Pages[0].Id;
        Cursor.Position = new Point(screen.Left + screen.Width / 2, screen.Top);
        await Task.Delay(900);
        var opened = island.IsOpen;
        Cursor.Position = new Point(screen.Left + screen.Width / 2, screen.Top + 60);
        await Task.Delay(200);
        mouse_event(0x0800, 0, 0, -120, 0);
        await Task.Delay(900);
        var wheel = _settings.LastPage == _settings.Pages[1].Id && island.IsOpen;
        Clipboard.SetText("baska");
        await Task.Delay(700);
        var row = island.HitCenter("clip:" + _clips.Items.First(i => i.Kind == "link").Id);
        Cursor.Position = row;
        await Task.Delay(200);
        mouse_event(0x0002, 0, 0, 0, 0); mouse_event(0x0004, 0, 0, 0, 0);
        await Task.Delay(500);
        var click = Clipboard.GetText().StartsWith("https://github.com/");
        Cursor.Position = new Point(screen.Left + 5, screen.Bottom - 200);
        await Task.Delay(1000);
        return $"kapali={closed} acildi={opened} tekerlek={wheel} tiklama={click} kapandi={!island.IsOpen}";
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

    [DllImport("user32.dll")] static extern void mouse_event(int flags, int x, int y, int data, nint extra);
    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(nint window);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
