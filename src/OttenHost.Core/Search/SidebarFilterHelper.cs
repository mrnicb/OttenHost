namespace OttenHost.Core.Search;

/// <summary>
/// Case-insensitive live filter helper for the sidebar server list.
/// </summary>
public static class SidebarFilterHelper
{
    public static bool Matches(string? serverName, string? gameDisplayName, string? gameShortName, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var needle = query.Trim();
        return ContainsIgnoreCase(serverName, needle)
            || ContainsIgnoreCase(gameDisplayName, needle)
            || ContainsIgnoreCase(gameShortName, needle);
    }

    private static bool ContainsIgnoreCase(string? haystack, string needle)
        => !string.IsNullOrEmpty(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
