#if WINDOWS
using System.Windows.Forms;

namespace PhoneBox.Agent;

internal sealed class WindowsScreenNative : IScreenNative
{
    private Form? _host;

    public IReadOnlyList<(string Device, bool Ddc)> Power(bool on) =>
        Screen.AllScreens.Select(s => (s.DeviceName, WindowsDeckNative.Power(s, on))).ToArray();

    // a black window stands in for a monitor without DDC/CI, which stays lit but shows nothing
    public void Cover(IReadOnlyList<string> devices)
    {
        Uncover();
        var screens = Screen.AllScreens.Where(s => devices.Contains(s.DeviceName)).ToArray();
        if (screens.Length == 0) return;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var forms = screens.Select(s => new Form
            {
                FormBorderStyle = FormBorderStyle.None, BackColor = Color.Black, TopMost = true, ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Bounds = s.Bounds,
            }).ToArray();
            foreach (var form in forms) form.Show();
            _host = forms[0];
            ready.Set();
            Application.Run();
            foreach (var form in forms) form.Dispose();
        }) { IsBackground = true, Name = "screen covers" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    public void Uncover()
    {
        if (Interlocked.Exchange(ref _host, null) is { } host)
            try { host.BeginInvoke(Application.ExitThread); } catch (InvalidOperationException) { }
    }

    public void DisplayOff() => Shortcuts.MonitorPower(2);

    public void DisplayOn()
    {
        Shortcuts.MonitorPower(-1);
        // SC_MONITORPOWER -1 is ignored on some PCs; input always wakes the display
        KeySender.NudgeInput();
    }
}
#endif
