using ArtifactX.Core.NmsModels;
using ArtifactX.Core.Universe;
using ArtifactX.WinUI3.Services;
using ArtifactX.WinUI3.ViewModels.ExploreViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using S = ArtifactX.Core.NmsModels.NmsSpaceStationPaths;

namespace ArtifactX.WinUI3.ViewModels;

/// <summary>
/// The Planet Finder: every planet in the discoveries of this save and the account's other
/// save slots, and every body in the nearest systems worked out by the game's generator
/// (<see cref="NearbyIndex"/>; a save keeps only so many discoveries, so it can't map a region
/// on its own), searched and filtered by what the save knows, what the generator says about
/// each system and planet (weather, sentinels, life, resources: PlanetFinderFactsService), and
/// what the player recorded. Distances are from where the
/// save is now, so it follows the game (Show). The galaxy picker starts on (and follows)
/// the galaxy the player is in until they pick another: a portal can't reach other galaxies.
/// The search box, planet type, rings and infested show at once; the rest sits behind
/// More filters (<see cref="ShowMoreFilters"/>), whose label counts the ones in use.
/// </summary>
public sealed partial class PlanetFinderViewModel : ObservableObject
{
    private List<KnownPlanet> _thisSave = new();
    private List<KnownPlanet> _otherSaves = new();
    private List<KnownPlanet> _all = new();
    /// <summary>Every listed planet's system and planet number, for the pins (<see cref="LoadPinnedAsync"/>).</summary>
    private HashSet<(ulong System, int Planet)> _allKeys = new();
    private HashSet<ulong> _waterSystems = new();
    /// <summary>Each listed planet's weather, sentinels, life, resources and infested flag (<see cref="RefreshAsync"/>).</summary>
    private Dictionary<(ulong System, int Planet), PlanetFinderFacts> _facts = new();
    private PlanetVocabulary? _vocabulary;
    private ulong? _here;
    private int _loadVersion, _showVersion, _refreshVersion;
    private bool _quiet;
    private CancellationTokenSource? _searchDelay;
    private CancellationTokenSource? _refreshCancel;
    /// <summary>
    /// Cancelled when the page goes (<see cref="Detach"/>): every search the page started stops, and nothing it was
    /// working out comes back to a page that's gone. Without it, leaving the finder kept the cores and the UI thread
    /// busy for seconds and the next page waited (the owner, 2026-11-25).
    /// </summary>
    private readonly CancellationTokenSource _life = new();
    /// <summary>The galaxy picker follows the player's galaxy (until they pick another one).</summary>
    private bool _galaxyFollowsYou = true;
    private const string MoreFiltersSetting = "PlanetFinderMoreFilters";
    private const string NearbySetting = "PlanetFinderNearby";
    /// <summary>The bodies worked out around the player (<see cref="LoadNearbyAsync"/>), for which region and reach,
    /// and the region and reach being worked out now (so a refresh meanwhile doesn't start it again).</summary>
    private IReadOnlyList<KnownPlanet> _nearby = [];
    private (ulong Region, int Reach)? _nearbyFor, _nearbyLoading;
    private CancellationTokenSource? _nearbyCancel;
    /// <summary>Pinned planets outside the saves and the nearby systems (<see cref="LoadPinnedAsync"/>), and the pins
    /// already looked for, so a pin the generator can't place isn't worked out on every refresh.</summary>
    private List<KnownPlanet> _pinnedExtra = new();
    private readonly HashSet<(ulong, int)> _pinsTried = new();
    private int _applyVersion;
    /// <summary>The most result cards built at once: the list is sorted, and a card per body for
    /// tens of thousands of generated planets would stall the page. Filters narrow it.</summary>
    private const int MaxCards = 500;

    public PlanetFinderViewModel()
    {
        foreach (var filter in ChoiceFilters.Append(Type).Append(Galaxy).Append(Region)) filter.Changed += Apply;
        Galaxy.Changed += () => _galaxyFollowsYou = !GalaxyMoved;
        JumpPlanner.RangeChanged += Apply;
        ShowMoreFilters = SettingsStore.Get(SettingsStore.Scope.Profile, MoreFiltersSetting) == "1";
        NearbyIndex = int.TryParse(SettingsStore.Get(SettingsStore.Scope.Profile, NearbySetting), out int nearby) && nearby is >= 0 and <= 2 ? nearby : 0;
    }

    /// <summary>Every picker's width, so the filter groups line up in columns.</summary>
    private const double FilterWidth = 220;

