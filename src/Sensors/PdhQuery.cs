using System.Runtime.InteropServices;

namespace Kanko.Sensors;

/// <summary>
/// Windows başarım sayaçları. İngilizce sayaç adları kullanılır, böylece Türkçe Windows'ta da çalışır.
/// </summary>
sealed class PdhQuery : IDisposable
{
    const uint FormatDouble = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;
    readonly nint _query;

    public PdhQuery()
    {
        var r = PdhOpenQueryW(null, 0, out _query);
        if (r != 0) throw new InvalidOperationException($"PdhOpenQuery 0x{r:X}");
    }

    public nint Add(string path)
    {
        var r = PdhAddEnglishCounterW(_query, path, 0, out var counter);
        if (r != 0) Log.Error("Sayaç", new InvalidOperationException($"{path} 0x{r:X}"));
        return r == 0 ? counter : 0;
    }

    public void Collect() => PdhCollectQueryData(_query);

    public unsafe Dictionary<string, double> Values(nint counter)
    {
        var result = new Dictionary<string, double>();
        if (counter == 0) return result;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, FormatDouble | NoCap, ref size, out _, 0) != MoreData) return result;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble | NoCap, ref size, out var count, buffer) != 0) return result;
            var items = (Item*)buffer;
            for (var i = 0; i < count; i++)
                if (items[i].Status is 0 or 1 && Marshal.PtrToStringUni(items[i].Name) is { } name)
                    result[name] = items[i].Value;
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    public void Dispose() => PdhCloseQuery(_query);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Item
    {
        [FieldOffset(0)] public nint Name;
        [FieldOffset(8)] public uint Status;
        [FieldOffset(16)] public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
}
