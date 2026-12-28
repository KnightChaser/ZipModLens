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
public partial class MainViewModel : ObservableObject
{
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
    private bool _hasValidScope;

    [ObservableProperty]
    private int _selectedTabIndex;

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
