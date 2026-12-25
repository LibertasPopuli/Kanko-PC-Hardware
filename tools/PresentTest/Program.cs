using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

// Saniyede 50 kare gönderir; ekran kartı olmayan makinede de çalışsın diye yazılımsal WARP kullanır.
using var form = new Form { Text = "PresentTest", ClientSize = new Size(320, 200) };
form.Show();
var desc = new SwapChainDescription
{
    BufferCount = 2, BufferDescription = new ModeDescription(320, 200, Format.B8G8R8A8_UNorm), BufferUsage = Usage.RenderTargetOutput,
    OutputWindow = form.Handle, SampleDescription = new SampleDescription(1, 0), SwapEffect = SwapEffect.FlipDiscard, Windowed = true,
};
D3D11.D3D11CreateDeviceAndSwapChain(null, DriverType.Warp, DeviceCreationFlags.None, [FeatureLevel.Level_11_0], desc, out var chain, out _, out _, out _).CheckError();
var clock = Stopwatch.StartNew();
for (var n = 1; clock.Elapsed < TimeSpan.FromSeconds(25); n++)
{
    chain!.Present(0, PresentFlags.None);
    if (n == 50 && args.Length > 0) File.WriteAllText(args[0], clock.Elapsed.ToString()); // ölçüm başlayabilir
    Application.DoEvents();
    while (clock.Elapsed.TotalSeconds < n / 50.0) Thread.Sleep(1);
}