    public ChoiceFilter Type { get; } = new("Planet type", FilterWidth);
    /// <summary>The Type choice for every haunted world (<see cref="NmsPlanets.IsHaunted"/>).</summary>
    private const string HauntedType = "haunted";
    public ChoiceFilter Galaxy { get; } = new("Galaxy", FilterWidth);
    public ChoiceFilter Region { get; } = new("Region", FilterWidth);
    public ChoiceFilter Star { get; } = new("Star colour", FilterWidth);
    public ChoiceFilter Economy { get; } = new("Economy", FilterWidth);
    public ChoiceFilter Wealth { get; } = new("Wealth", FilterWidth);
    public ChoiceFilter Conflict { get; } = new("Conflict", FilterWidth);
    public ChoiceFilter Race { get; } = new("Race", FilterWidth);
    public ChoiceFilter Ship { get; } = new("Ships seen", FilterWidth);
    public ChoiceFilter Weather { get; } = new("Weather", FilterWidth);
    public ChoiceFilter Sentinels { get; } = new("Sentinels", FilterWidth);
    public ChoiceFilter Flora { get; } = new("Flora", FilterWidth);
    public ChoiceFilter Fauna { get; } = new("Fauna", FilterWidth);
    public ChoiceFilter Resource { get; } = new("Resource", FilterWidth);

    /// <summary>The filters made from recorded and generated system and planet facts.</summary>
    public IReadOnlyList<ChoiceFilter> ChoiceFilters => (ChoiceFilter[])[.. SystemFilters, .. PlanetFilters];
    /// <summary>The star system group's pickers, in the order shown.</summary>
    public IReadOnlyList<ChoiceFilter> SystemFilters => (ChoiceFilter[])[Star, Economy, Wealth, Conflict, Race, Ship];
    /// <summary>The planet group's pickers (the generator's facts, the player's records winning), in the order shown.</summary>
    public IReadOnlyList<ChoiceFilter> PlanetFilters => (ChoiceFilter[])[Weather, Sentinels, Flora, Fauna, Resource];

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial int SortIndex { get; set; }      // 0 nearest, 1 newest, 2 furthest from core, 3 nearest to core
    [ObservableProperty] public partial int BodiesIndex { get; set; }    // 0 all, 1 planets only, 2 moons only
    [ObservableProperty] public partial bool RingsOnly { get; set; }
    [ObservableProperty] public partial bool MineOnly { get; set; }
    /// <summary>The less used filters are open (remembered).</summary>
    [ObservableProperty] public partial bool ShowMoreFilters { get; set; }
    /// <summary>Which undiscovered planets to add: 0 the <see cref="NearbyPlanetsService.NearbySystemCount"/> nearest systems' (remembered),
    /// 1 your region's, 2 none (your saves only).</summary>
    [ObservableProperty] public partial int NearbyIndex { get; set; }
    /// <summary>"More filters", or "More filters (2 on)" when some of them are in use, open or not.</summary>
    [ObservableProperty] public partial string MoreFiltersLabel { get; private set; } = "More filters";
    [ObservableProperty] public partial bool WaterOnly { get; set; }
    [ObservableProperty] public partial bool DissonantOnly { get; set; }
    [ObservableProperty] public partial bool InfestedOnly { get; set; }
    /// <summary>"Infested (1,980 planets)": how many the other filters leave (planet type included), like
    /// <see cref="RingsLabel"/> and the planet type counts (<see cref="ApplyAsync"/>).</summary>
    [ObservableProperty] public partial string InfestedLabel { get; private set; } = "";
    [ObservableProperty] public partial string RingsLabel { get; private set; } = "Rings only";
    [ObservableProperty] public partial bool ShowInfested { get; private set; }
    /// <summary>Planets the game names Paradise Planets (<see cref="PlanetFinderFacts.Paradise"/>).</summary>
    [ObservableProperty] public partial bool ParadiseOnly { get; set; }
    [ObservableProperty] public partial string ParadiseLabel { get; private set; } = "Paradise";
    [ObservableProperty] public partial bool ShowParadise { get; private set; }

