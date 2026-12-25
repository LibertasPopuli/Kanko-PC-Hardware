using Velopack;
using Velopack.Sources;

namespace Kanko;

record UpdateState(string Type, string State, string? Version = null, int Progress = 0, string? Message = null);

/// <summary>GitHub sürümlerini denetler. İndirme ve kurulum yalnızca kullanıcı düğmeye basınca başlar.</summary>
sealed class Updater(Action<UpdateState> report, Action beforeRestart)
{
    public const string Repo = "https://github.com/LibertasPopuli/Kanko-PC-Hardware";
    readonly UpdateManager _manager = new(new GithubSource(Repo, null, false));
    readonly SemaphoreSlim _busy = new(1, 1);
    UpdateInfo? _available;

    public async Task CheckAsync()
    {
        if (!_manager.IsInstalled)
        {
            report(new("update", "dev", Message: "Güncellemeler yalnızca kurulum dosyasıyla kurulan sürümde çalışır."));
            return;
        }
        if (!await _busy.WaitAsync(0)) return;
        try
        {
            report(new("update", "checking"));
            _available = await _manager.CheckForUpdatesAsync();
            report(_available is null
                ? new("update", "current")
                : new("update", "available", _available.TargetFullRelease.Version.ToString()));
        }
        catch (Exception e)
        {
            Log.Error("Güncelleme denetimi", e);
            report(new("update", "error", Message: "Güncelleme denetlenemedi. İnternet bağlantını kontrol edip tekrar dene."));
        }
        finally { _busy.Release(); }
    }

    public async Task InstallAsync()
    {
        if (_available is not { } update || !await _busy.WaitAsync(0)) return;
        var version = update.TargetFullRelease.Version.ToString();
        try
        {
            report(new("update", "downloading", version));
            await _manager.DownloadUpdatesAsync(update, p => report(new("update", "downloading", version, p)));
            beforeRestart(); // yardımcı süreç dosyaları kilitli tutmasın
            _manager.ApplyUpdatesAndRestart(update);
        }
        catch (Exception e)
        {
            Log.Error("Güncelleme kurulumu", e);
            report(new("update", "available", version, Message: "Güncelleme indirilemedi. Tekrar deneyebilirsin."));
        }
        finally { _busy.Release(); }
    }
}
