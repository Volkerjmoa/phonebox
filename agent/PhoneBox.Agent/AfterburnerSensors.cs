using System.Buffers.Binary;
#if WINDOWS
using System.IO.MemoryMappedFiles;
#endif

namespace PhoneBox.Agent;

/// <summary>
/// CPU temperature and package power from MSI Afterburner's monitoring shared memory ("MAHMSharedMemory", the source
/// RivaTuner's overlay shows as well). Used on Windows when LibreHardwareMonitor's web server is not running.
/// </summary>
internal static class AfterburnerSensors
{
    internal const uint Signature = 0x4D41484D;    // 'MAHM'; 0xDEAD while Afterburner shuts down
    internal const uint SupportedMajor = 2;        // v2.x: the layout below; another major version may move the fields
    internal const int NameLength = 260;           // MAX_PATH
    internal const int DataOffset = 5 * NameLength; // after name, units, localized name, localized units and format
    internal const int MinEntrySize = DataOffset + 24; // data, min, max, flags, gpu, source id
    internal const uint SrcCpuTemp = 0x80;         // MONITORING_SOURCE_ID_CPU_TEMPERATURE
    internal const uint SrcCpuPower = 0x100;       // MONITORING_SOURCE_ID_CPU_POWER
    internal const uint WholeCpu = 0xFFFFFFFF;     // an entry for the whole CPU rather than one core

#if WINDOWS
    private const string MapName = "MAHMSharedMemory";

    /// <summary>The current readings, or nulls when Afterburner is not running.</summary>
    public static (double? Temp, double? Power) Read()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            var size = (int)Math.Min(view.Length, 4 * 1024 * 1024);
            var bytes = new byte[size];
            view.ReadExactly(bytes);
            return Parse(bytes);
        }
        catch
        {
            return (null, null); // not running, or no access
        }
    }
#endif

    /// <summary>
    /// Reads a copy of the shared memory: the hottest CPU temperature entry (Afterburner reports one per core, and a
    /// whole-CPU one in some versions) and the whole-CPU power. Nulls for a layout it does not know.
    /// </summary>
    internal static (double? Temp, double? Power) Parse(ReadOnlySpan<byte> mem)
    {
        if (mem.Length < 32) return (null, null);
        if (U32(mem, 0) != Signature || U32(mem, 4) >> 16 != SupportedMajor) return (null, null);
        var headerSize = U32(mem, 8);
        var count = U32(mem, 12);
        var entrySize = U32(mem, 16);
        if (count > 1024 || entrySize < MinEntrySize || headerSize < 32) return (null, null);
        if (headerSize + (long)count * entrySize > mem.Length) return (null, null);

        double? temp = null, power = null;
        for (var i = 0; i < count; i++)
        {
            var o = (int)(headerSize + i * entrySize) + DataOffset;
            var value = BinaryPrimitives.ReadSingleLittleEndian(mem[o..]);
            var gpu = U32(mem, o + 16);
            var src = U32(mem, o + 20);
            if (!float.IsFinite(value)) continue; // FLT_MAX marks "no data" and fails the ranges below as well
            if (src == SrcCpuTemp && value is > 0 and < 150)
                temp = Math.Max(temp ?? 0, value);
            else if (src == SrcCpuPower && gpu == WholeCpu && value is > 0 and < 1000)
                power = value;
        }
        return (temp is { } t ? Math.Round(t, 1) : null, power is { } p ? Math.Round(p, 1) : null);
    }

    private static uint U32(ReadOnlySpan<byte> mem, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(mem[offset..]);
}
