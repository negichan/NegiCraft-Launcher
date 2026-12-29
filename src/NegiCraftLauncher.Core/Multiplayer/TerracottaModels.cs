using System.Collections.Generic;

namespace NegiCraftLauncher.Core.Multiplayer;

public enum TerracottaStateKind
{
    Waiting,
    HostScanning,
    HostStarting,
    HostOk,
    GuestConnecting,
    GuestStarting,
    GuestOk,
    Exception,
}

public enum TerracottaExceptionKind
{
    PingHostFail = 0,
    PingHostRst = 1,
    GuestEasytierCrash = 2,
    HostEasytierCrash = 3,
    PingServerRst = 4,
    ScaffoldingInvalidResponse = 5,
    Unknown = -1,
}

public enum TerracottaDifficulty
{
    Unknown,
    Easiest,
    Simple,
    Medium,
    Tough,
}

public sealed record TerracottaProfile(
    string MachineId,
    string Name,
    string Vendor,
    string Kind);

public sealed record TerracottaState(
    TerracottaStateKind Kind,
    long Index,
    string? RoomCode,
    string? Url,
    TerracottaDifficulty Difficulty,
    TerracottaExceptionKind ExceptionKind,
    IReadOnlyList<TerracottaProfile> Profiles)
{
    public static TerracottaState Waiting { get; } = new(
        TerracottaStateKind.Waiting,
        0,
        null,
        null,
        TerracottaDifficulty.Unknown,
        TerracottaExceptionKind.Unknown,
        []);
}
