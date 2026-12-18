namespace PhoneBox.Agent;

/// <summary>
/// Manages the lifecycle of WorkBuddy edition contexts. Created at agent startup
/// based on the edition detector's output, and provides access to all available
/// contexts for the rest of the agent.
/// </summary>
public sealed class WorkBuddyEditionContextManager
{
    private readonly List<WorkBuddyEditionContext> _contexts = [];

    /// <summary>All available contexts (one per detected edition).</summary>
    public IReadOnlyList<WorkBuddyEditionContext> Contexts => _contexts;

    /// <summary>Get the context for a specific edition, or null if not available.</summary>
    public WorkBuddyEditionContext? For(WorkBuddyEdition edition) =>
        _contexts.Find(c => c.Edition == edition);

    /// <summary>Whether a specific edition is available.</summary>
    public bool IsAvailable(WorkBuddyEdition edition) => For(edition)?.Available == true;

    /// <summary>
    /// Create contexts from the editions detected on this computer.
    /// </summary>
    public static WorkBuddyEditionContextManager FromDetection(IReadOnlySet<WorkBuddyEdition> editions)
    {
        var mgr = new WorkBuddyEditionContextManager();
        foreach (var edition in editions)
        {
            var resolver = edition switch
            {
                WorkBuddyEdition.Cn => (IConfigPathResolver)new CnConfigPathResolver(),
                WorkBuddyEdition.Ai => new AiConfigPathResolver(),
                _ => throw new ArgumentOutOfRangeException(nameof(edition)),
            };
            mgr._contexts.Add(new WorkBuddyEditionContext(edition, resolver, available: true));
        }
        return mgr;
    }

    /// <summary>
    /// Create contexts for all editions unconditionally (useful when the caller
    /// wants to probe both regardless of detection, e.g. in settings).
    /// </summary>
    public static WorkBuddyEditionContextManager AllEditions()
    {
        var mgr = new WorkBuddyEditionContextManager();
        mgr._contexts.Add(new WorkBuddyEditionContext(WorkBuddyEdition.Cn, new CnConfigPathResolver(), available: true));
        mgr._contexts.Add(new WorkBuddyEditionContext(WorkBuddyEdition.Ai, new AiConfigPathResolver(), available: true));
        return mgr;
    }
}
