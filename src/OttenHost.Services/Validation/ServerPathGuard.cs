using OttenHost.Core.Models;

namespace OttenHost.Services.Validation;

public enum NewServerValidationStatus
{
    Ok,
    EmptyName,
    EmptyInstallDirectory,
    DuplicateName,
    InstallPathUsedByActiveProfile,
    InstallPathUsedByTrash,
    ExistingNonEmptyDirectory
}

public sealed record NewServerValidationResult(
    NewServerValidationStatus Status,
    string? ConflictingServerName = null,
    string? SuggestedUniqueDirectory = null);

/// <summary>
/// Prevents data loss from duplicate server names, overlapping install directories,
/// overwriting non-empty folders, or deleting files still referenced by another profile.
/// </summary>
public static class ServerPathGuard
{
    public static string? NormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrWhiteSpace(root) &&
                string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }
    }

    public static bool PathsOverlap(string? pathA, string? pathB)
    {
        var normA = NormalizeDirectoryPath(pathA);
        var normB = NormalizeDirectoryPath(pathB);
        if (normA is null || normB is null)
            return false;

        if (string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefixA = normA.EndsWith(Path.DirectorySeparatorChar) ? normA : normA + Path.DirectorySeparatorChar;
        var prefixB = normB.EndsWith(Path.DirectorySeparatorChar) ? normB : normB + Path.DirectorySeparatorChar;

        return normA.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase) ||
               normB.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase);
    }

    public static NewServerValidationResult ValidateNewServer(
        string? serverName,
        string? installDirectory,
        IEnumerable<ServerProfile> activeProfiles,
        IEnumerable<TrashedServerEntry>? trashedEntries = null)
    {
        var trimmedName = serverName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
            return new NewServerValidationResult(NewServerValidationStatus.EmptyName);

        var normInstall = NormalizeDirectoryPath(installDirectory);
        if (normInstall is null)
            return new NewServerValidationResult(NewServerValidationStatus.EmptyInstallDirectory);

        var activeList = activeProfiles as IReadOnlyCollection<ServerProfile> ?? activeProfiles.ToList();
        var trashList = trashedEntries is null
            ? []
            : trashedEntries as IReadOnlyCollection<TrashedServerEntry> ?? trashedEntries.ToList();

        var dupNameProfile = activeList.FirstOrDefault(p =>
            string.Equals(p.Name?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase));
        if (dupNameProfile is not null)
        {
            return new NewServerValidationResult(
                NewServerValidationStatus.DuplicateName,
                ConflictingServerName: dupNameProfile.Name);
        }

        var usedPaths = new List<string>();
        foreach (var p in activeList)
        {
            if (NormalizeDirectoryPath(p.InstallDirectory) is { } normExisting)
            {
                usedPaths.Add(normExisting);
                if (PathsOverlap(normInstall, normExisting))
                {
                    return new NewServerValidationResult(
                        NewServerValidationStatus.InstallPathUsedByActiveProfile,
                        ConflictingServerName: p.Name,
                        SuggestedUniqueDirectory: SuggestUniqueDirectory(normInstall, usedPaths));
                }
            }
        }

        foreach (var t in trashList)
        {
            if (NormalizeDirectoryPath(t.Profile.InstallDirectory) is { } normTrash)
            {
                usedPaths.Add(normTrash);
                if (PathsOverlap(normInstall, normTrash))
                {
                    return new NewServerValidationResult(
                        NewServerValidationStatus.InstallPathUsedByTrash,
                        ConflictingServerName: t.Profile.Name,
                        SuggestedUniqueDirectory: SuggestUniqueDirectory(normInstall, usedPaths));
                }
            }
        }

        if (Directory.Exists(normInstall) && DirectoryContainsEntries(normInstall))
        {
            return new NewServerValidationResult(
                NewServerValidationStatus.ExistingNonEmptyDirectory,
                SuggestedUniqueDirectory: SuggestUniqueDirectory(normInstall, usedPaths));
        }

        return new NewServerValidationResult(NewServerValidationStatus.Ok);
    }

    public static bool CanDeleteInstallDirectory(
        string? installDirectory,
        string? excludingProfileId,
        IEnumerable<ServerProfile> activeProfiles,
        IEnumerable<TrashedServerEntry>? trashedEntries,
        out string? conflictServerName)
    {
        conflictServerName = null;
        var normTarget = NormalizeDirectoryPath(installDirectory);
        if (normTarget is null)
            return false;

        foreach (var p in activeProfiles)
        {
            if (!string.IsNullOrWhiteSpace(excludingProfileId) &&
                string.Equals(p.Id, excludingProfileId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (PathsOverlap(normTarget, p.InstallDirectory))
            {
                conflictServerName = p.Name;
                return false;
            }
        }

        if (trashedEntries is not null)
        {
            foreach (var t in trashedEntries)
            {
                if (!string.IsNullOrWhiteSpace(excludingProfileId) &&
                    string.Equals(t.Profile.Id, excludingProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (PathsOverlap(normTarget, t.Profile.InstallDirectory))
                {
                    conflictServerName = $"{t.Profile.Name} (Papierkorb)";
                    return false;
                }
            }
        }

        return true;
    }

    public static string EnsureUniqueServerName(
        string? desiredName,
        IEnumerable<ServerProfile> existingProfiles,
        string fallbackBaseName = "Server",
        bool preferImportSuffixOnCollision = false)
    {
        var baseName = string.IsNullOrWhiteSpace(desiredName)
            ? (string.IsNullOrWhiteSpace(fallbackBaseName) ? "Server" : fallbackBaseName.Trim())
            : desiredName.Trim();

        var existingNames = new HashSet<string>(
            existingProfiles
                .Select(p => p.Name?.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n))!,
            StringComparer.OrdinalIgnoreCase);

        if (!existingNames.Contains(baseName))
            return baseName;

        if (preferImportSuffixOnCollision)
        {
            var importCandidate = $"{baseName} (Import)";
            if (!existingNames.Contains(importCandidate))
                return importCandidate;

            for (var i = 2; i < 1000; i++)
            {
                var candidate = $"{baseName} (Import {i})";
                if (!existingNames.Contains(candidate))
                    return candidate;
            }
        }
        else
        {
            for (var i = 2; i < 1000; i++)
            {
                var candidate = $"{baseName} {i}";
                if (!existingNames.Contains(candidate))
                    return candidate;
            }
        }

        return $"{baseName} ({Guid.NewGuid().ToString("N")[..4]})";
    }

    public static string SuggestUniqueDirectory(string normalizedDirectory, IEnumerable<string>? usedNormalizedPaths = null)
    {
        var baseDir = normalizedDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var usedSet = new HashSet<string>(
            (usedNormalizedPaths ?? []).Select(NormalizeDirectoryPath).Where(p => p is not null)!,
            StringComparer.OrdinalIgnoreCase);

        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = $"{baseDir}_{suffix}";
            var overlapsUsed = usedSet.Any(u => PathsOverlap(candidate, u));
            if (overlapsUsed)
                continue;

            if (Directory.Exists(candidate) && DirectoryContainsEntries(candidate))
                continue;

            return candidate;
        }

        return $"{baseDir}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static bool DirectoryContainsEntries(string path)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch
        {
            return false;
        }
    }
}
