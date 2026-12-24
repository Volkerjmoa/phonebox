using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>Battery care switches the phone's charging, never the computer: a key that locks Windows or turns its
/// screens off must not be offered or run there (#2289).</summary>
public sealed class ChargeLockShortcutTests
{
    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "phonebox-charge-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ChargeConfig(string onCmd, string offCmd, bool enabled = true, string? onShortcut = null, string? offShortcut = null)
    {
        var cfg = new AgentConfig
        {
            Shortcuts =
            [
                new Shortcut { Id = "power-on", Label = "USB on", Cmd = onCmd },
                new Shortcut
                {
                    Id = "power-off", Label = "USB off", Cmd = offCmd,
                    Steps = offCmd == "builtin:macro" ? ["shortcut:lock"] : null,
                    Cycle = offCmd == "builtin:cycle" ? ["lock"] : null,
                },
                new Shortcut { Id = "lock", Label = "Lock", Cmd = "builtin:lock" },
            ],
            Charge = new ChargeConfig
            {
                Enabled = enabled,
                Method = "shortcuts",
                OnShortcut = onShortcut ?? "power-on",
                OffShortcut = offShortcut ?? "power-off",
            },
        };
        return JsonSerializer.Serialize(cfg, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
    }

    [Theory]
    [InlineData("builtin:lock", "power on")]
    [InlineData("builtin:monitor-off", "power on")]
    public void SaveRefusesALockingPowerOnShortcut(string cmd, string action)
    {
        var dir = NewDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            var error = store.Save(ChargeConfig(cmd, "uhubctl", onShortcut: "power-on"));
            Assert.Equal($"Battery care's {action} shortcut 'USB on' locks the computer or its screens; choose another shortcut", error);
            Assert.False(store.Get().Charge.Enabled); // the refused save left the stored settings as they were
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaveRefusesALockingPowerOffShortcut()
    {
        var dir = NewDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            var error = store.Save(ChargeConfig("uhubctl", "builtin:lock", offShortcut: "power-off"));
            Assert.Equal("Battery care's power off shortcut 'USB off' locks the computer or its screens; choose another shortcut", error);
            Assert.False(store.Get().Charge.Enabled);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("builtin:monitor-off")]
    [InlineData("builtin:macro")]
    [InlineData("builtin:cycle")]
    public void SaveRefusesALockingOffShortcutThroughAnyCommand(string cmd)
    {
        var dir = NewDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            // a macro or a cycle named on the charge slots reaches the lock key: the walk finds the key it lands on
            var json = ChargeConfig("uhubctl", cmd, offShortcut: "power-off");
            var error = store.Save(json);
            if (cmd == "builtin:macro" || cmd == "builtin:cycle")
                Assert.Equal("Battery care's power off shortcut 'Lock' locks the computer or its screens; choose another shortcut", error);
            else
                Assert.Equal("Battery care's power off shortcut 'USB off' locks the computer or its screens; choose another shortcut", error);
            Assert.False(store.Get().Charge.Enabled);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaveRefusesAToggleWhoseOffActionLocks()
    {
        var dir = NewDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            var cfg = new AgentConfig
            {
                Shortcuts = [new Shortcut { Id = "power", Label = "Hub", Cmd = "uhubctl", Toggle = true, OffCmd = "builtin:lock" }],
                Charge = new ChargeConfig { Enabled = true, Method = "shortcuts", OnShortcut = "power", OffShortcut = "power" },
            };
            var error = store.Save(JsonSerializer.Serialize(cfg, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            Assert.Equal("Battery care's power on shortcut 'Hub' locks the computer or its screens; choose another shortcut", error);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaveAcceptsPowerSwitchingShortcutsAndTurningBatteryCareOff()
    {
        var dir = NewDir();
        try
        {
            var path = Path.Combine(dir, "config.json");
            // an older agent saved a Lock key here; the settings must still let the user turn battery care off
            File.WriteAllText(path, ChargeConfig("builtin:lock", "uhubctl", onShortcut: "lock"));
            var store = new ConfigStore(path);
            Assert.Null(store.Save(ChargeConfig("builtin:lock", "uhubctl", enabled: false, onShortcut: "lock")));
            Assert.False(store.Get().Charge.Enabled);
            Assert.Null(store.Save(ChargeConfig("uhubctl", "uhubctl", onShortcut: "power-on")));
            Assert.True(store.Get().Charge.Enabled);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("builtin:lock")]
    [InlineData("builtin:monitor-off")]
    public async Task GuardRefusesAnAlreadySavedLockingShortcut(string cmd)
    {
        var dir = NewDir();
        var saved = new AgentConfig
        {
            Shortcuts =
            [
                new Shortcut { Id = "power-off", Label = "Lock", Cmd = cmd },
                new Shortcut { Id = "power-on", Label = "USB on", Cmd = "builtin:macro", Steps = ["wait:1"] },
            ],
            Charge = new ChargeConfig { Enabled = true, Method = "shortcuts", OnShortcut = "power-on", OffShortcut = "power-off" },
        };
        File.WriteAllText(Path.Combine(dir, "config.json"), JsonSerializer.Serialize(saved, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var store = new ConfigStore(Path.Combine(dir, "config.json"));
        var push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(dir, "data.json"));
        var guard = new ChargeGuard(store, new HomeAssistant(store, NullLogger<HomeAssistant>.Instance), push, new AudioControl(), NullLogger<ChargeGuard>.Instance);
        var locked = false;
        var before = Shortcuts.LockComputer;
        try
        {
            Shortcuts.LockComputer = () => locked = true;
            Assert.Equal($"shortcut 'Lock' locks the computer or turns its screens off; battery care cannot switch power with it",
                await guard.Switch(store.Get().Charge, "off"));
            Assert.False(locked);
            Assert.Null(await guard.Switch(store.Get().Charge, "on")); // a harmless power on shortcut still runs
        }
        finally
        {
            Shortcuts.LockComputer = before;
            guard.Dispose();
            ((System.Threading.Timer)typeof(PushStore).GetField("_saveTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(push)!).Dispose();
            Directory.Delete(dir, recursive: true);
        }
    }
}