    [ObservableProperty] public partial string WaterLabel { get; private set; } = "";
    [ObservableProperty] public partial bool ShowWater { get; private set; }
    [ObservableProperty] public partial string DissonantLabel { get; private set; } = "";
    [ObservableProperty] public partial bool ShowDissonant { get; private set; }
    [ObservableProperty] public partial bool ShowBodies { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "";

    [ObservableProperty] public partial IReadOnlyList<PlanetRowViewModel> Results { get; private set; } = [];
    [ObservableProperty] public partial string ResultCount { get; private set; } = "";
    /// <summary>"Showing the first 500 of 23,000..." when there are more results than cards, else "".</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasShownNote))] public partial string ShownNote { get; private set; } = "";
    public bool HasShownNote => ShownNote.Length > 0;
    [ObservableProperty] public partial int ActiveFilters { get; private set; }

    public bool HasStatus => Status.Length > 0;
    public bool HasActiveFilters => ActiveFilters > 0;
    public string ClearLabel => $"Clear filters ({ActiveFilters})";
    /// <summary>The search card's band, so a folded card still says filters are on.</summary>
    public string FilterSummary => ActiveFilters switch { 0 => "No filters", 1 => "1 filter on", var n => $"{n} filters on" };

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnActiveFiltersChanged(int value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ClearLabel));
        OnPropertyChanged(nameof(FilterSummary));
    }

    partial void OnSortIndexChanged(int value) => Apply();
    partial void OnBodiesIndexChanged(int value) => Apply();
    partial void OnRingsOnlyChanged(bool value) => Apply();
    partial void OnMineOnlyChanged(bool value) => Apply();
    partial void OnWaterOnlyChanged(bool value) => Apply();
    partial void OnDissonantOnlyChanged(bool value) => Apply();
    partial void OnInfestedOnlyChanged(bool value) => Apply();
    partial void OnParadiseOnlyChanged(bool value) => Apply();
    partial void OnShowMoreFiltersChanged(bool value) => SettingsStore.Set(SettingsStore.Scope.Profile, MoreFiltersSetting, value ? "1" : null);
    partial void OnNearbyIndexChanged(int value)
    {
        SettingsStore.Set(SettingsStore.Scope.Profile, NearbySetting, value == 0 ? null : value.ToString(CultureInfo.InvariantCulture));
        _ = LoadNearbyAsync();
    }

    /// <summary>The galaxy the save is in, as the galaxy picker's value ("" without a save).</summary>
    private string HereGalaxy => _here is ulong here ? S.GalaxyNumber(here).ToString(CultureInfo.InvariantCulture) : "";
    /// <summary>The player picked a galaxy other than the one they're in, or All galaxies while theirs is listed (with
    /// no known planet in their galaxy, All galaxies is where it rests).</summary>
    private bool GalaxyMoved => HereGalaxy.Length == 0 ? Galaxy.IsSet
        : Galaxy.IsSet ? Galaxy.Value != HereGalaxy : Galaxy.Choices.Any(c => c.Value == HereGalaxy);

    private void FollowGalaxy() { if (_galaxyFollowsYou) Galaxy.Select(HereGalaxy); }

    /// <summary>Waits for a pause in typing, so the finder isn't re-run per key.</summary>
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
        JumpPlanner.RangeChanged -= Apply;
        _searchDelay?.Cancel();
        _life.Cancel();
    }

    private bool Gone => _life.IsCancellationRequested;

    public async Task LoadAsync()
    {
        int version = ++_loadVersion;
        _vocabulary = await PlanetVocabulary.LoadAsync();
        await SystemNotesService.EnsureDescriptorsAsync();
        if (Gone) return;
        _otherSaves = new();
        await ShowAsync(await LiveSaveWatcher.GetLatestAsync(), force: true);
        await LoadOtherSavesAsync(version);
    }

    /// <summary>A save the game wrote: new discoveries, and distances from where you are now. The discoveries are read
    /// off the UI thread; a newer save wins.</summary>
    public async Task ShowAsync(PlanetSnapshot snapshot, bool force = false)
    {
        int version = ++_showVersion;
        var (planets, here) = await Task.Run(() => (NmsPlanets.ReadAll(snapshot.Discoveries), S.ReadSystemAddress(snapshot.Universe)));
        if (Gone || version != _showVersion) return;
        if (!force && here == _here && planets.Count == _thisSave.Count) return;
        _thisSave = planets;
        _here = here;
        Refresh();
    }

    private async Task LoadOtherSavesAsync(int version)
    {
        if (_otherSaves.Count > 0 || Gone) return;
        if (SaveSessionManager.ActivePlatformFolder is not string folder || SaveSessionManager.ActiveSlot is not { } slot) return;
        Status = "Reading your other save slots...";
        var others = await KnownPlanetsService.ReadOtherSlotsAsync(folder, slot.SlotId);
        if (Gone || version != _loadVersion) return; // a newer load started meanwhile
        _otherSaves = others;
        Status = "";
        Refresh();
    }

    /// <summary>The planets changed (or something recorded about them): new filter choices and facts, then the list.</summary>
    public void Refresh() => _ = RefreshAsync();

    /// <summary>
    /// Puts the saves', nearby and pinned planets together, works out each one's facts (weather, sentinels, life,
    /// resources, infested: the save records almost none of it, so they come from the game's generator,
    /// PlanetFinderFactsService) and every picker's choices, all off the UI thread: tens of thousands of bodies, and
    /// a refresh comes after each step of loading. A newer refresh cancels an older one. Then the list.
    /// </summary>
    private async Task RefreshAsync()
    {
        if (Gone) return;
        int version = ++_refreshVersion;
        _refreshCancel?.Cancel();
        var cancel = (_refreshCancel = CancellationTokenSource.CreateLinkedTokenSource(_life.Token)).Token;
        var (thisSave, otherSaves, nearby, pinnedExtra) = (_thisSave, _otherSaves, _nearby, _pinnedExtra);
        var words = _vocabulary?.Words ?? [];
        await PlanetTypesService.EnsureLoadedAsync();
        var itemNames = await CatalogService.GetItemNamesAsync();
        if (cancel.IsCancellationRequested) return;
        RefreshResult built;
        try { built = await Task.Run(() => Build(thisSave, otherSaves, nearby, pinnedExtra, words, itemNames, cancel), cancel); }
        catch (OperationCanceledException) { return; }
        if (version != _refreshVersion || cancel.IsCancellationRequested) return;
        _all = built.All;
        _allKeys = built.Keys;
        _facts = built.Facts;
        _waterSystems = built.Water;
        ShowChoices(built);
        Apply();
        _ = LoadNearbyAsync();
        _ = LoadPinnedAsync();
    }

    /// <summary>
    /// Pinned planets the list no longer holds - out of the nearest systems once the player warps on, or with
    /// undiscovered planets turned off - worked out from the generator so a pin stays on top wherever the player is.
    /// </summary>
    private async Task LoadPinnedAsync()
    {
        var have = _allKeys;
        var missing = PlanetPinService.Snapshot().Where(p => !have.Contains(p) && _pinsTried.Add(p)).ToList();
        if (missing.Count == 0) return;
        await PlanetTypesService.EnsureLoadedAsync();
        var found = await Task.Run(() => missing.GroupBy(p => p.System).SelectMany(g =>
        {
            UniverseInfo.For(g.Key);
            var wanted = g.Select(p => p.Planet).ToHashSet();
            return PlanetTypesService.Undiscovered(g.Key, Array.Empty<int>()).Where(b => wanted.Contains(b.PlanetIndex)).ToList();
        }).ToList());
        if (found.Count == 0 || Gone) return;
        _pinnedExtra = [.. _pinnedExtra, .. found];
        Refresh();
    }

    /// <summary>Pins or unpins a card: pinned planets stay at the top of the list, whatever the filters and wherever
    /// the player warps.</summary>
    public void TogglePin(PlanetRowViewModel row)
    {
        PlanetPinService.Toggle(row.Planet.SystemAddress, row.Planet.PlanetIndex);
        Apply();
    }

    /// <summary>
    /// Every body in the <see cref="NearbyPlanetsService.NearbySystemCount"/> systems nearest the player (or the
    /// player's region, <see cref="NearbyIndex"/>), from NearbyPlanetsService, which keeps them between visits; worked
    /// out again only when the player reaches another region. A save keeps a limited number of discoveries, so older
    /// ones drop out and a region can't be mapped from the save alone (the owner, 2026-11-14). A refresh while they're
    /// being worked out doesn't start again; another region or reach cancels the older run.
    /// </summary>
    private async Task LoadNearbyAsync()
    {
        if (Gone) return;
        int reach = NearbyIndex switch { 0 => 1, 1 => 0, _ => -1 };
        (ulong, int)? want = _here is ulong here && reach >= 0 ? (RegionMapService.RegionKey(here), reach) : null;
        if (want == _nearbyFor || (want is not null && want == _nearbyLoading)) return;
        _nearbyCancel?.Cancel();
        _nearbyLoading = want;
        if (want is null || _here is not ulong from)
        {
            _nearbyFor = null;
            if (_nearby.Count > 0) { _nearby = []; Refresh(); }
            return;
        }
        var cancel = (_nearbyCancel = CancellationTokenSource.CreateLinkedTokenSource(_life.Token)).Token;
        Status = "Working out the planets around you...";
        IReadOnlyList<KnownPlanet>? found;
        try { found = await NearbyPlanetsService.GetAsync(from, reach, cancel); }
        catch (OperationCanceledException) { return; }
        if (cancel.IsCancellationRequested) return;
        _nearbyLoading = null;
        Status = "";
        if (found is null) return;
        _nearby = found;
        _nearbyFor = want;
        Refresh();
    }

    /// <summary>What <see cref="Build"/> worked out off the UI thread: the planets, their facts, and every picker's
    /// choices, counted in planets.</summary>
    private sealed class RefreshResult
    {
        public required List<KnownPlanet> All { get; init; }
        public required HashSet<(ulong System, int Planet)> Keys { get; init; }
        public required Dictionary<(ulong System, int Planet), PlanetFinderFacts> Facts { get; init; }
        public required HashSet<ulong> Water { get; init; }
        public required List<ChoiceItem> Regions { get; init; }
        public required List<ChoiceItem> Galaxies { get; init; }
        public required List<ChoiceItem> Stars { get; init; }
        public required List<ChoiceItem> Economies { get; init; }
        public required List<ChoiceItem> Wealths { get; init; }
        public required List<ChoiceItem> Conflicts { get; init; }
        public required List<ChoiceItem> Races { get; init; }
        public required List<ChoiceItem> Ships { get; init; }
        public required List<ChoiceItem> Weathers { get; init; }
        public required List<ChoiceItem> SentinelLevels { get; init; }
        public required List<ChoiceItem> Floras { get; init; }
        public required List<ChoiceItem> Faunas { get; init; }
        public required List<ChoiceItem> Resources { get; init; }
        public required int Dissonant { get; init; }
        public required int Moons { get; init; }
        public required bool AnyInfested { get; init; }
        public required bool AnyParadise { get; init; }
    }

    /// <summary>The work of <see cref="RefreshAsync"/>, off the UI thread (it reads only thread-safe caches).</summary>
    private static RefreshResult Build(List<KnownPlanet> thisSave, List<KnownPlanet> otherSaves, IReadOnlyList<KnownPlanet> nearby,
        List<KnownPlanet> pinnedExtra, IReadOnlyList<(string Word, string Group, string Tier)> words,
        IReadOnlyDictionary<string, string> itemNames, CancellationToken cancel)
    {
        var known = thisSave.Concat(otherSaves).GroupBy(p => p.Address).Select(g => g.First()).ToList();
        var have = known.Select(p => (p.SystemAddress, p.PlanetIndex)).ToHashSet();
        var extra = nearby.Where(p => have.Add((p.SystemAddress, p.PlanetIndex))).ToList();
        List<KnownPlanet> all = [.. known, .. extra, .. pinnedExtra.Where(p => have.Add((p.SystemAddress, p.PlanetIndex)))];
        cancel.ThrowIfCancellationRequested();

        var regions = all.GroupBy(p => RegionMapService.RegionKey(p.SystemAddress))
            .OrderByDescending(g => g.Count()).ThenBy(g => UniverseInfo.Region(g.First().SystemAddress), StringComparer.CurrentCulture)
            .Select(g => new ChoiceItem($"{UniverseInfo.Region(g.First().SystemAddress)} ({g.Count():N0})", g.Key.ToString(CultureInfo.InvariantCulture))).ToList();
        var galaxies = all.GroupBy(p => p.Galaxy).OrderBy(g => g.Key)
            .Select(g => new ChoiceItem($"{PlanetText.GalaxyLabel(g.Key)} · {g.Count():N0}", g.Key.ToString(CultureInfo.InvariantCulture))).ToList();

        // Star, economy, wealth, conflict and race come from the game's generator for every
        // planet the finder knows (the player's notes override), counted in planets.
        var systems = all.GroupBy(p => p.SystemAddress).Select(g => (System: g.Key, Planets: g.Count())).ToList();
        List<ChoiceItem> Known(Func<ulong, string> value) => systems
            .Select(s => (Value: value(s.System), s.Planets)).Where(v => v.Value.Length > 0 && v.Value != "None")
            .GroupBy(v => v.Value).Select(g => (g.Key, Count: g.Sum(v => v.Planets)))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ChoiceItem($"{g.Key} ({g.Count:N0})", g.Key)).ToList();
        var stars = Known(PlanetText.StarOf);
        var economies = Known(UniverseInfo.Economy);
        var wealths = Known(UniverseInfo.Wealth);
        var conflicts = Known(UniverseInfo.Conflict);
        var races = Known(PlanetText.RaceOf);
        cancel.ThrowIfCancellationRequested();

        // Ships seen: only what's been recorded.
        var notes = SystemNotesService.All;
        var ships = notes.SelectMany(n => n.Ships).Where(v => v.Length > 0)
            .GroupBy(v => v).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ChoiceItem($"{g.Key} ({g.Count():N0})", g.Key)).ToList();

        // Systems known to have water: recorded as such (a Galaxy Map card, or the player's notes), a Water World among
        // their planets, or a fish caught on one of them - you can't catch a fish without water (Waterworld, 2026-10-18).
        var water = all.GroupBy(p => p.SystemAddress)
            .Where(system => SystemNotesService.Get(system.Key)?.Water == true
                || system.Any(p => p.TypeName == "Water World" || PlanetWaterService.Get(p.SystemAddress, p.PlanetIndex) == true
                    || FishCatchService.CaughtOn(p.SystemAddress, p.PlanetIndex).Count > 0))
            .Select(system => system.Key).ToHashSet();
        cancel.ThrowIfCancellationRequested();

        // Each planet's weather, sentinels, life, resources and whether it's infested (the infested variant of its
        // type, where Whispering Eggs and ground worms are - NmsPlanets.InfestedSubType), from the game's generator.
        var facts = PlanetFinderFactsService.Build(all, words, itemNames);
        var values = facts.Values.ToList();
        List<ChoiceItem> Ordered(IEnumerable<string> picked, string[] order) => picked.Where(v => v.Length > 0)
            .GroupBy(v => v).OrderBy(g => Array.IndexOf(order, g.Key) is int i and >= 0 ? i : order.Length).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ChoiceItem($"{FactLabel(g.Key)} ({g.Count():N0})", g.Key)).ToList();

        return new RefreshResult
        {
            All = all,
            Keys = have,
            Facts = facts,
            Water = water,
            Regions = regions,
            Galaxies = galaxies,
            Stars = stars,
            Economies = economies,
            Wealths = wealths,
            Conflicts = conflicts,
            Races = races,
            Ships = ships,
            Weathers = Ordered(values.Select(f => f.Weather), PlanetFinderFactsService.WeatherOrder),
            SentinelLevels = Ordered(values.Select(f => f.Sentinels), PlanetFinderFactsService.SentinelOrder),
            Floras = Ordered(values.Select(f => f.Flora), PlanetFinderFactsService.LifeOrder),
            Faunas = Ordered(values.Select(f => f.Fauna), PlanetFinderFactsService.LifeOrder),
            Resources = values.SelectMany(f => f.Resources).Where(r => r.Length > 0).GroupBy(r => r, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new ChoiceItem($"{g.Key} ({g.Count():N0})", g.Key)).ToList(),
            Dissonant = notes.Count(n => n.Dissonant),
            Moons = notes.Count(n => n.Moons is not null),
            AnyInfested = values.Any(f => f.Infested),
            AnyParadise = values.Any(f => f.Paradise),
        };
    }

    /// <summary>Puts <see cref="Build"/>'s choices in the pickers (keeping what's picked) and the toggles' labels.</summary>
    private void ShowChoices(RefreshResult built)
    {
        Region.Refill("All regions", built.Regions);
        Galaxy.Refill("All galaxies", built.Galaxies);
        FollowGalaxy();
        Star.Refill("Any", built.Stars);
        Economy.Refill("Any", built.Economies);
        Wealth.Refill("Any", built.Wealths);
        Conflict.Refill("Any", built.Conflicts);
        Race.Refill("Any", built.Races);
        Ship.Refill("Any", built.Ships);
        Weather.Refill("Any", built.Weathers);
        Sentinels.Refill("Any", built.SentinelLevels);
        Flora.Refill("Any", built.Floras);
        Fauna.Refill("Any", built.Faunas);
        Resource.Refill("Any", built.Resources);

        _quiet = true;
        int water = built.Water.Count, dissonant = built.Dissonant;
        WaterLabel = $"Water ({water} {(water == 1 ? "system" : "systems")})";
        ShowWater = water > 0;
        if (water == 0) WaterOnly = false;
        DissonantLabel = $"Dissonant ({dissonant} {(dissonant == 1 ? "system" : "systems")})";
        ShowDissonant = dissonant > 0;
        if (dissonant == 0) DissonantOnly = false;
        ShowBodies = built.Moons > 0;
        if (built.Moons == 0) BodiesIndex = 0;
        ShowInfested = built.AnyInfested;
        ShowParadise = built.AnyParadise;
        if (!ShowInfested) InfestedOnly = false;
        if (!ShowParadise) ParadiseOnly = false;
        _quiet = false;
    }

    /// <summary>A planet picker choice's words: the weather levels spelled out ("No storms"), others as they are.</summary>
    private static string FactLabel(string value) => value switch
    {
        PlanetFinderFactsService.Calm => "No storms",
        PlanetFinderFactsService.Stormy => "Storms, not extreme",
        PlanetFinderFactsService.Extreme => "Extreme weather",
        _ => value,
    };

    /// <summary>Back to the whole list in one click (2026-10-13: a search left in the box quietly
    /// hid nearly every planet), in the galaxy the player is in. Keeps the sort and hyperdrive range.</summary>
    public void ClearFilters()
    {
        _quiet = true;
        _searchDelay?.Cancel();
        Search = "";
        Type.Reset();
        Region.Reset();
        _galaxyFollowsYou = true;
        FollowGalaxy();
        BodiesIndex = 0;
        foreach (var filter in ChoiceFilters) filter.Reset();
        RingsOnly = MineOnly = WaterOnly = DissonantOnly = InfestedOnly = ParadiseOnly = false;
        _quiet = false;
        Apply();
    }

    private void Apply() => _ = ApplyAsync();

    /// <summary>
    /// The planet type choices, counted in what the other filters leave (2026-11-14, the owner: with Infested ticked,
    /// the list should only offer the types that come infested). A type with none is left out, except the one picked,
    /// which stays (with 0) so a filter change never swaps the player's choice behind their back.
    /// </summary>
    private void FillTypes(IReadOnlyDictionary<int, int> counts)
    {
        int Count(int type) => counts.TryGetValue(type, out int n) ? n : 0;
        string picked = Type.Value;
        int haunted = counts.Where(c => NmsPlanets.IsHaunted(c.Key)).Sum(c => c.Value);
        Type.Refill($"All types ({counts.Values.Sum():N0})", NmsPlanets.SelectableTypes
            .Select(t => (Type: t, Value: t.ToString(CultureInfo.InvariantCulture), Count: Count(t)))
            .Where(t => t.Count > 0 || t.Value == picked)
            .Select(t => new ChoiceItem($"{NmsPlanets.TypeName(t.Type)} ({t.Count:N0})", t.Value))
            // The game's fishing text sends players to "haunted homeworlds": Exotic and the three anomalies together.
            .Concat(haunted > 0 || picked == HauntedType ? (ChoiceItem[])[new ChoiceItem($"{NmsPlanets.HauntedName} ({haunted:N0})", HauntedType)] : (ChoiceItem[])[]));
    }

    /// <summary>
    /// Filters and sorts off the UI thread (tens of thousands of bodies with the generated ones), then builds cards for
    /// the first <see cref="MaxCards"/>. Every setting is read here first; a newer run drops an older one's result.
    /// </summary>
    private async Task ApplyAsync()
    {
        if (_quiet || Gone) return;
        int version = ++_applyVersion;
        bool hauntedOnly = Type.Value == HauntedType;
        int type = int.TryParse(Type.Value, out int t) ? t : -1;
        int galaxy = int.TryParse(Galaxy.Value, out int g) ? g : -1;
        ulong? region = ulong.TryParse(Region.Value, out ulong rk) ? rk : null;
        string search = Search.Trim();
        var all = _all;
        ulong? here = _here;
        var facts = _facts;
        var water = _waterSystems;
        var pins = PlanetPinService.Snapshot();
        bool rings = RingsOnly, infestedOnly = InfestedOnly, paradiseOnly = ParadiseOnly, mine = MineOnly, waterOnly = WaterOnly, dissonant = DissonantOnly;
        int bodies = BodiesIndex, sort = SortIndex;
        string star = Star.Value, economy = Economy.Value, wealth = Wealth.Value, conflict = Conflict.Value, race = Race.Value, ship = Ship.Value;
        string weather = Weather.Value, sentinels = Sentinels.Value, flora = Flora.Value, fauna = Fauna.Value, resource = Resource.Value;
        bool systemFilter = star.Length > 0 || economy.Length > 0 || wealth.Length > 0 || conflict.Length > 0 || race.Length > 0 || waterOnly || dissonant;
        bool planetFilter = weather.Length > 0 || sentinels.Length > 0 || flora.Length > 0 || fauna.Length > 0 || resource.Length > 0;

        int more = new[] { GalaxyMoved, region is not null, bodies > 0, mine, waterOnly, dissonant }
            .Concat(ChoiceFilters.Select(f => f.IsSet)).Count(on => on);
        MoreFiltersLabel = more > 0 ? $"More filters ({more} on)" : "More filters";
        ActiveFilters = more + new[] { search.Length > 0, type >= 0 || hauntedOnly, rings, infestedOnly, paradiseOnly }.Count(on => on);

        var (pinnedCount, cards, total, typeCounts, infestedCount, ringsCount, paradiseCount) = await Task.Run(() =>
        {
            PlanetFinderFacts? Facts(KnownPlanet p) => facts.TryGetValue((p.SystemAddress, p.PlanetIndex), out var f) ? f : null;
            bool TypeOk(KnownPlanet p) => (type < 0 || p.BiomeIndex == type) && (!hauntedOnly || NmsPlanets.IsHaunted(p.BiomeIndex));
            bool IsInfested(KnownPlanet p) => Facts(p)?.Infested == true;
            bool IsParadise(KnownPlanet p) => Facts(p)?.Paradise == true;
            // The compact row's filters, each count leaving out its own: 0 type, 1 rings, 2 infested, 3 paradise.
            bool Row(KnownPlanet p, int skip) => (skip == 0 || TypeOk(p)) && (skip == 1 || !rings || p.HasRings)
                && (skip == 2 || !infestedOnly || IsInfested(p)) && (skip == 3 || !paradiseOnly || IsParadise(p));
            // Everything but the compact row's filters.
            var others = all
                .Where(p => galaxy < 0 || p.Galaxy == galaxy)
                .Where(p => region is null || RegionMapService.RegionKey(p.SystemAddress) == region)
                .Where(p => !mine || p.DiscoveredHere)
                .Where(p => !systemFilter
                    || ((star.Length == 0 || PlanetText.StarOf(p.SystemAddress) == star)
                        && (economy.Length == 0 || UniverseInfo.Economy(p.SystemAddress) == economy)
                        && (wealth.Length == 0 || UniverseInfo.Wealth(p.SystemAddress) == wealth)
                        && (conflict.Length == 0 || UniverseInfo.Conflict(p.SystemAddress) == conflict)
                        && (race.Length == 0 || PlanetText.RaceOf(p.SystemAddress) == race)
                        && (!waterOnly || water.Contains(p.SystemAddress))
                        && (!dissonant || SystemNotesService.Get(p.SystemAddress)?.Dissonant == true)))
                .Where(p => !planetFilter
                    || Facts(p) is { } f
                        && (weather.Length == 0 || f.Weather == weather)
                        && (sentinels.Length == 0 || f.Sentinels == sentinels)
                        && (flora.Length == 0 || f.Flora == flora)
                        && (fauna.Length == 0 || f.Fauna == fauna)
                        && (resource.Length == 0 || f.Resources.Contains(resource, StringComparer.OrdinalIgnoreCase)))
                .Where(p => ship.Length == 0 || SystemNotesService.Get(p.SystemAddress)?.Ships.Contains(ship, StringComparer.OrdinalIgnoreCase) == true)
                // A generated body is searched by its names and type only: its descriptor would mean working out every
                // nearby system's weather and creatures for one search.
                .Where(p => search.Length == 0 || (p.Predicted ? PlanetText.NameText(p) : PlanetText.SearchText(p)).Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .Where(p => bodies switch
                {
                    1 => !BodyKindsService.IsMoon(p.SystemAddress, p.PlanetIndex),
                    2 => BodyKindsService.IsMoon(p.SystemAddress, p.PlanetIndex),
                    _ => true,
                })
                .ToList();
            var typeCounts = others.Where(p => Row(p, 0)).GroupBy(p => p.BiomeIndex).ToDictionary(g => g.Key, g => g.Count());
            int ringsCount = others.Count(p => Row(p, 1) && p.HasRings);
            int infestedCount = others.Count(p => Row(p, 2) && IsInfested(p));
            int paradiseCount = others.Count(p => Row(p, 3) && IsParadise(p));
            double? DistanceOf(KnownPlanet p) => here is ulong h ? NmsPlanets.DistanceLightYears(h, p.SystemAddress) : null;
            bool IsPin(KnownPlanet p) => pins.Contains((p.SystemAddress, p.PlanetIndex));
            var filtered = others.Where(p => Row(p, -1) && !IsPin(p)).Select(p => (Planet: p, Distance: DistanceOf(p)));
            // Pinned planets first, whatever the filters, nearest first.
            var pinned = all.Where(IsPin).Select(p => (Planet: p, Distance: DistanceOf(p)))
                .OrderBy(x => x.Distance ?? double.MaxValue).ToList();

            // Nearest first: same-galaxy planets by distance, other galaxies after.
            var ordered = (sort switch
            {
                1 => filtered.OrderByDescending(x => x.Planet.DiscoveredUnixSeconds),
                2 => filtered.OrderByDescending(x => NmsPlanets.DistanceToCoreLightYears(x.Planet.Address)),
                3 => filtered.OrderBy(x => NmsPlanets.DistanceToCoreLightYears(x.Planet.Address)),
                _ => filtered.OrderBy(x => x.Distance ?? double.MaxValue).ThenByDescending(x => x.Planet.DiscoveredUnixSeconds),
            }).ToList();
            // The cards are made here too (what they read the generator works out; their brushes wait for the UI thread).
            var cards = pinned.Select(x => (x.Planet, x.Distance, Pinned: true))
                .Concat(ordered.Take(MaxCards).Select(x => (x.Planet, x.Distance, Pinned: false)))
                .Select(x => new PlanetRowViewModel(x.Planet, here, x.Distance, Facts(x.Planet), x.Pinned)).ToList();
            return (pinned.Count, cards, ordered.Count, typeCounts, infestedCount, ringsCount, paradiseCount);
        });
        if (Gone) return;
        if (version != _applyVersion) return;
        _quiet = true;
        FillTypes(typeCounts);
        _quiet = false;
        InfestedLabel = $"Infested ({infestedCount:N0} {(infestedCount == 1 ? "planet" : "planets")})";
        RingsLabel = $"Rings only ({ringsCount:N0})";
        ParadiseLabel = $"Paradise ({paradiseCount:N0})";
        Results = cards;
        int shown = cards.Count - pinnedCount;
        ResultCount = (total + pinnedCount == all.Count ? $"{total:N0} planets" : $"{total:N0} of {all.Count:N0} planets")
            + (pinnedCount > 0 ? $" · {pinnedCount:N0} pinned" : "");
        ShownNote = total > shown ? $"Showing the first {shown:N0} of {total:N0}. Pick a planet type or other filters to narrow the list." : "";
    }
}
