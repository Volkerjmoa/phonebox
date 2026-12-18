namespace PhoneBox.Agent;

/// <summary>
/// A WorkBuddy edition: its config folder under the user home and the prefix its session ids carry.
/// The two editions differ only in these two values, so one small type replaces a family of resolvers.
/// Cn is the default everywhere, which keeps single-edition behaviour unchanged.
/// </summary>
/// <param name="Id">A stable key for the edition (cn / global), used in caches and logs.</param>
/// <param name="Folder">The config folder under the user home (.workbuddy / .workbuddy-ai).</param>
/// <param name="IdPrefix">The prefix on sessions read from this edition (workbuddy: / workbuddy-ai:).</param>
public sealed record WorkBuddyEdition(string Id, string Folder, string IdPrefix)
{
    /// <summary>中国版 — data root ~/.workbuddy.</summary>
    public static readonly WorkBuddyEdition Cn = new("cn", ".workbuddy", "workbuddy:");

    /// <summary>国际版 — data root ~/.workbuddy-ai.</summary>
    public static readonly WorkBuddyEdition Global = new("global", ".workbuddy-ai", "workbuddy-ai:");

    /// <summary>The edition this one is not: the registry a shared-projects transcript
    /// is checked against, and the cache slot that must not answer for this one.</summary>
    public WorkBuddyEdition Other => ReferenceEquals(this, Cn) ? Global : Cn;
}
