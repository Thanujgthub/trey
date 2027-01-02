using System.Net;

namespace Trey.Core;

public sealed record TreyOptions(string DataFolder, string LaptopName, string AppVersion, string DefaultReceivedFolder)
{
    /// <summary>Finds an adb.exe for the cable. Asked again while there is none, so one that is put there later needs no restart.</summary>
    public Func<string?>? Adb { get; init; }

    /// <summary>The phone app that came with it, for the set-up by cable.</summary>
    public string? PhoneApk { get; init; }

    /// <summary>Tests only: the set-up by cable takes emulators, and nothing else.</summary>
    public bool Emulators { get; init; }

    /// <summary>Tests only: dial just these, no searching, no broadcast.</summary>
    public IReadOnlyList<IPEndPoint>? OnlyEndpoints { get; init; }

    internal IReadOnlyList<IPEndPoint>? ProbeTargets { get; init; }
    /// <summary>Tests only, with <see cref="ProbeTargets"/>: who is asked one by one when the broadcast stays empty.</summary>
    internal IReadOnlyList<IPEndPoint>? SweepTargets { get; init; }
    internal int? AdbPort { get; init; }
    internal TimeSpan RoundGap { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan SlowGap { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan SlowAfter { get; init; } = TimeSpan.FromMinutes(2);
    internal TimeSpan SweepEvery { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
    internal TimeSpan PingIdle { get; init; } = TimeSpan.FromSeconds(20);
    internal TimeSpan PingAway { get; init; } = TimeSpan.FromSeconds(35);
    internal TimeSpan PongWait { get; init; } = TimeSpan.FromSeconds(8);
    internal TimeSpan PokeStale { get; init; } = TimeSpan.FromSeconds(5);
    internal TimeSpan PokeWait { get; init; } = TimeSpan.FromSeconds(3.5);
    internal TimeSpan VersionRetry { get; init; } = TimeSpan.FromSeconds(60);
    internal TimeSpan LaneTtl { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan LaneIdleTtl { get; init; } = TimeSpan.FromSeconds(60);
    internal TimeSpan SpareTtl { get; init; } = TimeSpan.FromSeconds(40);
    internal TimeSpan PairTimeout { get; init; } = TimeSpan.FromSeconds(120);
    internal TimeSpan FindEvery { get; init; } = TimeSpan.FromSeconds(1.5);
    internal TimeSpan FoundTtl { get; init; } = TimeSpan.FromSeconds(6);
    internal TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(150);
    internal TimeSpan RingFor { get; init; } = TimeSpan.FromSeconds(65);
    internal TimeSpan SetupEvery { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>A paste waits for it, so it is short. The phone needs a moment to come to the front and read, and gives up after 1.2 s.</summary>
    internal TimeSpan PullTimeout { get; init; } = TimeSpan.FromMilliseconds(800);
    internal TimeSpan PipeStall { get; init; } = TimeSpan.FromSeconds(30);
}
