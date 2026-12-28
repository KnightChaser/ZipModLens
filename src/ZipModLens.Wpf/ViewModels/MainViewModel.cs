using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ZipModLens.Core;
using ZipModLens.Core.Domain;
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
    private long _lastProgressTickMs;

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
    private string _scanStatusBanner = "No scan run yet.";

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string? _scanError;

    [ObservableProperty]
    private string? _actionError;

    [ObservableProperty]
    private ScanSnapshot? _currentSnapshot;

    [ObservableProperty]
    private ScanSnapshot? _previousCompletedSnapshot;

    [ObservableProperty]
    private bool _isShowingPreviousCompletedSnapshot;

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

    [RelayCommand(CanExecute = nameof(CanStartScan))]
    private async Task StartScanAsync()
    {
        var scope = TryBuildCurrentScope();
        if (scope is null)
        {
            return;
        }

        ScanError = null;
        IsScanning = true;
        IsShowingPreviousCompletedSnapshot = false;
        ScanStatusBanner = "Scanning...";
        ProgressText = "Starting scan...";
        _lastProgressTickMs = 0;

        var progress = new Progress<ScanProgress>(p =>
        {
            var now = Environment.TickCount64;
            if (p.Processed == 0 || p.Processed == p.Total || now - _lastProgressTickMs >= 50)
            {
                _lastProgressTickMs = now;
                ProgressText = p.Total > 0
                    ? $"{p.Phase}: {p.Processed} / {p.Total}"
                    : p.Phase;
            }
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
            PreviousCompletedSnapshot = _scanController.PreviousCompletedSnapshot;
            IsShowingPreviousCompletedSnapshot = PreviousCompletedSnapshot is not null;
            ScanStatusBanner = PreviousCompletedSnapshot is not null
                ? $"Scan cancelled. Showing previous completed snapshot from {PreviousCompletedSnapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}."
                : "Scan cancelled. No completed snapshot available.";
            return;
        }

        if (outcome.ErrorMessage is not null)
        {
            ScanError = $"Scan failed: {outcome.ErrorMessage}";
            ScanStatusBanner = "Scan failed with an unexpected error.";
            ProgressText = string.Empty;
            return;
        }

        if (outcome.Snapshot is not null)
        {
            CurrentSnapshot = outcome.Snapshot;
            PreviousCompletedSnapshot = _scanController.PreviousCompletedSnapshot;
            IsShowingPreviousCompletedSnapshot = false;
            ScanStatusBanner = outcome.Snapshot.CompletionState switch
            {
                ScanCompletionState.Completed =>
                    $"Completed at {outcome.Snapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} — {outcome.Snapshot.ModFileCounts.Succeeded} mod(s), {outcome.Snapshot.CardFileCounts.Succeeded} card(s), {outcome.Snapshot.Decisions.Length} reference(s).",
                ScanCompletionState.Partial =>
                    $"PARTIAL scan at {outcome.Snapshot.CompletedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} — some files or directories failed; negative results may be indeterminate.",
                _ => "Scan cancelled."
            };
            ProgressText = string.Empty;
            OnSnapshotUpdated(outcome.Snapshot);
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

    protected virtual void OnSnapshotUpdated(ScanSnapshot snapshot)
    {
    }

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
