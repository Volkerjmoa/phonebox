namespace PhoneBox.Agent;

/// <summary>
/// Holds the runtime state for one WorkBuddy edition. Each edition (CN / AI) gets
/// its own context with an independent path resolver and cached state. Contexts are
/// created at agent startup and released at shutdown.
/// </summary>
public sealed class WorkBuddyEditionContext
{
    /// <summary>Which edition this context represents.</summary>
    public WorkBuddyEdition Edition { get; }

    /// <summary>The path resolver for this edition's data root.</summary>
    public IConfigPathResolver Resolver { get; }

    /// <summary>Whether this edition was detected as installed and available.</summary>
    public bool Available { get; internal set; }

    public WorkBuddyEditionContext(WorkBuddyEdition edition, IConfigPathResolver resolver, bool available = false)
    {
        Edition = edition;
        Resolver = resolver;
        Available = available;
    }
}
