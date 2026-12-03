using ArtifactX.Core.NmsModels;
using ArtifactX.Core.Services;
using ArtifactX.Core.Universe;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactX.WinUI3.Services;

/// <summary>
/// Every body in the systems around the player, from the game's generator (NearbySystems,
/// PlanetTypesService.Undiscovered: the same port the Ingredient Finder searches with), for the Planet Finder. Worked
/// out off the UI thread and kept for the last region and reach, so going back to the Planet Finder in the same region
/// doesn't work out ~24,000 bodies again (the app builds a new page per visit). Dropped on a game data rebuild.
/// </summary>
public static class NearbyPlanetsService
{
    /// <summary>How many of the nearest systems' planets a reach of 1 adds (2026-11-14, the owner: half of the
    /// ~47,000 bodies of the region and its neighbours is plenty): about 24,000 bodies within ~570 ly.</summary>
    public const int NearbySystemCount = 5000;

    private static readonly object Lock = new();
    private static (ulong Region, int Reach, IReadOnlyList<KnownPlanet> Bodies)? _last;

    static NearbyPlanetsService() => CatalogService.Reloaded += () => { lock (Lock) _last = null; };

    /// <summary>
    /// The bodies within <paramref name="reach"/> regions of <paramref name="from"/> (0 = its region; 1 = it and the
    /// regions around it, the <see cref="NearbySystemCount"/> nearest systems), or null without the galaxy settings.
    /// The same region and reach as last time answer at once. Throws OperationCanceledException when cancelled.
    /// </summary>
    public static async Task<IReadOnlyList<KnownPlanet>?> GetAsync(ulong from, int reach, CancellationToken cancel)
    {
        ulong region = RegionMapService.RegionKey(from);
        lock (Lock)
            if (_last is { } last && last.Region == region && last.Reach == reach) return last.Bodies;
        await PlanetTypesService.EnsureLoadedAsync();
        if (await CatalogService.GetGalaxyGenerationSettingsAsync() is not { } settings) return null;
        cancel.ThrowIfCancellationRequested();
        var found = await Task.Run(() =>
        {
            var bodies = new ConcurrentBag<KnownPlanet>();
            // The region and the ones around hold ~10,000 systems; the nearest 5,000 give ~24,000 bodies (build
            // 185034, 2026-11-14: their types in ~0.2 s, their weather, life and sentinels in 29 ms more).
            var systems = NearbySystems.Around(from, reach, settings);
            if (reach > 0)
                systems = systems.OrderBy(s => NmsPlanets.DistanceLightYears(from, s.SystemAddress) ?? double.MaxValue).Take(NearbySystemCount);
            Parallel.ForEach(systems, BackgroundParallelism.Options(cancel), system =>
            {
                UniverseInfo.For(system.SystemAddress); // the star, economy and race pickers read these afterwards
                foreach (var body in PlanetTypesService.Undiscovered(system.SystemAddress, Array.Empty<int>())) bodies.Add(body);
            });
            return (IReadOnlyList<KnownPlanet>)bodies.ToList();
        }, cancel);
        lock (Lock) _last = (region, reach, found);
        return found;
    }
}
