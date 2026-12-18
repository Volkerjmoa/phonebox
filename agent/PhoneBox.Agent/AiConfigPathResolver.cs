namespace PhoneBox.Agent;

/// <summary>
/// Resolves WorkBuddy 国际版 paths under ~/.workbuddy-ai.
/// </summary>
public sealed class AiConfigPathResolver : IConfigPathResolver
{
    private readonly string _home;

    public AiConfigPathResolver(string? homeDir = null)
    {
        _home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public WorkBuddyEdition Edition => WorkBuddyEdition.Ai;
    public string DataRoot => Path.Combine(_home, ".workbuddy-ai");
    public string SettingsPath => Path.Combine(DataRoot, "settings.json");
    public string DbPath => Path.Combine(DataRoot, "workbuddy.db");
    public string SessionsRoot => Path.Combine(DataRoot, "sessions");
    public string TasksRoot => Path.Combine(DataRoot, "tasks");
    public string TeamsRoot => Path.Combine(DataRoot, "teams");
    public string ProjectsRoot => Path.Combine(DataRoot, "projects");
    public string ChangesIndexRoot => Path.Combine(DataRoot, "changes-index");
    public string AlwaysAllowPath => Path.Combine(DataRoot, "phonebox-always.json");
    public string WorkspaceNamesPath => Path.Combine(DataRoot, "workspace-display-names.json");
    public string WbipcEndpointPath => Path.Combine(DataRoot, "wbipc", "endpoint.json");
    public string LoginInfoPath => Path.Combine(DataRoot, "workbuddy-desktop-ai.info");
    public string ModelUsagePath => Path.Combine(DataRoot, "model-usage-transcripts.json");

    public string SidebarSnapshotPath(string uuidDir) =>
        Path.Combine(DataRoot, uuidDir, "sidebar-list-snapshot.json");
}
