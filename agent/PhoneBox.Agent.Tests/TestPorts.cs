using System.Net;
using System.Net.Sockets;

/// <summary>Starts HTTP fixtures while holding the allocation lock, with bounded retries for external port races.</summary>
static class TestPorts
{
    private static readonly Lock Gate = new();
    private static readonly HashSet<int> Issued = [];

    // A free loopback port nobody in this run has been given. A probe is closed at once, and Windows readily hands the
    // port it just closed to the next probe, so late in a long run the same issued port could come back on every try
    // (#1653: 32 picks, not one listener started). A probe whose port was already issued therefore stays open in `held`
    // until the caller is done picking, and the next probe gets another port.
    private static int Pick(List<TcpListener> held)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            if (Issued.Add(port))
            {
                probe.Stop();
                return port;
            }
            held.Add(probe);
        }
        throw new IOException("Could not find a distinct free local port after 32 attempts");
    }

    private static void Release(List<TcpListener> held)
    {
        foreach (var probe in held) probe.Stop();
    }

    /// <summary>A free loopback port nobody else in this test run has been given, for a fixture that binds it itself (an MQTT broker).</summary>
    public static int Reserve()
    {
        lock (Gate)
        {
            var held = new List<TcpListener>();
            try { return Pick(held); }
            finally { Release(held); }
        }
    }

    public static HttpListener Listen()
    {
        lock (Gate)
        {
            var held = new List<TcpListener>();
            try
            {
                HttpListenerException? last = null;
                for (var attempt = 0; attempt < 32; attempt++)
                {
                    int port;
                    try { port = Pick(held); }
                    // no fresh port left after a listener failed to start: that refusal says more than the count
                    catch (IOException) when (last is not null)
                    {
                        throw new IOException("Could not find a distinct local port after an HTTP test listener failed to start", last);
                    }
                    var listener = new HttpListener();
                    listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    try { listener.Start(); return listener; }
                    // the port went to something else between Pick() and Start(): any failure to start tries another one.
                    // macOS's managed listener reports "Address already in use" with a code none of 48, 98, 10048 or 183
                    catch (HttpListenerException ex)
                    {
                        last = ex;
                        try { listener.Close(); } catch (HttpListenerException) { }
                    }
                }
                // the last refusal goes along, so a listener that can never start (access denied) still says why
                throw new IOException("Could not bind a distinct local HTTP test listener after 32 attempts", last);
            }
            finally { Release(held); }
        }
    }
}
