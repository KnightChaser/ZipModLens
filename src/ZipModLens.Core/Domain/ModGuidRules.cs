using System.Diagnostics.CodeAnalysis;

namespace ZipModLens.Core.Domain;

/// <summary>
/// Normalization and matching rules for Sideloader mod GUIDs and HS2 game declarations.
/// </summary>
public static class ModGuidRules
{
    private static readonly string[] Hs2Aliases = ["hs2", "honeyselect2", "honey select 2"];

    /// <summary>
    /// Case-sensitive ordinal comparer matching HS2 Sideloader GUID lookup semantics.
    /// </summary>
    public static StringComparer Comparer => StringComparer.Ordinal;

    /// <summary>
    /// Trims leading and trailing whitespace without case folding or UUID coercion.
    /// Returns <see langword="false"/> when the input is null, empty, or whitespace-only.
    /// </summary>
    public static bool TryNormalize(string? rawGuid, [NotNullWhen(true)] out string? normalizedGuid)
    {
        if (string.IsNullOrWhiteSpace(rawGuid))
        {
            normalizedGuid = null;
            return false;
        }

        normalizedGuid = rawGuid.Trim();
        return normalizedGuid.Length > 0;
    }

    /// <summary>
    /// Returns <see langword="true"/> if the declared game value matches an HS2 Sideloader alias.
    /// </summary>
    public static bool IsHs2GameAlias(string? declaredGame)
    {
        if (string.IsNullOrWhiteSpace(declaredGame))
        {
            return false;
        }

        var normalized = declaredGame.Trim().ToLowerInvariant();
        foreach (var alias in Hs2Aliases)
        {
            if (string.Equals(normalized, alias, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates HS2 compatibility from declared manifest game tags.
    /// Absent or empty game declarations are treated as universal (eligible for HS2).
    /// </summary>
    public static GameCompatibilityStatus EvaluateHs2Compatibility(IEnumerable<string> declaredGames)
    {
        ArgumentNullException.ThrowIfNull(declaredGames);

        var hasAnyDeclaredGame = false;
        foreach (var rawGame in declaredGames)
        {
            if (string.IsNullOrWhiteSpace(rawGame))
            {
                continue;
            }

            hasAnyDeclaredGame = true;
            if (IsHs2GameAlias(rawGame))
            {
                return GameCompatibilityStatus.CompatibleHs2;
            }
        }

        return hasAnyDeclaredGame
            ? GameCompatibilityStatus.IncompatibleGame
            : GameCompatibilityStatus.Universal;
    }
}

/// <summary>
/// Identifies an indexed character custom resource within a mod by category and original slot.
/// Zero is a valid slot number.
/// </summary>
public readonly record struct ResourceKey(int CategoryNo, int Slot);

/// <summary>
/// Full static lookup identity for a UAR resource reference.
/// Uses case-sensitive ordinal comparison for <see cref="NormalizedModId"/>.
/// </summary>
public readonly record struct ResourceIdentity(string NormalizedModId, int CategoryNo, int Slot)
{
    public bool Equals(ResourceIdentity other) =>
        CategoryNo == other.CategoryNo
        && Slot == other.Slot
        && string.Equals(NormalizedModId, other.NormalizedModId, StringComparison.Ordinal);

    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(NormalizedModId ?? string.Empty),
            CategoryNo,
            Slot);
}
