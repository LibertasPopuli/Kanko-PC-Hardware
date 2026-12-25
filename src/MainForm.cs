using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kanko.Sensors;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Kanko;

sealed class MainForm : Form
{
    const string Host = "kanko.app";
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14, 17, 19) };
    readonly CancellationTokenSource _stop = new();
    readonly Updater _updater;
    readonly ExtraSensors _extra;
    readonly string? _smoke;
    // Kurulum klasörü güncellemede yenilendiği için veriler ayrı klasörde durur.
    static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KankoPCHardware.Data");
    bool _started;

    public MainForm(string? smoke)
    {
        _smoke = smoke;
        _extra = new(s => Post(s), DataFolder);
        _updater = new(s => Post(s), _extra.Stop);
        Text = "Kanko PC Hardware";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        BackColor = Color.FromArgb(14, 17, 19);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(900, 620);
        ClientSize = new Size(1320, 860);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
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
        try
        {
            await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, DataFolder));
        }
        catch (Exception ex)
        {
            if (_smoke is not null) { File.WriteAllText(_smoke + ".error.txt", ex.ToString()); Environment.Exit(1); }
            MessageBox.Show($"Arayüz açılamadı. Microsoft Edge WebView2 kurulu olmayabilir.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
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
        switch (message)
        {
            case "ready" when !_started:
                _started = true;
                Post(new { type = "app", version = Application.ProductVersion.Split('+')[0] });
                new Thread(SensorLoop) { IsBackground = true, Name = "Sensors" }.Start();
                _ = Task.Run(() => Post(new { type = "inventory", devices = Inventory.Collect() }));
                _ = UpdateLoop();
                if (_smoke is not null) _extra.Enable(); else _extra.StartIfEnabled();
                if (_smoke is not null) _ = SmokeAsync(_smoke);
                break;
            case "check": _ = _updater.CheckAsync(); break;
            case "extras-on": _extra.Enable(); break;
            case "extras-off": _extra.Disable(); break;
            case "install": _ = _updater.InstallAsync(); break;
            case "repo": Process.Start(new ProcessStartInfo(Updater.Repo) { UseShellExecute = true }); break;
        }
    }

    void SensorLoop()
    {
        using var hub = new SensorHub(() => _extra.Current);
        hub.Read(); // hız sayaçları ilk okumada boştur
        while (!_stop.Token.WaitHandle.WaitOne(1000))
        {
            try { Post(new { type = "sample", data = hub.Read() }); }
            catch (Exception e) { Log.Error("Örnekleme", e); }
        }
    }

    async Task UpdateLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            await _updater.CheckAsync();
            try { await Task.Delay(TimeSpan.FromHours(4), _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    async Task SmokeAsync(string file)
    {
        await Task.Delay(40000);
        using (var f = File.Create(file))
            await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
        // Boş bir pencere de "açıldı" sayılmasın: sayfadaki yazılar test tarafından denetlenir.
        File.WriteAllText(file + ".txt", JsonSerializer.Deserialize<string>(await _web.CoreWebView2.ExecuteScriptAsync("document.body.innerText")));
        Close();
    }

    void Post(object message)
    {
        if (_stop.IsCancellationRequested || !IsHandleCreated) return;
        var json = JsonSerializer.Serialize(message, message.GetType(), Program.Json);
        try { BeginInvoke(() => { if (!IsDisposed) _web.CoreWebView2?.PostWebMessageAsJson(json); }); }
        catch (InvalidOperationException) { } // pencere bu arada kapandı
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _stop.Cancel();
        _extra.Stop();
        base.OnFormClosing(e);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
