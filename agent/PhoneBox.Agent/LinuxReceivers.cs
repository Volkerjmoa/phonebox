using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

internal static class LinuxReceivers
{
    internal enum Model { Vxe, Aula, Cyclone }

    internal static Model? Identify(string id, ReadOnlySpan<byte> descriptor) => id switch
    {
        "0003:0000373B:00001085" when descriptor.IndexOf(new byte[] { 6, 2, 255, 9, 2, 161, 1, 133, 8 }) >= 0 => Model.Vxe,
        "0003:00003554:0000FA09" when descriptor is [6, 2, 255, 9, 2, 161, 1, 133, 19, ..] => Model.Aula,
        "0003:00003537:0000100B" when descriptor.IndexOf(new byte[] { 0x85, 0x0f, 9, 0x22 }) >= 0 => Model.Cyclone,
        _ => null
    };

    internal static void Scan(List<DeviceBattery> devices)
    {
        const string root = "/sys/class/hidraw";
        if (!Directory.Exists(root)) return;
        foreach (var path in Directory.GetDirectories(root, "hidraw*"))
        {
            try
            {
                var id = File.ReadLines(path + "/device/uevent").FirstOrDefault(s => s.StartsWith("HID_ID="));
                // sysfs advertises a 4096-byte file even when the descriptor is shorter.
                using var descriptor = File.OpenRead(path + "/device/report_descriptor");
                var bytes = new byte[4096];
                int length = descriptor.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                if (id == null || Identify(id[7..], bytes.AsSpan(0, length)) is not Model model)
                    continue;
                using var handle = File.OpenHandle("/dev/" + Path.GetFileName(path), FileMode.Open,
                    FileAccess.ReadWrite, FileShare.ReadWrite);
                if (model != Model.Cyclone && Query(handle, model, true, out _) is not > 0) continue;
                if (Query(handle, model, false, out var charging) is not int level) continue;
                devices.Add(model switch
                {
                    Model.Vxe => new("VXE R1", level, "mouse", charging),
                    Model.Aula => new("AULA F75", level, "keyboard", null),
                    _ => new("GameSir Cyclone 2", level, "controller", charging)
                });
            }
            catch (IOException) { } // Receiver unplugged during enumeration.
            catch (UnauthorizedAccessException) { } // No local hidraw permission.
        }
    }

    internal static byte[] Request(Model model, bool online)
    {
        var frame = new byte[model switch { Model.Vxe => 17, Model.Aula => 20, _ => 64 }];
        switch (model)
        {
            case Model.Vxe:
                frame[0] = 8;
                frame[1] = online ? (byte)3 : (byte)4;
                frame[^1] = (byte)(0x55 - frame[0] - frame[1]);
                break;
            case Model.Aula:
                frame[0] = 0x13;
                frame[1] = online ? (byte)7 : (byte)0x4a;
                frame[2] = 1;
                frame[^1] = (byte)(frame[0] + frame[1] + 1);
                break;
            default:
                frame[0] = 0x0f;
                frame[1] = 3;
                break;
        }
        return frame;
    }

    internal static int? Decode(Model model, bool online, ReadOnlySpan<byte> data)
    {
        int sum = 0;
        foreach (byte b in data) sum += b;
        int level = model switch
        {
            Model.Vxe when data.Length == 17 && data[0] == 8 && data[1] == (online ? 3 : 4)
                && (sum & 255) == 0x55 => data[6],
            Model.Aula when data.Length == 20 && data[0] == 0x13 && data[1] == (online ? 7 : 0x4a)
                && data[2] is > 0 and < 128 && data[3] == 0 && (data[4] & 15) is > 0 and <= 14
                && ((sum - data[^1]) & 255) == data[^1] => data[5],
            Model.Cyclone when data.Length == 64 && data[0] == 0x12 => data[36],
            _ => -1
        };
        return level is >= 0 and <= 100 ? level : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Descriptor; public short Events, Returned; }

    [DllImport("libc")]
    private static extern int poll(ref PollFd fd, nuint count, int timeout);

    [DllImport("libc")]
    private static extern nint read(SafeFileHandle fd, [Out] byte[] data, nuint length);

    [DllImport("libc")]
    private static extern nint write(SafeFileHandle fd, byte[] data, nuint length);

    private static int? Query(SafeFileHandle handle, Model model, bool online, out bool? charging)
    {
        charging = null;
        var request = Request(model, online);
        if (write(handle, request, (nuint)request.Length) != request.Length) return null;
        var fd = new PollFd { Descriptor = handle.DangerousGetHandle().ToInt32(), Events = 1 };
        var buffer = new byte[128];
        var deadline = Environment.TickCount64 + 500;
        while (true)
        {
            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) break;
            if (poll(ref fd, 1, (int)remaining) <= 0 || (fd.Returned & 1) == 0) break;
            int count = (int)read(handle, buffer, (nuint)buffer.Length);
            if (count <= 0) break;
            if (Decode(model, online, buffer.AsSpan(0, count)) is not int level) continue;
            charging = model switch
            {
                Model.Vxe => buffer[7] != 0 && level < 100,
                Model.Cyclone => buffer[35] != 0,
                _ => null
            };
            return level;
        }
        return null;
    }
}
