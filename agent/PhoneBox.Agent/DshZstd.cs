using System.Text;
using ZstdSharp;

namespace PhoneBox.Agent;

/// <summary>
/// Reads one zstd frame out of a DSH session log. DSH appends a frame per flush, so the newest events are at the end:
/// a log too large to read whole can still be read from its last frame, which is what keeps a big session's state and
/// conversation current instead of reporting whatever the beginning said.
/// </summary>
internal static class DshZstd
{
    /// <summary>The zstd frame magic, in the order the bytes appear in a file.</summary>
    private static readonly byte[] Magic = [0x28, 0xB5, 0x2F, 0xFD];

    /// <summary>How much decompressed text one read keeps; a session log's events are far smaller.</summary>
    internal const int MaxChars = 8 * 1024 * 1024;

    /// <summary>
    /// Decompress from <paramref name="offset"/> (a frame boundary) to the end of the file, keeping at most
    /// <paramref name="maxChars"/> characters. A frame still being written throws, as a truncated stream does.
    /// </summary>
    internal static string Read(FileStream file, long offset, int maxChars = MaxChars)
    {
        file.Position = offset;
        using var zstd = new DecompressionStream(file);
        var buffer = new byte[maxChars];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = zstd.Read(buffer, total, buffer.Length - total)) > 0) total += read;
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>The first frame boundary at or after <paramref name="from"/>, or -1 when the window has none.</summary>
    internal static long FrameStartAtOrAfter(FileStream file, long from)
    {
        if (from < 0) from = 0;
        file.Position = from;
        var window = new byte[Math.Min(1 << 20, Math.Max(4, file.Length - from))];
        var got = file.Read(window, 0, window.Length);
        for (var i = 0; i + Magic.Length <= got; i++)
        {
            var match = true;
            for (var j = 0; j < Magic.Length; j++)
                if (window[i + j] != Magic[j]) { match = false; break; }
            if (match) return from + i;
        }
        return -1;
    }
}
