using ProjectMER.Features.Serializable.Schematics;
using ProjectMER.Features.Enums;

namespace ProjectMER.Performance;

/// <summary>
/// EPO identity and cost buckets for the three supported native lift families.
/// Keeping the buckets separate lets the adaptive scheduler learn each lift's
/// real spawn and runtime cost instead of mixing the short Gate A ride with the
/// exposed cargo and nuke cabins.
/// </summary>
internal static class ElevatorPerformanceOptimization
{
    internal const string GateA = "EPO:ElevatorGateA";
    internal const string ServerRoom = "EPO:ServerRoomCargo";
    internal const string Nuke = "EPO:Nuke";

    internal static string? FromCabin(string? cabinPrefab) => cabinPrefab switch
    {
        "Elevator Gate A Chamber" => GateA,
        "ElevatorChamberCargo" => ServerRoom,
        "ElevatorChamberNuke" => Nuke,
        _ => null
    };

    internal static string? FromAsset(uint assetId) => assetId switch
    {
        2731931609u => GateA,
        1323017091u => ServerRoom,
        912031041u => Nuke,
        _ => null
    };

    internal static string? Profile(SchematicBlockData block)
    {
        if (block.BlockType != BlockType.NativeLift || block.Properties == null ||
            !block.Properties.TryGetValue("CabinPrefab", out var value)) return null;
        return FromCabin(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }
}
