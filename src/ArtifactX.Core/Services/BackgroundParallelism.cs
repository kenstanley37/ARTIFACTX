using System;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactX.Core.Services;

/// <summary>
/// The parallel options for the big generator searches (nearby planets, creatures, cabinets, trade stock, ingredients):
/// every core but one, so the UI thread and the next page's own loading still get a core while a search runs. With
/// every core busy, the owner saw navigation wait seconds after leaving Planet Finder (2026-11-25).
/// </summary>
public static class BackgroundParallelism
{
    /// <summary>How many workers a search uses: every core but one (at least one).</summary>
    public static int Workers => Math.Max(1, Environment.ProcessorCount - 1);

    public static ParallelOptions Options(CancellationToken cancel = default) =>
        new() { MaxDegreeOfParallelism = Workers, CancellationToken = cancel };
}
