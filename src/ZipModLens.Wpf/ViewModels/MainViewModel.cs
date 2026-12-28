using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ZipModLens.Core;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Scanning;
using ZipModLens.Wpf.Services;

namespace ZipModLens.Wpf.ViewModels;

/// <summary>
/// Primary MVVM view model managing root selection, validation, navigation, scan lifecycle,
/// view filtering, and explicit report export.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ScanSessionController _scanController = new();
    private long _uiScanGeneration;

    [ObservableProperty]
    private string _gameRoot = string.Empty;

    [ObservableProperty]
    private string _modsRoot = string.Empty;

    [ObservableProperty]
    private string _cardsRoot = string.Empty;

    [ObservableProperty]
    private bool _useSeparateRoots;

    [ObservableProperty]
    private string _validationMessage = "Select an HS2 DX game root or separate mods and cards folders.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartScanCommand))]
    private bool _hasValidScope;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelScanCommand))]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportJsonCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCsvCommand))]
    private bool _isExporting;

    [ObservableProperty]
    private string _scanStatusBanner = "No scan run yet.";

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string? _scanError;

    [ObservableProperty]
    private string? _actionError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportJsonCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCsvCommand))]
    [NotifyPropertyChangedFor(nameof(CurrentSnapshot))]
    private ScanSnapshot? _displayedSnapshot;

    public ScanSnapshot? CurrentSnapshot => DisplayedSnapshot;

    [ObservableProperty]
    private ScanSnapshot? _previousCompletedSnapshot;

    [ObservableProperty]
    private bool _isShowingPreviousCompletedSnapshot;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _selectedOutcomeFilter = "All";

    [ObservableProperty]
    private string _selectedSeverityFilter = "All";

    public IReadOnlyList<string> OutcomeFilterOptions { get; } =
    [
        "All",
        nameof(ReferenceOutcome.Resolved),
        nameof(ReferenceOutcome.MissingMod),
        nameof(ReferenceOutcome.MissingResource),
        nameof(ReferenceOutcome.IncompatibleGame),
        nameof(ReferenceOutcome.MigrationCandidate),
        nameof(ReferenceOutcome.Indeterminate)
    ];

    public IReadOnlyList<string> SeverityFilterOptions { get; } =
    [
        "All",
        nameof(DiagnosticSeverity.Error),
        nameof(DiagnosticSeverity.Warning),
        nameof(DiagnosticSeverity.Info)
    ];

    // Overview counts (strictly separated per SPEC)
    [ObservableProperty]
    private string _overviewCompletionState = "Not Run";

    [ObservableProperty]
    private int _modAttempted;

    [ObservableProperty]
    private int _modSucceeded;

    [ObservableProperty]
    private int _modSkipped;

    [ObservableProperty]
    private int _modFailed;

    [ObservableProperty]
    private int _cardAttempted;

    [ObservableProperty]
    private int _cardSucceeded;

    [ObservableProperty]
    private int _cardSkipped;

    [ObservableProperty]
    private int _cardFailed;

    [ObservableProperty]
    private int _distinctReferencedGuids;

    [ObservableProperty]
    private int _totalUarReferences;

    [ObservableProperty]
    private int _resolvedCount;

    [ObservableProperty]
    private int _missingModCount;

    [ObservableProperty]
    private int _missingResourceCount;

    [ObservableProperty]
    private int _incompatibleGameCount;

    [ObservableProperty]
    private int _migrationCandidateCount;

    [ObservableProperty]
    private int _indeterminateCount;

    [ObservableProperty]
    private CardSummaryRow? _selectedCard;

    [ObservableProperty]
    private ReverseLookupRow? _selectedReverseEntry;

    public ObservableCollection<ModInventoryRow> ModRows { get; } = [];

    public ObservableCollection<CardSummaryRow> CardRows { get; } = [];

    public ObservableCollection<DependencyRow> SelectedCardReferences { get; } = [];

    public ObservableCollection<DependencyRow> DependencyRows { get; } = [];

    public ObservableCollection<ReverseLookupRow> ReverseLookupRows { get; } = [];

    public ObservableCollection<DiagnosticRow> DiagnosticRows { get; } = [];

    protected List<ModInventoryRow> AllModRows { get; } = [];
    protected List<CardSummaryRow> AllCardRows { get; } = [];
    protected List<DependencyRow> AllDependencyRows { get; } = [];
    protected List<ReverseLookupRow> AllReverseLookupRows { get; } = [];
    protected List<DiagnosticRow> AllDiagnosticRows { get; } = [];

    public string WindowTitle => $"{CoreMetadata.ProductName} v{CoreMetadata.SpecificationVersion} (Read-Only Static Analyzer)";

    public MainViewModel()
    {
        var saved = AppSettingsStore.Load();
        _useSeparateRoots = saved.UseSeparateRoots;
        _gameRoot = saved.GameRoot ?? string.Empty;
        _modsRoot = saved.ModsRoot ?? string.Empty;
        _cardsRoot = saved.CardsRoot ?? string.Empty;

        if (!_useSeparateRoots && !string.IsNullOrWhiteSpace(_gameRoot))
        {
            ApplyGameRootSuggestions(_gameRoot);
        }

        ValidateScope();
    }

    partial void OnGameRootChanged(string value)
    {
        if (!UseSeparateRoots && !string.IsNullOrWhiteSpace(value))
        {
            ApplyGameRootSuggestions(value);
        }

        ValidateScope();
        PersistSettings();
    }

    partial void OnModsRootChanged(string value)
    {
        ValidateScope();
        PersistSettings();
    }

    partial void OnCardsRootChanged(string value)
    {
        ValidateScope();
        PersistSettings();
    }

    partial void OnUseSeparateRootsChanged(bool value)
    {
        if (!value && !string.IsNullOrWhiteSpace(GameRoot))
        {
            ApplyGameRootSuggestions(GameRoot);
        }

        ValidateScope();
        PersistSettings();
    }

    [RelayCommand]
    private void BrowseGameRoot()
    {
        var selected = PickFolder("Select Honey Select 2 DX Game Root", GameRoot);
        if (selected is not null)
        {
            UseSeparateRoots = false;
            GameRoot = selected;
        }
    }

    [RelayCommand]
    private void BrowseModsRoot()
    {
        var selected = PickFolder("Select Mods Folder", ModsRoot);
        if (selected is not null)
        {
            UseSeparateRoots = true;
            ModsRoot = selected;
        }
    }

    [RelayCommand]
    private void BrowseCardsRoot()
    {
        var selected = PickFolder("Select Character Cards Folder", CardsRoot);
        if (selected is not null)
        {
            UseSeparateRoots = true;
            CardsRoot = selected;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartScan), AllowConcurrentExecutions = true)]
    private async Task StartScanAsync()
    {
        var scope = TryBuildCurrentScope();
        if (scope is null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _uiScanGeneration);
        ScanError = null;
        IsScanning = true;
        IsShowingPreviousCompletedSnapshot = false;
        ScanStatusBanner = "Scanning...";
        ProgressText = "Starting scan...";

        var progress = new Progress<ScanProgress>(p =>
        {
            if (Volatile.Read(ref _uiScanGeneration) != generation || !IsScanning)
            {
                return;
            }

            ProgressText = p.Total > 0
                ? $"{p.Phase}: {p.Processed} / {p.Total}"
                : p.Phase;
        });

        var outcome = await _scanController.StartScanAsync(scope, progress);
        if (outcome.Sequence != _scanController.ActiveSequence)
        {
            return;
        }

        IsScanning = false;

        if (outcome.State == ScanCompletionState.Cancelled)
        {
            ProgressText = "Cancelled.";
            var restored = outcome.DisplayedSnapshot ?? _scanController.DisplayedSnapshot;
            PreviousCompletedSnapshot = _scanController.PreviousCompletedSnapshot;
            SynchronizeDisplayedSnapshot(restored);
            IsShowingPreviousCompletedSnapshot = restored is not null && ReferenceEquals(restored, PreviousCompletedSnapshot);
            ScanStatusBanner = restored switch
            {
                null => "Scan cancelled. No previous snapshot available.",
                { CompletionState: ScanCompletionState.Completed } =>
                    $"Scan cancelled. Showing previous completed snapshot from {restored.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}.",
                _ =>
                    $"Scan cancelled. Showing previous PARTIAL snapshot from {restored.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}."
            };
            return;
        }

        if (outcome.ErrorMessage is not null)
        {
            var preserved = outcome.DisplayedSnapshot ?? _scanController.DisplayedSnapshot;
            SynchronizeDisplayedSnapshot(preserved);
            ScanError = $"Scan failed: {outcome.ErrorMessage}";
            ScanStatusBanner = preserved is null
                ? "Scan failed with an unexpected error. No previous snapshot available."
                : $"Scan failed with an unexpected error. Preserving previous {preserved.CompletionState} snapshot from {preserved.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}.";
            ProgressText = string.Empty;
            return;
        }

        if (outcome.Snapshot is not null)
        {
            PreviousCompletedSnapshot = _scanController.PreviousCompletedSnapshot;
            IsShowingPreviousCompletedSnapshot = false;
            SynchronizeDisplayedSnapshot(outcome.Snapshot);
            ScanStatusBanner = outcome.Snapshot.CompletionState switch
            {
                ScanCompletionState.Completed =>
                    $"Completed at {outcome.Snapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} — {outcome.Snapshot.ModFileCounts.Succeeded} mod(s), {outcome.Snapshot.CardFileCounts.Succeeded} card(s), {outcome.Snapshot.Decisions.Length} reference(s).",
                ScanCompletionState.Partial =>
                    outcome.Snapshot.Completeness is { IncompleteResourceCoverageArchiveCount: > 0 } comp
                        ? $"PARTIAL scan at {outcome.Snapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} — {comp.IncompleteResourceCoverageArchiveCount} archive(s) have incomplete resource coverage; negative results may be indeterminate."
                        : $"PARTIAL scan at {outcome.Snapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} — some files or directories failed; negative results may be indeterminate.",
                _ => "Scan cancelled."
            };
            ProgressText = string.Empty;
        }
    }

    private bool CanStartScan() => HasValidScope;

    [RelayCommand(CanExecute = nameof(CanCancelScan))]
    private async Task CancelScanAsync()
    {
        ProgressText = "Cancelling...";
        await _scanController.CancelAsync();
    }

    private bool CanCancelScan() => IsScanning;

    [RelayCommand]
    private void DismissActionError() => ActionError = null;

    partial void OnSelectedCardChanged(CardSummaryRow? value)
    {
        SelectedCardReferences.Clear();
        if (value is null)
        {
            return;
        }

        foreach (var dep in AllDependencyRows.Where(d => string.Equals(d.CardRelativePath, value.RelativePath, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedCardReferences.Add(dep);
        }
    }

    private void SynchronizeDisplayedSnapshot(ScanSnapshot? snapshot)
    {
        if (ReferenceEquals(DisplayedSnapshot, snapshot))
        {
            return;
        }

        DisplayedSnapshot = snapshot;
        if (snapshot is null)
        {
            ClearSnapshotViews();
        }
        else
        {
            OnSnapshotUpdated(snapshot);
        }
    }

    private void ClearSnapshotViews()
    {
        OverviewCompletionState = "Not Run";
        ModAttempted = ModSucceeded = ModSkipped = ModFailed = 0;
        CardAttempted = CardSucceeded = CardSkipped = CardFailed = 0;
        DistinctReferencedGuids = TotalUarReferences = 0;
        ResolvedCount = MissingModCount = MissingResourceCount = IncompatibleGameCount = MigrationCandidateCount = IndeterminateCount = 0;

        AllModRows.Clear();
        AllCardRows.Clear();
        AllDependencyRows.Clear();
        AllReverseLookupRows.Clear();
        AllDiagnosticRows.Clear();
        RefreshFilteredCollections();
    }

    protected virtual void OnSnapshotUpdated(ScanSnapshot snapshot)
    {
        OverviewCompletionState = snapshot.CompletionState.ToString();

        ModAttempted = snapshot.ModFileCounts.Attempted;
        ModSucceeded = snapshot.ModFileCounts.Succeeded;
        ModSkipped = snapshot.ModFileCounts.Skipped;
        ModFailed = snapshot.ModFileCounts.Failed;

        CardAttempted = snapshot.CardFileCounts.Attempted;
        CardSucceeded = snapshot.CardFileCounts.Succeeded;
        CardSkipped = snapshot.CardFileCounts.Skipped;
        CardFailed = snapshot.CardFileCounts.Failed;

        DistinctReferencedGuids = snapshot.ReverseIndex.Length;
        TotalUarReferences = snapshot.Decisions.Length;

        ResolvedCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.Resolved);
        MissingModCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.MissingMod);
        MissingResourceCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.MissingResource);
        IncompatibleGameCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.IncompatibleGame);
        MigrationCandidateCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.MigrationCandidate);
        IndeterminateCount = snapshot.Decisions.Count(static d => d.Outcome == ReferenceOutcome.Indeterminate);

        AllModRows.Clear();
        foreach (var modFile in snapshot.ModFiles)
        {
            var provider = modFile.Value;
            AllModRows.Add(new ModInventoryRow(
                RelativePath: modFile.RelativePath,
                Status: modFile.Status,
                Guid: provider?.Manifest.NormalizedGuid ?? string.Empty,
                Name: provider?.Manifest.Name ?? string.Empty,
                Version: provider?.Manifest.Version ?? string.Empty,
                Author: provider?.Manifest.Author ?? string.Empty,
                Compatibility: provider?.Compatibility.ToString() ?? "Unknown",
                ResourceKeyCount: provider?.ResourceKeys.Count ?? 0,
                Coverage: provider?.Coverage.OverallState.ToString() ?? "Unknown",
                IsDuplicateGuid: provider?.IsDuplicateGuid ?? false,
                DiagnosticCount: modFile.Diagnostics.Length));
        }

        AllCardRows.Clear();
        foreach (var cardFile in snapshot.CardFiles)
        {
            var card = cardFile.Value;
            AllCardRows.Add(new CardSummaryRow(
                RelativePath: cardFile.RelativePath,
                Status: cardFile.Status,
                Origin: card?.OriginEvidence.ToString() ?? "Unknown",
                UarPresence: card?.UarPresence.ToString() ?? "Failed",
                ReferenceCount: card?.References.Length ?? 0,
                DistinctGuidCount: card?.GetDistinctModIds().Count ?? 0,
                IsComplete: card?.IsComplete ?? false,
                DiagnosticCount: cardFile.Diagnostics.Length,
                Source: cardFile));
        }

        AllDependencyRows.Clear();
        foreach (var d in snapshot.Decisions)
        {
            AllDependencyRows.Add(ToDependencyRow(d));
        }

        AllReverseLookupRows.Clear();
        foreach (var r in snapshot.ReverseIndex)
        {
            AllReverseLookupRows.Add(new ReverseLookupRow(
                ModId: r.NormalizedModId,
                DistinctCardCount: r.DistinctCardCount,
                TotalReferenceCount: r.TotalReferenceCount,
                References: r.References.Select(ToDependencyRow).ToList()));
        }

        AllDiagnosticRows.Clear();
        foreach (var diag in snapshot.ScanDiagnostics)
        {
            AllDiagnosticRows.Add(ToDiagnosticRow(diag));
        }

        foreach (var modFile in snapshot.ModFiles)
        {
            foreach (var diag in modFile.Diagnostics)
            {
                AllDiagnosticRows.Add(ToDiagnosticRow(diag));
            }
        }

        foreach (var cardFile in snapshot.CardFiles)
        {
            foreach (var diag in cardFile.Diagnostics)
            {
                AllDiagnosticRows.Add(ToDiagnosticRow(diag));
            }
        }

        RefreshFilteredCollections();
    }

    partial void OnSearchQueryChanged(string value) => RefreshFilteredCollections();

    partial void OnSelectedOutcomeFilterChanged(string value) => RefreshFilteredCollections();

    partial void OnSelectedSeverityFilterChanged(string value) => RefreshFilteredCollections();

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportJsonAsync()
    {
        var snapshot = DisplayedSnapshot;
        if (snapshot is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Scan Snapshot (JSON)",
            Filter = "JSON report (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"zipmodlens-report-{snapshot.CompletedAtUtc.ToLocalTime():yyyyMMdd-HHmmss}.json",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsExporting = true;
        try
        {
            ActionError = null;
            ProgressText = $"Exporting JSON: {Path.GetFileName(dialog.FileName)}...";
            await SnapshotExporter.ExportJsonAsync(snapshot, dialog.FileName);
            ProgressText = $"Exported JSON: {Path.GetFileName(dialog.FileName)}";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "JSON export cancelled.";
        }
        catch (Exception ex)
        {
            ActionError = $"JSON export failed: {ex.Message}";
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportCsvAsync()
    {
        var snapshot = DisplayedSnapshot;
        if (snapshot is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Scan Snapshot (CSV)",
            Filter = "CSV report (*.csv)|*.csv",
            DefaultExt = ".csv",
            FileName = $"zipmodlens-report-{snapshot.CompletedAtUtc.ToLocalTime():yyyyMMdd-HHmmss}.csv",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsExporting = true;
        try
        {
            ActionError = null;
            ProgressText = $"Exporting CSV: {Path.GetFileName(dialog.FileName)}...";
            await SnapshotExporter.ExportCsvAsync(snapshot, dialog.FileName);
            ProgressText = $"Exported CSV: {Path.GetFileName(dialog.FileName)}";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "CSV export cancelled.";
        }
        catch (Exception ex)
        {
            ActionError = $"CSV export failed: {ex.Message}";
        }
        finally
        {
            IsExporting = false;
        }
    }

    private bool CanExport() => DisplayedSnapshot is not null && !IsExporting;

    protected virtual void RefreshFilteredCollections()
    {
        var query = SearchQuery.Trim();
        var hasQuery = query.Length > 0;

        ReplaceCollection(
            ModRows,
            hasQuery
                ? AllModRows.Where(r =>
                    ContainsIgnoreCase(r.RelativePath, query)
                    || ContainsIgnoreCase(r.Guid, query)
                    || ContainsIgnoreCase(r.Name, query)
                    || ContainsIgnoreCase(r.Author, query))
                : AllModRows);

        ReplaceCollection(
            CardRows,
            hasQuery
                ? AllCardRows.Where(r =>
                    ContainsIgnoreCase(r.RelativePath, query)
                    || ContainsIgnoreCase(r.Origin, query)
                    || ContainsIgnoreCase(r.UarPresence, query))
                : AllCardRows);

        ReplaceCollection(
            DependencyRows,
            AllDependencyRows.Where(r =>
                (SelectedOutcomeFilter == "All" || string.Equals(r.Outcome.ToString(), SelectedOutcomeFilter, StringComparison.Ordinal))
                && (!hasQuery
                    || ContainsIgnoreCase(r.CardRelativePath, query)
                    || ContainsIgnoreCase(r.ModId, query)
                    || ContainsIgnoreCase(r.Property, query)
                    || ContainsIgnoreCase(r.ProviderPaths, query)
                    || ContainsIgnoreCase(r.Explanation, query))));

        ReplaceCollection(
            ReverseLookupRows,
            hasQuery
                ? AllReverseLookupRows.Where(r =>
                    ContainsIgnoreCase(r.ModId, query)
                    || r.References.Any(d => ContainsIgnoreCase(d.CardRelativePath, query) || ContainsIgnoreCase(d.Property, query)))
                : AllReverseLookupRows);

        ReplaceCollection(
            DiagnosticRows,
            AllDiagnosticRows.Where(r =>
                (SelectedSeverityFilter == "All" || string.Equals(r.Severity.ToString(), SelectedSeverityFilter, StringComparison.Ordinal))
                && (!hasQuery
                    || ContainsIgnoreCase(r.SourcePath, query)
                    || ContainsIgnoreCase(r.Message, query)
                    || ContainsIgnoreCase(r.Code.ToString(), query))));

        SelectedCard = CardRows.FirstOrDefault();
        SelectedReverseEntry = ReverseLookupRows.FirstOrDefault();
    }

    private static bool ContainsIgnoreCase(string? source, string value) =>
        source is not null && source.Contains(value, StringComparison.OrdinalIgnoreCase);

    protected static void ReplaceCollection<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private static DependencyRow ToDependencyRow(ReferenceDecision d) =>
        new(
            CardRelativePath: d.CardRelativePath,
            ModId: d.Reference.NormalizedModId,
            CategoryNo: d.Reference.CategoryNo,
            Slot: d.Reference.Slot,
            LocalSlot: d.Reference.LocalSlot,
            Property: d.Reference.Property ?? string.Empty,
            Outcome: d.Outcome,
            IsProvisional: d.IsProvisional,
            ProviderPaths: string.Join("; ", d.EvidenceProviderPaths),
            DiagnosticCodes: string.Join(", ", d.DiagnosticCodes),
            Explanation: d.Explanation);

    private static DiagnosticRow ToDiagnosticRow(Diagnostic d) =>
        new(d.Severity, d.Code, d.Stage, d.SourcePath, d.Offset, d.Message);

    public void Dispose()
    {
        _scanController.Dispose();
        GC.SuppressFinalize(this);
    }

    public ScanScope? TryBuildCurrentScope()
    {
        if (!HasValidScope)
        {
            return null;
        }

        return new ScanScope(
            GameRoot: UseSeparateRoots || string.IsNullOrWhiteSpace(GameRoot) ? null : Path.GetFullPath(GameRoot.Trim()),
            ModsRoot: Path.GetFullPath(ModsRoot.Trim()),
            CardsRoot: Path.GetFullPath(CardsRoot.Trim()));
    }

    private void ApplyGameRootSuggestions(string root)
    {
        try
        {
            var suggested = ScanCoordinator.CreateScopeFromGameRoot(root.Trim());
            ModsRoot = suggested.ModsRoot;
            CardsRoot = suggested.CardsRoot;
        }
        catch
        {
            // Invalid path syntax is surfaced by ValidateScope.
        }
    }

    private void ValidateScope()
    {
        var mods = ModsRoot.Trim();
        var cards = CardsRoot.Trim();

        if (string.IsNullOrWhiteSpace(mods) || string.IsNullOrWhiteSpace(cards))
        {
            HasValidScope = false;
            ValidationMessage = "Both Mods folder and Character Cards folder are required.";
            return;
        }

        if (!Directory.Exists(mods))
        {
            HasValidScope = false;
            ValidationMessage = $"Mods folder not found: {mods}";
            return;
        }

        if (!Directory.Exists(cards))
        {
            HasValidScope = false;
            ValidationMessage = $"Character Cards folder not found: {cards}";
            return;
        }

        HasValidScope = true;
        ValidationMessage = "Paths validated. Ready to scan (read-only).";
    }

    private void PersistSettings()
    {
        AppSettingsStore.Save(new AppSettings(
            GameRoot: string.IsNullOrWhiteSpace(GameRoot) ? null : GameRoot.Trim(),
            ModsRoot: string.IsNullOrWhiteSpace(ModsRoot) ? null : ModsRoot.Trim(),
            CardsRoot: string.IsNullOrWhiteSpace(CardsRoot) ? null : CardsRoot.Trim(),
            UseSeparateRoots: UseSeparateRoots));
    }

    private static string? PickFolder(string title, string initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
