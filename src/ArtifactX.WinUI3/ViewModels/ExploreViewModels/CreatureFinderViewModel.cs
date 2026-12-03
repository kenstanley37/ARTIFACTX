using ArtifactX.Core.NmsModels;
using ArtifactX.WinUI3.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using S = ArtifactX.Core.NmsModels.NmsSpaceStationPaths;

namespace ArtifactX.WinUI3.ViewModels.ExploreViewModels;

/// <summary>
/// The Creature Finder (issue #6): creatures a player can adopt, from every system the saves know, ranked by the
/// pet-battle stats arena players choose by (owner, 2026-11-12: "the arena requires high stat creatures"). Filters by
/// Trait Potential, element, galaxy and whether this save discovered them; distances follow the game (Show).
/// </summary>
public sealed partial class CreatureFinderViewModel : ObservableObject
{
    /// <summary>Rows shown at most: the best few hundred are what players look through; filters narrow the rest.</summary>
    private const int MaxRows = 300;

    private List<KnownPlanet> _thisSave = new();
    private List<KnownPlanet> _otherSaves = new();
    private List<FoundCreature> _found = new();      // saves + nearby, what the filters run over
    private List<FoundCreature> _saved = new();      // the planets in the saves and their systems
    private List<FoundCreature> _nearby = new();     // systems around the start the saves don't cover
    private (ulong Start, int Radius)? _nearbyFor;
    private CancellationTokenSource? _nearbyCancel;
    private JArray? _discoveries;
    private ulong? _here;
    private ulong? _herePlanet;   // the planet the save is on (its packed address), for "You're on this planet"
    private int _discoveryCount = -1;
    private int _loadVersion, _combineVersion, _applyVersion;
    private bool _quiet;
    private CancellationTokenSource? _searchDelay;
    /// <summary>Cancelled when the page goes (<see cref="Detach"/>): the nearby search stops and nothing comes back to a
    /// page that's gone (leaving a finder mid-search kept navigation waiting, the owner, 2026-11-25).</summary>
    private readonly CancellationTokenSource _life = new();

    public CreatureFinderViewModel()
    {
        Element.Changed += Apply;
        Galaxy.Changed += Apply;
        Kind.Changed += Apply;
    }

    /// <summary>The kind of creature, by the model players see (the species id its scene names, else its own id).</summary>
    public ChoiceFilter Kind { get; } = new("Kind", 240);
    public ChoiceFilter Element { get; } = new("Element", 180);
    public ChoiceFilter Galaxy { get; } = new("Galaxy", 220);

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial int SortIndex { get; set; }       // 0 Trait Potential, 1-3 one stat, 4 biggest, 5 nearest
    [ObservableProperty] public partial int SizeIndex { get; set; }       // 0 any, 1 Medium or bigger, 2 Large or bigger, 3 Huge only
    [ObservableProperty] public partial int PotentialIndex { get; set; }  // 0 any, 1 B or better, 2 A or better, 3 S only
    [ObservableProperty] public partial int DiscoveredIndex { get; set; } // 0 all, 1 not discovered yet, 2 discovered
    [ObservableProperty] public partial bool IncludeOtherSlots { get; set; } = true;
    [ObservableProperty] public partial int AreaIndex { get; set; }       // 0 the saves' systems, 1 + your region, 2 + the regions around it

    [ObservableProperty] public partial IReadOnlyList<CreatureFinderRowViewModel> Results { get; private set; } = [];
    [ObservableProperty] public partial string ResultCount { get; private set; } = "";
    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial int ActiveFilters { get; private set; }

