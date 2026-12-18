namespace PhoneBox.Agent;

/// <summary>
/// Which app a process belongs to, for the Processes widget's "Group by app". Pure functions on the executable's path
/// (and, on Windows, its product name), so every platform's rule is testable on any machine.
/// </summary>
public static class ProcessApps
{
    /// <summary>Starts the name of an app row, so it can never be taken for a process name.</summary>
    public const string Prefix = "app:";

    /// <summary>
    /// The app's name, or null when the process does not belong to one (the caller then keeps the process name).
    /// A path with a drive or a UNC prefix is a Windows path; anything else is read the macOS way (Linux is not grouped).
    /// </summary>
    public static string? AppName(string? path, string? product) =>
        string.IsNullOrWhiteSpace(path) ? null
        : IsWindowsPath(path) ? WindowsApp(path, product)
        : MacApp(path);

    /// <summary>macOS: the outermost <c>.app</c> bundle, so a helper bundle nested inside Chrome counts as Chrome.</summary>
    public static string? MacApp(string? path)
    {
        if (path is null) return null;
        foreach (var part in path.Split('/'))
            if (part.Length > 4 && part.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return part[..^4];
        return null;
    }

    /// <summary>
    /// Windows: the product name from the file's version info, else the program's folder (the one under Program Files
    /// when there is one). Programs inside the Windows folder are the system's, not an app: they stay one row per process.
    /// </summary>
    public static string? WindowsApp(string? path, string? product)
    {
        if (path is null) return null;
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        if (parts[1].Equals("Windows", StringComparison.OrdinalIgnoreCase)) return null;
        product = product?.Trim();
        if (!string.IsNullOrEmpty(product) && product.Length <= 60) return product;
        var program = Array.FindIndex(parts, p => p.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase));
        // the folder right under Program Files (or Program Files (x86)), unless the program sits directly in it
        var folder = program >= 0 && program + 2 < parts.Length ? parts[program + 1] : parts[^2];
        return folder.Length > 0 && !folder.EndsWith(':') ? folder : null;
    }

    private static bool IsWindowsPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 2 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));

    public static bool IsApp(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);
}
