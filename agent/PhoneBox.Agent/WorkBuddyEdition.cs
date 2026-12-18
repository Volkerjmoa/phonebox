namespace PhoneBox.Agent;

/// <summary>
/// Which WorkBuddy edition a path or context belongs to.
/// </summary>
public enum WorkBuddyEdition
{
    /// <summary>国内版 — data root is ~/.workbuddy</summary>
    Cn,
    /// <summary>国际版 — data root is ~/.workbuddy-ai</summary>
    Ai,
}