    public bool HasStatus => Status.Length > 0;
    public bool HasActiveFilters => ActiveFilters > 0;
    public string ClearLabel => $"Clear filters ({ActiveFilters})";

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnActiveFiltersChanged(int value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ClearLabel));
    }

    partial void OnSortIndexChanged(int value) => Apply();
    partial void OnPotentialIndexChanged(int value) => Apply();
    partial void OnSizeIndexChanged(int value) => Apply();
    partial void OnDiscoveredIndexChanged(int value) => Apply();
    partial void OnIncludeOtherSlotsChanged(bool value) => _ = RefreshAsync(++_loadVersion);
    partial void OnAreaIndexChanged(int value) => _ = SearchNearbyAsync();

    /// <summary>Waits for a pause in typing, so the list isn't re-run per key.</summary>
    partial void OnSearchChanged(string value)
    {
        if (_quiet) return;
        _searchDelay?.Cancel();
        var delay = _searchDelay = new CancellationTokenSource();
        _ = Task.Delay(250, delay.Token).ContinueWith(_ => Apply(), delay.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The page went: stops everything it started (<see cref="_life"/>).</summary>
    public void Detach()
    {
        _searchDelay?.Cancel();
        _nearbyCancel?.Cancel();
        _life.Cancel();
    }

    private bool Gone => _life.IsCancellationRequested;

    public async Task LoadAsync()
    {
        int version = ++_loadVersion;
        _otherSaves = new();
        _discoveryCount = -1;
        await ShowAsync(await LiveSaveWatcher.GetLatestAsync(), version);
    }

    /// <summary>A save the game wrote: new discoveries are searched again, a new location re-measures distances.</summary>
    public Task ShowAsync(PlanetSnapshot snapshot) => ShowAsync(snapshot, ++_loadVersion);

    private async Task ShowAsync(PlanetSnapshot snapshot, int version)
    {
        if (Gone) return;
        var discoveries = snapshot.Discoveries as JArray;
        ulong? here = S.ReadSystemAddress(snapshot.Universe);
        int planetIndex = (int?)snapshot.Universe?["oZw"]?["jsv"] ?? 0;
        ulong? herePlanet = here is ulong h && planetIndex > 0 ? S.ToSystemAddress(h) | ((ulong)planetIndex << 52) : null;
        if (herePlanet != _herePlanet) { _herePlanet = herePlanet; if (_found.Count > 0) Apply(); }
        int count = discoveries?.Count ?? 0;
        if (count == _discoveryCount && _found.Count > 0)
        {
            if (here != _here) { _here = here; Apply(); _ = SearchNearbyAsync(); }
            return;
        }
        _discoveries = discoveries;
        _here = here;
        _discoveryCount = count;
        _thisSave = NmsPlanets.ReadAll(discoveries);
        await RefreshAsync(version);
    }

    private async Task RefreshAsync(int version)
    {
        if (IncludeOtherSlots && _otherSaves.Count == 0
            && SaveSessionManager.ActivePlatformFolder is string folder && SaveSessionManager.ActiveSlot is { } slot)
        {
            Status = "Reading your other save slots...";
            var others = await KnownPlanetsService.ReadOtherSlotsAsync(folder, slot.SlotId);
            if (Gone || version != _loadVersion) return;
            _otherSaves = others;
        }
        Status = "Working out the creatures on every planet you know...";
        var planets = IncludeOtherSlots ? _thisSave.Concat(_otherSaves).ToList() : _thisSave;
        var found = await CreatureFinderService.FindAsync(planets, _discoveries);
        if (Gone || version != _loadVersion) return; // a newer search started meanwhile
        _saved = found;
        _nearbyFor = null; // the systems to skip changed
        // Which creatures can be pets arrived with catalog format 83; older game data can't answer.
        bool oldGameData = PlanetTypesService.CreatureTables?.Creatures.Any(c => c.PetBattler is not null) != true;
        Status = oldGameData ? "Update your game data (Settings › Game data) to find creatures you can adopt."
            : found.Count == 0 ? "None of the planets in your saves has a creature you can adopt yet."
            : "";
        Combine();
        await SearchNearbyAsync();
    }

    /// <summary>
    /// The nearby part of the search (Search area): every system in the start's region, or in it and the regions
    /// around it, that the saves don't already cover. The start is where the save is; Core's NearbySystems takes any
    /// system, so the mobile app can start from a typed or scanned portal address. Re-run when the area or the save's
    /// location changes; a newer run cancels an older one.
    /// </summary>
    private async Task SearchNearbyAsync()
    {
        _nearbyCancel?.Cancel();
        if (Gone) return;
        if (AreaIndex == 0 || _here is not ulong start)
        {
            if (_nearby.Count > 0) { _nearby = new(); _nearbyFor = null; Combine(); }
            return;
        }
        int radius = AreaIndex - 1;
        if (_nearbyFor == (start, radius)) return;
        var cancel = _nearbyCancel = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var skip = _saved.Select(f => f.Planet.SystemAddress).Concat(_thisSave.Select(p => p.SystemAddress)).ToHashSet();
        Status = "Counting the star systems near you...";
        int total = await CreatureFinderService.CountNearbyAsync(start, radius) ?? 0;
        if (cancel.IsCancellationRequested) return;
        Status = $"Searching {total:N0} star systems near you...";
        var progress = new Progress<int>(n => { if (!cancel.IsCancellationRequested) Status = $"Searching star systems near you: {n:N0} of {total:N0}..."; });
        try
        {
            var nearby = await CreatureFinderService.FindNearbyAsync(start, radius, skip, progress, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            _nearby = nearby;
            _nearbyFor = (start, radius);
            Status = "";
            Combine();
        }
        catch (OperationCanceledException) { }
    }

    private void Combine() => _ = CombineAsync();

    /// <summary>The saves' and the nearby creatures together and the pickers' choices, off the UI thread (a nearby
    /// search can find 200,000), then the list. A newer run drops an older one's result.</summary>
    private async Task CombineAsync()
    {
        int version = ++_combineVersion;
        var (saved, nearby) = (_saved, _nearby);
        var (found, kinds, elements, galaxies) = await Task.Run(() =>
        {
            var all = saved.Concat(nearby).ToList();
            return (all, KindChoices(all), ElementChoices(all), GalaxyChoices(all));
        });
        if (Gone || version != _combineVersion) return;
        _found = found;
        Kind.Refill("Any kind", kinds);
        Element.Refill("Any element", elements);
        Galaxy.Refill("All galaxies", galaxies);
        Apply();
    }

    /// <summary>The kind a creature is filtered by: the species id its model comes from, else its own id.</summary>
    private static string KindOf(FoundCreature f) => string.IsNullOrEmpty(f.Creature.SpeciesId) ? f.Creature.Id : f.Creature.SpeciesId;

    private static List<ChoiceItem> KindChoices(List<FoundCreature> found) => found.GroupBy(KindOf)
        .Select(g => (Id: g.Key, Name: ArtifactX.Core.Universe.CreatureKindNames.Name(g.Key), Count: g.Count()))
        .OrderBy(k => k.Name, StringComparer.CurrentCulture)
        .Select(k => new ChoiceItem($"{k.Name} ({k.Count:N0})", k.Id)).ToList();

    private static List<ChoiceItem> ElementChoices(List<FoundCreature> found) => found.Where(f => f.Battle.Element.Length > 0)
        .GroupBy(f => f.Battle.Element).OrderBy(g => g.Key, StringComparer.CurrentCulture)
        .Select(g => new ChoiceItem($"{g.Key} ({g.Count():N0})", g.Key)).ToList();

    private static List<ChoiceItem> GalaxyChoices(List<FoundCreature> found) => found.GroupBy(f => f.Planet.Galaxy).OrderBy(g => g.Key)
        .Select(g => new ChoiceItem($"{PlanetText.GalaxyLabel(g.Key)} ({g.Count():N0})", g.Key.ToString(CultureInfo.InvariantCulture))).ToList();

    /// <summary>Back to the whole list in one click; keeps the sort and save slots.</summary>
    public void ClearFilters()
    {
        _quiet = true;
        _searchDelay?.Cancel();
        Search = "";
        Element.Reset();
        Galaxy.Reset();
        Kind.Reset();
        PotentialIndex = 0;
        SizeIndex = 0;
        DiscoveredIndex = 0;
        _quiet = false;
        Apply();
    }

    private void Apply() => _ = ApplyAsync();

    /// <summary>
    /// Filters and sorts off the UI thread (a nearby search can find 200,000 creatures), then the first
    /// <see cref="MaxRows"/> cards. Every setting is read here first; a newer run drops an older one's result.
    /// </summary>
    private async Task ApplyAsync()
    {
        if (_quiet || Gone) return;
        int version = ++_applyVersion;
        string search = Search.Trim();
        int galaxy = int.TryParse(Galaxy.Value, out int g) ? g : -1;
        // Trait Potential is 0 = C ... 3 = S; "B or better" keeps 1 and up.
        int minPotential = PotentialIndex, size = SizeIndex, discovered = DiscoveredIndex, sort = SortIndex;
        string element = Element.Value, kind = Kind.Value;
        var found = _found;
        ulong? here = _here, herePlanet = _herePlanet;
        var pins = CreaturePinService.Snapshot();
        ActiveFilters = new[] { search.Length > 0, kind.Length > 0, element.Length > 0, galaxy >= 0, minPotential > 0, size > 0, discovered > 0 }.Count(on => on);

        var (rows, total) = await Task.Run(() =>
        {
            double? DistanceOf(FoundCreature f) => here is ulong h ? NmsPlanets.DistanceLightYears(h, f.Planet.SystemAddress) : null;
            var filtered = found
                .Where(f => f.Battle.Potential >= minPotential)
                .Where(f => size == 0 || f.Creature.Scale > 0 && f.Creature.SizeClass >= size)
                .Where(f => element.Length == 0 || f.Battle.Element == element)
                .Where(f => kind.Length == 0 || KindOf(f) == kind)
                .Where(f => galaxy < 0 || f.Planet.Galaxy == galaxy)
                .Where(f => discovered switch { 1 => !f.Discovered, 2 => f.Discovered, _ => true })
                .Where(f => search.Length == 0 || Matches(f, search))
                .Select(f => (Found: f, Distance: DistanceOf(f)))
                .ToList();

            // Best first: the chosen stat's class (or the overall potential), then the other classes, then the nearest.
            static int Total(FoundCreature f) => f.Battle.Stats.Sum(s => s.Class);
            var ordered = sort switch
            {
                >= 1 and <= 3 => filtered.OrderByDescending(x => x.Found.Battle.Stats[sort - 1].Class)
                    .ThenByDescending(x => x.Found.Battle.Potential).ThenByDescending(x => Total(x.Found)),
                4 => filtered.OrderByDescending(x => x.Found.Height).ThenByDescending(x => x.Found.Battle.Potential),
                5 => filtered.OrderBy(x => x.Distance ?? double.MaxValue).ThenByDescending(x => x.Found.Battle.Potential),
                _ => filtered.OrderByDescending(x => x.Found.Battle.Potential).ThenByDescending(x => Total(x.Found)),
            };
            // Pinned creatures first, whatever the filters, then the best of the rest.
            var pinned = found.Where(f => pins.Contains(CreaturePinService.KeyOf(f.Planet.Address, f.Creature.Seed))).ToList();
            var isPinned = new HashSet<FoundCreature>(pinned, ReferenceEqualityComparer.Instance);
            var shown = pinned.Select(f => (Found: f, Distance: DistanceOf(f)))
                .Concat(ordered.ThenBy(x => x.Distance ?? double.MaxValue).Where(x => !isPinned.Contains(x.Found)).Take(MaxRows))
                .ToList();
            return (shown, filtered.Count);
        });
        if (Gone || version != _applyVersion) return;
        // The cards are made here, on the UI thread: their battle panel makes brushes (a brush made off it crashed the
        // page, 0x8001010E, 2026-11-25). Only the few hundred shown, so it's quick.
        Results = rows.Select(x => new CreatureFinderRowViewModel(x.Found, here, x.Distance, herePlanet)).ToList();
        ResultCount = total > MaxRows
            ? $"Best {MaxRows:N0} of {total:N0} creatures"
            : $"{total:N0} of {found.Count:N0} creatures";
    }

    /// <summary>Pins or unpins a card (it moves to or from the top).</summary>
    public void TogglePin(CreatureFinderRowViewModel row)
    {
        CreaturePinService.Toggle(row.PinKey);
        Apply();
    }

    private static bool Matches(FoundCreature f, string search) =>
        f.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || UniverseInfo.PlanetName(f.Planet.SystemAddress, f.Planet.PlanetIndex).Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || UniverseInfo.SystemName(f.Planet.SystemAddress).Contains(search, StringComparison.CurrentCultureIgnoreCase);
}
