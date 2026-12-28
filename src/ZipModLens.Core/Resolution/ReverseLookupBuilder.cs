using System.Collections.Immutable;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Resolution;

/// <summary>
/// Builds a deterministic reverse index from normalized mod GUID to distinct referencing cards
/// and all raw reference decisions for drill-down inspection.
/// </summary>
public static class ReverseLookupBuilder
{
    /// <summary>
    /// Groups all <paramref name="decisions"/> (resolved and unresolved) by case-sensitive ordinal GUID.
    /// </summary>
    public static ImmutableArray<ReverseLookupEntry> Build(ImmutableArray<ReferenceDecision> decisions)
    {
        if (decisions.IsDefaultOrEmpty)
        {
            return [];
        }

        var groups = new Dictionary<string, List<ReferenceDecision>>(ModGuidRules.Comparer);

        foreach (var decision in decisions)
        {
            var guid = decision.Reference.NormalizedModId;
            if (!groups.TryGetValue(guid, out var list))
            {
                list = [];
                groups[guid] = list;
            }

            list.Add(decision);
        }

        var entries = ImmutableArray.CreateBuilder<ReverseLookupEntry>(groups.Count);

        foreach (var (guid, list) in groups)
        {
            list.Sort(static (a, b) =>
            {
                var pathCmp = StringComparer.OrdinalIgnoreCase.Compare(a.CardRelativePath, b.CardRelativePath);
                if (pathCmp != 0)
                {
                    return pathCmp;
                }

                pathCmp = StringComparer.Ordinal.Compare(a.CardRelativePath, b.CardRelativePath);
                return pathCmp != 0 ? pathCmp : a.Reference.SourceOrdinal.CompareTo(b.Reference.SourceOrdinal);
            });

            var distinctCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                distinctCards.Add(item.CardRelativePath);
            }

            entries.Add(new ReverseLookupEntry(
                NormalizedModId: guid,
                DistinctCardCount: distinctCards.Count,
                TotalReferenceCount: list.Count,
                References: [.. list]));
        }

        entries.Sort(static (a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.NormalizedModId, b.NormalizedModId);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.NormalizedModId, b.NormalizedModId);
        });

        return entries.ToImmutable();
    }
}
