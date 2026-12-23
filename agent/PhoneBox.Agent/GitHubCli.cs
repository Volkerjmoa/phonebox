using System.Diagnostics;
using System.Text;

namespace PhoneBox.Agent;

internal sealed record GhRun(int ExitCode, string Output, string Error);

internal static class GitHubCli
{
    private static readonly UTF8Encoding GhEncoding = new(encoderShouldEmitUTF8Identifier: false);

    internal static async Task<GhRun> RunAsync(string[] args, CancellationToken ct)
    {
        var start = new ProcessStartInfo("gh")
        {
            StandardOutputEncoding = GhEncoding,
            StandardErrorEncoding = GhEncoding
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ToolProcess.RunAsync(start, TimeSpan.FromSeconds(20), ct);
        return new GhRun(result.ExitCode, result.Output, result.Error);
    }
}
