using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// Settings › Phone connection › reconnect when the computer starts (#1825): a phone that stays plugged in takes the port
/// of a computer that is still starting for a wall charger, and then only charges until the cable is plugged in again.
/// adb cannot reach it then, so the agent starts a small script on the phone (phone-usb-reconnect.sh) each time the phone
/// connects; the script outlives the connection and makes the phone detect the port again. It ends when the phone
/// restarts, or here when the setting is turned off.
/// </summary>
public sealed partial class AdbReverse
{
    private const string UsbScriptPath = "/data/local/tmp/phonebox-usb.sh";
    private const string UsbScriptPid = "/data/local/tmp/phonebox-usb.pid";
    private const string UsbScriptLog = "/data/local/tmp/phonebox-usb.log";
    /// <summary>Android 9: the first whose "dumpsys usb" names its USB-C ports the way the script reads them.</summary>
    internal const int UsbReconnectSdk = 28;

    private static readonly Lazy<(string Text, string Version)> UsbScript = new(() =>
    {
        using var reader = new StreamReader(AppPaths.Resource("phone-usb-reconnect.sh")!);
        var text = reader.ReadToEnd().ReplaceLineEndings("\n"); // the phone's shell stops at a carriage return
        return (text, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12]);
    });
    internal static string UsbScriptText => UsbScript.Value.Text;
    internal static string UsbScriptVersion => UsbScript.Value.Version;

    private readonly HashSet<string> _usbScriptAsked = []; // phones already asked since they connected (rounds only)
    // phones the script was started on (StableIdOf): it outlives this agent, so turning the setting off must still find it
    private readonly string _usbScriptsPath = Path.Combine(cfg.DataDir, "usb-reconnect.json");
    private HashSet<string>? _usbScripts;
    private HashSet<string> UsbScripts => _usbScripts ??= LoadUsbScripts();

    /// <summary>Starts the script on each phone on USB that does not run this version of it yet, once per connection.</summary>
    /// <returns>False when adb did not answer in time.</returns>
    private async Task<bool> StartUsbReconnectAsync(string adb, string[] devices, HashSet<string> unreachable, CancellationToken ct)
    {
        if (!cfg.Get().Usb.Reconnect) { _usbScriptAsked.Clear(); return true; }
        var answered = true;
        foreach (var d in devices.Where(d => !AgentConfig.IsNetworkSerial(d) && !_usbScriptAsked.Contains(d) && !_missingApp.Contains(d) && !unreachable.Contains(d)))
        {
            if (!_sdk.TryGetValue(d, out var sdk)) continue; // not read yet: next round
            _usbScriptAsked.Add(d);                          // also when it fails: asked again when the phone reconnects
            if (sdk < UsbReconnectSdk)
            {
                log.LogInformation("{Device}: reconnecting when the computer starts needs Android 9 or later", d);
                continue;
            }
            try
            {
                var running = await Adb(adb, ["-s", d, "shell", $"cat /proc/$(cat {UsbScriptPid})/cmdline"], ct, anyExit: true);
                if (running.Contains(UsbScriptVersion, StringComparison.Ordinal)) { RememberUsbScript(d); continue; }
                RememberUsbScript(d); // before it starts: an agent that stops right now still knows the phone has it
                await Adb(adb, ["-s", d, "shell", $"cat > {UsbScriptPath}.new && mv {UsbScriptPath}.new {UsbScriptPath} && (setsid nohup sh {UsbScriptPath} {UsbScriptVersion} >/dev/null 2>&1 </dev/null &)"],
                    ct, stdin: UsbScriptText);
                log.LogInformation("{Device}: started the script that reconnects USB when the computer starts", d);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                log.LogWarning("{Device}: could not start the script that reconnects USB ({Message})", d, ex.Message);
                if (ex is TimeoutException) answered = false;
            }
        }
        return answered;
    }

    /// <summary>Stops the script on each attached phone that has it and should not: the setting is off, or the phone is no longer used.</summary>
    /// <returns>False when adb did not answer in time.</returns>
    private async Task<bool> StopUsbReconnectAsync(string adb, string[] devices, CancellationToken ct)
    {
        var on = cfg.Get().Usb.Reconnect;
        var answered = true;
        foreach (var d in _all.Where(d => !AgentConfig.IsNetworkSerial(d) && UsbScripts.Contains(StableIdOf(d)) && !(on && devices.Contains(d))))
        {
            try
            {
                // the process id may have gone to another program since: only the script itself is stopped
                await Adb(adb, ["-s", d, "shell", $"grep -q phonebox-usb.sh /proc/$(cat {UsbScriptPid})/cmdline && kill $(cat {UsbScriptPid}) && cmd power set-wakelock release PARTIAL_WAKE_LOCK; "
                    + $"rm -f {UsbScriptPath} {UsbScriptPath}.new {UsbScriptPid} {UsbScriptLog}"], ct);
                UsbScripts.Remove(StableIdOf(d));
                SaveUsbScripts();
                log.LogInformation("{Device}: stopped the script that reconnects USB", d);
            }
            catch (IOException) { } // tried again next round
            catch (TimeoutException) { answered = false; }
        }
        return answered;
    }

    private void RememberUsbScript(string device)
    {
        if (UsbScripts.Add(StableIdOf(device))) SaveUsbScripts();
    }

    private HashSet<string> LoadUsbScripts()
    {
        if (!File.Exists(_usbScriptsPath)) return [];
        try { return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_usbScriptsPath)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log.LogWarning("could not read usb-reconnect.json ({Message})", ex.Message);
            return [];
        }
    }

    private void SaveUsbScripts()
    {
        try { AppPaths.WriteAllTextPrivate(_usbScriptsPath, JsonSerializer.Serialize(UsbScripts)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("could not save usb-reconnect.json ({Message})", ex.Message);
        }
    }
}
