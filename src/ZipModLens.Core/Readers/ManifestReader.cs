using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Result of parsing a zipmod <c>manifest.xml</c> payload.
/// </summary>
public sealed record ManifestReadResult(
    ModManifest? Manifest,
    GameCompatibilityStatus Compatibility,
    ImmutableArray<Diagnostic> Diagnostics)
{
    public bool IsSuccess => Manifest is not null;
}

/// <summary>
/// Parses Sideloader <c>manifest.xml</c> metadata, HS2 game compatibility rules, and migration hints
/// using a restricted <see cref="XmlReader"/> (DTD prohibited, external resolution disabled).
/// </summary>
public static class ManifestReader
{
    private const int SupportedSchemaVersion = 1;

    /// <summary>
    /// Parses a <c>manifest.xml</c> byte buffer.
    /// </summary>
    public static ManifestReadResult Read(
        byte[] manifestBytes,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifestBytes);
        ArgumentNullException.ThrowIfNull(sourcePath);

        using var ms = new MemoryStream(manifestBytes, writable: false);
        return Read(ms, sourcePath, limits, cancellationToken);
    }

    /// <summary>
    /// Parses a <c>manifest.xml</c> stream without closing it.
    /// </summary>
    public static ManifestReadResult Read(
        Stream manifestStream,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifestStream);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        XDocument document;
        try
        {
            using var xmlReader = BoundedStreamReader.CreateRestrictedXmlReader(manifestStream, activeLimits);
            document = XDocument.Load(xmlReader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            var code = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase)
                ? DiagnosticCode.ProhibitedXmlDtd
                : DiagnosticCode.ParseError;

            return Failed(new Diagnostic(
                code,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                $"Failed to parse manifest.xml: {ex.Message}"));
        }
        catch (System.Text.DecoderFallbackException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ParseError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                $"Invalid text encoding in manifest.xml: {ex.Message}"));
        }
        catch (IOException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.IoError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                $"I/O error while reading manifest.xml: {ex.Message}"));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var root = document.Root;
        if (root is null)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ParseError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                "manifest.xml has no root element."));
        }

        var schemaVerRaw = root.Attribute("schema-ver")?.Value;
        if (!string.Equals(schemaVerRaw, SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return Failed(new Diagnostic(
                DiagnosticCode.UnsupportedFormat,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                $"Unsupported manifest.xml schema-ver '{schemaVerRaw ?? "<missing>"}' (supported: {SupportedSchemaVersion})."));
        }

        var rawGuid = root.Element("guid")?.Value;
        if (!ModGuidRules.TryNormalize(rawGuid, out var normalizedGuid))
        {
            return Failed(new Diagnostic(
                DiagnosticCode.MissingGuid,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Manifest,
                "manifest.xml is missing a non-empty <guid> element."));
        }

        var name = TrimOrNull(root.Element("name")?.Value);
        var version = TrimOrNull(root.Element("version")?.Value);
        var author = TrimOrNull(root.Element("author")?.Value);
        var website = TrimOrNull(root.Element("website")?.Value);
        var description = TrimOrNull(root.Element("description")?.Value);

        var declaredGames = root.Elements()
            .Where(static e => string.Equals(e.Name.LocalName, "game", StringComparison.OrdinalIgnoreCase))
            .Select(static e => e.Value.Trim())
            .Where(static value => value.Length > 0)
            .ToImmutableArray();

        var compatibility = ModGuidRules.EvaluateHs2Compatibility(declaredGames);

        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var migrationHints = ParseMigrationHints(root, normalizedGuid, sourcePath, diagnostics);

        if (compatibility == GameCompatibilityStatus.IncompatibleGame)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.IncompatibleGame,
                DiagnosticSeverity.Info,
                sourcePath,
                DiagnosticStage.Manifest,
                $"Manifest targets incompatible game(s): {string.Join(", ", declaredGames)}."));
        }

        var manifest = new ModManifest(
            SchemaVersion: SupportedSchemaVersion,
            RawGuid: rawGuid!,
            NormalizedGuid: normalizedGuid,
            Name: name,
            Version: version,
            Author: author,
            Website: website,
            Description: description,
            DeclaredGames: declaredGames,
            MigrationHints: migrationHints);

        return new ManifestReadResult(manifest, compatibility, diagnostics.ToImmutable());
    }

    private static ImmutableArray<MigrationHint> ParseMigrationHints(
        XElement root,
        string enclosingGuid,
        string sourcePath,
        ImmutableArray<Diagnostic>.Builder diagnostics)
    {
        var migrationElement = root.Element("migrationInfo");
        if (migrationElement is null)
        {
            return [];
        }

        var hints = ImmutableArray.CreateBuilder<MigrationHint>();

        foreach (var info in migrationElement.Elements("info"))
        {
            var rawType = info.Attribute("migrationType")?.Value;
            MigrationType migrationType;
            if (string.IsNullOrWhiteSpace(rawType))
            {
                migrationType = MigrationType.Migrate;
            }
            else if (!Enum.TryParse(rawType.Trim(), ignoreCase: false, out migrationType))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Warning,
                    sourcePath,
                    DiagnosticStage.Manifest,
                    $"Skipped migrationInfo entry with unknown migrationType '{rawType}'."));
                continue;
            }

            if (!ModGuidRules.TryNormalize(info.Attribute("guidOld")?.Value, out var guidOld))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Warning,
                    sourcePath,
                    DiagnosticStage.Manifest,
                    "Skipped migrationInfo entry missing guidOld."));
                continue;
            }

            var rawGuidNew = info.Attribute("guidNew")?.Value;
            var guidNew = ModGuidRules.TryNormalize(rawGuidNew, out var normalizedNew)
                ? normalizedNew
                : enclosingGuid;

            if (migrationType is MigrationType.MigrateAll or MigrationType.StripAll)
            {
                hints.Add(new MigrationHint(
                    migrationType,
                    guidOld,
                    migrationType == MigrationType.StripAll ? null : guidNew,
                    RawCategory: null,
                    ResolvedCategoryNo: null,
                    IdOld: null,
                    IdNew: null));
                continue;
            }

            var rawCategory = TrimOrNull(info.Attribute("category")?.Value);
            if (rawCategory is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Warning,
                    sourcePath,
                    DiagnosticStage.Manifest,
                    $"Skipped Migrate entry for '{guidOld}' because category is missing."));
                continue;
            }

            if (!int.TryParse(info.Attribute("idOld")?.Value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var idOld)
                || !int.TryParse(info.Attribute("idNew")?.Value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var idNew))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Warning,
                    sourcePath,
                    DiagnosticStage.Manifest,
                    $"Skipped Migrate entry for '{guidOld}' because idOld or idNew is not a valid integer."));
                continue;
            }

            int? resolvedCategory = int.TryParse(rawCategory, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericCategory)
                ? numericCategory
                : null;

            if (resolvedCategory is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.UnresolvedMigrationCategory,
                    DiagnosticSeverity.Info,
                    sourcePath,
                    DiagnosticStage.Manifest,
                    $"Migration hint for '{guidOld}' uses symbolic category '{rawCategory}' which cannot be mapped offline without game assemblies."));
            }

            hints.Add(new MigrationHint(
                migrationType,
                guidOld,
                guidNew,
                rawCategory,
                resolvedCategory,
                idOld,
                idNew));
        }

        return hints.ToImmutable();
    }

    private static string? TrimOrNull(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    private static ManifestReadResult Failed(Diagnostic diagnostic) =>
        new(null, GameCompatibilityStatus.IncompatibleGame, [diagnostic]);
}
