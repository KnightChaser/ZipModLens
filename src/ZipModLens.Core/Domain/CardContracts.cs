using System.Collections.Immutable;

namespace ZipModLens.Core.Domain;

/// <summary>
/// Static origin evidence inferred from character card blocks.
/// </summary>
public enum CardOriginEvidence
{
    Unknown = 0,
    AiShoujoOnly = 1,
    HoneySelect2BlocksPresent = 2
}

/// <summary>
/// Presence state of UniversalAutoResolver data on a parsed character card.
/// </summary>
public enum UarPresence
{
    /// <summary>
    /// Card has no KKEx block, no UAR plugin entry, or no <c>info</c> key.
    /// </summary>
    NoUarData = 0,

    /// <summary>
    /// Card has a valid UAR entry with an explicitly empty <c>info</c> array.
    /// </summary>
    EmptyInfoArray = 1,

    /// <summary>
    /// Card has one or more decoded UAR reference records.
    /// </summary>
    Present = 2
}

/// <summary>
/// Immutable UAR resource reference extracted from a character card.
/// </summary>
public sealed record ResourceReference(
    string RawModId,
    string NormalizedModId,
    int CategoryNo,
    int Slot,
    int? LocalSlot,
    string? Property,
    int SourceOrdinal)
{
    /// <summary>
    /// Lookup identity using <c>(NormalizedModId, CategoryNo, Slot)</c>.
    /// </summary>
    public ResourceIdentity Identity => new(NormalizedModId, CategoryNo, Slot);

    /// <summary>
    /// Resource key using <c>(CategoryNo, Slot)</c>.
    /// </summary>
    public ResourceKey ResourceKey => new(CategoryNo, Slot);
}

/// <summary>
/// Immutable representation of a parsed HS2/AI character card.
/// </summary>
public sealed record CardDocument(
    string RelativePath,
    string FullPath,
    string Marker,
    string LoadVersion,
    CardOriginEvidence OriginEvidence,
    UarPresence UarPresence,
    ImmutableArray<ResourceReference> References,
    bool IsComplete)
{
    /// <summary>
    /// Derives the distinct set of normalized required mod GUIDs using case-sensitive ordinal comparison.
    /// </summary>
    public ImmutableHashSet<string> GetDistinctModIds() =>
        References.Select(static r => r.NormalizedModId).ToImmutableHashSet(ModGuidRules.Comparer);
}
