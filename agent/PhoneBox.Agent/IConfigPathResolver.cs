namespace PhoneBox.Agent;

/// <summary>
/// Abstracts the config root directory for a WorkBuddy edition, so every reader
/// resolves paths under ~/.workbuddy (CN) or ~/.workbuddy-ai (AI) through one
/// interface instead of hard-coding the root.
/// </summary>
public interface IConfigPathResolver
{
    /// <summary>The edition this resolver targets.</summary>
    WorkBuddyEdition Edition { get; }

    /// <summary>The root data directory (~/.workbuddy or ~/.workbuddy-ai).</summary>
    string DataRoot { get; }

    // ── Concrete paths ──

    string SettingsPath { get; }
    string DbPath { get; }
    string SessionsRoot { get; }
    string TasksRoot { get; }
    string TeamsRoot { get; }
    string ProjectsRoot { get; }
    string ChangesIndexRoot { get; }
    string AlwaysAllowPath { get; }
    string WorkspaceNamesPath { get; }
    string WbipcEndpointPath { get; }
    string LoginInfoPath { get; }
    string ModelUsagePath { get; }

    // ── Dynamic paths (contain variable segments) ──

    /// <summary>The sidebar snapshot under a per-user uuid folder, or a fallback path.</summary>
    string SidebarSnapshotPath(string uuidDir);
}
