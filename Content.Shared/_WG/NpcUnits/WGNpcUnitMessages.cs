using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._WG.NpcUnits;

/// <summary>Asks the server to place one unit.</summary>
[Serializable, NetSerializable]
public sealed class WGNpcUnitSpawnRequestEvent(
    WGNpcUnitConfig config,
    ProtoId<WGNpcUnitPrototype>? preset,
    NetCoordinates coordinates,
    Direction direction) : EntityEventArgs
{
    public readonly WGNpcUnitConfig Config = config;

    /// <summary>The preset the unit was made from, whose traits and components it gets.</summary>
    public readonly ProtoId<WGNpcUnitPrototype>? Preset = preset;

    public readonly NetCoordinates Coordinates = coordinates;
    public readonly Direction Direction = direction;
}

/// <summary>Tells the admin whether the unit was placed, already localized.</summary>
[Serializable, NetSerializable]
public sealed class WGNpcUnitSpawnResultEvent(string message, bool isError) : EntityEventArgs
{
    public readonly string Message = message;
    public readonly bool IsError = isError;
}
