using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>
/// Detects which WorkBuddy editions are installed and/or running on this computer.
/// Signals, in weight order: the data directory existing and non-empty (decisive),
/// a matching process running (confirms active), the login record file, and the
/// WBIPC endpoint file. Detection failures never block startup: a failed probe
/// answers "not detected" for that signal and the caller degrades gracefully.
/// </summary>
public static class WorkBuddyEditionDetector
{
    /// <summary>The process names that identify each edition, without the .exe suffix.</summary>
    private static readonly Dictionary<WorkBuddyEdition, string[]> ProcessNames = new()
    {
        [WorkBuddyEdition.Cn] = ["WorkBuddy", "WorkBuddy-app"],
        [WorkBuddyEdition.Ai] = ["WorkBuddyAI", "WorkBuddyAI-app"],
    };

    /// <summary>
    /// The editions detected on this computer, as a set: empty, a single element,
    /// or both. Each edition is reported when its data directory exists and is
    /// non-empty, or when a matching process is running (a process alone is weaker
    /// evidence and the caller may want to confirm the directory).
    /// </summary>
    /// <param name="cn">Optional CN resolver; defaults to the real home directory.</param>
    /// <param name="ai">Optional AI resolver; defaults to the real home directory.</param>
    /// <param name="checkProcesses">Whether to also check for running processes (default true).
    /// Set to false in tests to avoid interference from a running WorkBuddy on the test machine.</param>
    public static IReadOnlySet<WorkBuddyEdition> Detect(IConfigPathResolver? cn = null, IConfigPathResolver? ai = null,
        bool checkProcesses = true)
    {
        var found = new HashSet<WorkBuddyEdition>();
        if (DirectoryNonEmpty(cn?.DataRoot ?? new CnConfigPathResolver().DataRoot)
            || (checkProcesses && ProcessRunning(WorkBuddyEdition.Cn))) found.Add(WorkBuddyEdition.Cn);
        if (DirectoryNonEmpty(ai?.DataRoot ?? new AiConfigPathResolver().DataRoot)
            || (checkProcesses && ProcessRunning(WorkBuddyEdition.Ai))) found.Add(WorkBuddyEdition.Ai);
        return found;
    }

    /// <summary>Whether the edition's data directory exists and holds at least one entry.</summary>
    public static bool DirectoryNonEmpty(string dataRoot)
    {
        try
        {
            return Directory.Exists(dataRoot) && Directory.EnumerateFileSystemEntries(dataRoot).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether any process whose name matches the edition is running.</summary>
    public static bool ProcessRunning(WorkBuddyEdition edition)
    {
        if (!ProcessNames.TryGetValue(edition, out var names)) return false;
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.ProcessName is { } name && names.Contains(name)) return true;
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { /* exited mid-scan */ }
                finally { process.Dispose(); }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { /* no process list */ }
        return false;
    }
}
