using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

internal sealed record GhRun(int ExitCode, string Output, string Error);
internal sealed record GhApiResponse(int? StatusCode, string? Body, string? Message);

internal static class GitHubCli
{
    private const int MaxApiBodyBytes = 64 * 1024;
    private static readonly UTF8Encoding GhEncoding = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex HttpStatus = new(
        @"\((?<http>HTTP)[ \t]+(?<status>[1-5][0-9]{2})\)[ \t\r]*$|^[ \t]*(?:gh:[ \t]*)?(?:(?<http>HTTP)[ \t]+)?(?<status>[1-5][0-9]{2})(?=[: \t\r]|$):?",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static async Task<GhApiResponse> ApiAsync(string host, string path, CancellationToken ct,
        Func<string[], CancellationToken, Task<GhRun>>? run = null, ToolProcess.Launcher? launch = null)
    {
        string[] args = ["api", "--hostname", host, path];
        // GitHubHosts also supplies RunAsync as its default delegate.
        if (run is not null && run != RunAsync)
            return ParseApi(await run(args, ct));

        var result = await ToolProcess.RunBoundedAsync(StartInfo(args), TimeSpan.FromSeconds(15), ct, MaxApiBodyBytes, launch);
        // Preserve the leading status delimiter, then block synthetic end-of-line matches.
        var error = result.ErrorContinuationByte is byte next ? result.Error + (char)next + "\0" : result.Error;
        return ParseApi(new GhRun(result.ExitCode, result.Output, error), result.StdoutTruncated, result.ErrorTail);
    }

    internal static GhApiResponse ParseApi(GhRun run) => ParseApi(run, stdoutTruncated: false, errorTail: null);

    private static GhApiResponse ParseApi(GhRun run, bool stdoutTruncated, string? errorTail)
    {
        var outputBytes = GhEncoding.GetByteCount(run.Output);
        if (run.ExitCode == 0)
            return new GhApiResponse(200, !stdoutTruncated && outputBytes <= MaxApiBodyBytes ? run.Output : null, null);

        static bool ExplicitStatus(Match match) => match.Groups["http"].Success;
        var prefixMatches = HttpStatus.Matches(run.Error);
        var tailMatches = errorTail is null ? null : HttpStatus.Matches(errorTail);
        var match = tailMatches?.LastOrDefault(ExplicitStatus) ?? prefixMatches.FirstOrDefault(ExplicitStatus)
            ?? tailMatches?.LastOrDefault() ?? prefixMatches.FirstOrDefault();
        int? status = match is null ? null : int.Parse(match.Groups["status"].Value);
        var separator = run.Output.Length > 0 && run.Error.Length > 0 ? "\n" : "";
        var body = !stdoutTruncated && errorTail is null &&
            GhEncoding.GetByteCount(run.Error) <= MaxApiBodyBytes - outputBytes - separator.Length
            ? run.Output + separator + run.Error
            : null;

        using var reader = new StringReader(run.Error);
        var firstLine = HttpStatus.Replace(reader.ReadLine() ?? "", "").Trim();
        if (firstLine.StartsWith("gh:", StringComparison.OrdinalIgnoreCase))
            firstLine = firstLine[3..].TrimStart();

        // Only known diagnostics may leave the raw body; stderr can contain secrets.
        var message = firstLine switch
        {
            "unauthorized: not licensed to use Copilot" or "Resource not accessible by integration" or
            "Bad credentials" or "Not Found" or "Forbidden" or "Unauthorized" or "Too Many Requests" or
            "Internal Server Error" => firstLine,
            _ => null
        };
        return new GhApiResponse(status, body, message);
    }

    internal static async Task<GhRun> RunAsync(string[] args, CancellationToken ct)
    {
        var result = await ToolProcess.RunAsync(StartInfo(args), TimeSpan.FromSeconds(20), ct);
        return new GhRun(result.ExitCode, result.Output, result.Error);
    }

    private static ProcessStartInfo StartInfo(string[] args)
    {
        var start = new ProcessStartInfo("gh")
        {
            StandardOutputEncoding = GhEncoding,
            StandardErrorEncoding = GhEncoding
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }
}
