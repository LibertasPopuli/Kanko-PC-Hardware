using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kanko.Sensors;

/// <summary>Disk sıcaklığını Windows'un kendi sorgusuyla okur; disk yalnızca bilgi için, erişim hakkı istemeden açılır.</summary>
static class DiskTemperature
{
    const uint QueryProperty = 0x2D1400;
    const int DeviceTemperatureProperty = 52;
    static readonly Dictionary<int, (long At, int? Value)> Cache = [];

    public static int? Read(int index)
    {
        // Sıcaklık yavaş değişir; diski her saniye meşgul etme.
        if (Cache.TryGetValue(index, out var c) && Environment.TickCount64 - c.At < 5000) return c.Value;
        var value = Log.Try<int?>($"Disk {index} sıcaklığı", null, () => Query(index));
        Cache[index] = (Environment.TickCount64, value);
        return value;
    }

    static int? Query(int index)
    {
        using var disk = CreateFileW($@"\\.\PhysicalDrive{index}", 0, 3, 0, 3, 0, 0);
        if (disk.IsInvalid) return null;
        var input = new byte[12];
        BitConverter.TryWriteBytes(input, DeviceTemperatureProperty);
        var output = new byte[512];
        if (!DeviceIoControl(disk, QueryProperty, input, input.Length, output, output.Length, out var n, 0) || n < 28) return null;
        if (BitConverter.ToUInt16(output, 12) == 0) return null;
        int t = BitConverter.ToInt16(output, 26);
        return t is > 0 and < 150 ? t : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);
}
