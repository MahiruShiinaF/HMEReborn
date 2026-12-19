using Interactables.Interobjects;
using UnityEngine;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Elevators;

namespace ProjectMER.Features.Objects;

// The client already simulates the native lift. Only the local offset is networked.
public sealed class ElevatorBinding : MonoBehaviour
{
    public ElevatorChamber Chamber { get; private set; } = null!;
    public int Level { get; private set; }
    public bool IsButton { get; private set; }

    private IndependentElevatorLayout? _independent;

    internal void BindIndependent(IndependentElevatorLayout independent, int level, bool button)
    {
        _independent = independent;
        Level = level;
        IsButton = button;
    }

    internal static Transform? Resolve(Dictionary<string, object> properties, Transform parent, GameObject anchor)
    {
        string groupName = properties.TryGetValue("Group", out var groupValue)
            ? Convert.ToString(groupValue) ?? string.Empty : string.Empty;
        string mode = properties.TryGetValue("Mode", out var modeValue)
            ? Convert.ToString(modeValue) ?? string.Empty : string.Empty;
        if (!IndependentElevatorLayout.TryReadLevel(properties, out int level))
        {
            Logger.Warn($"Elevator binding '{groupName}' has an invalid Level.");
            return null;
        }
        bool landing = string.Equals(mode, "Landing", StringComparison.OrdinalIgnoreCase);
        bool landingButton = string.Equals(mode, "LandingButton", StringComparison.OrdinalIgnoreCase);
        bool cabinButton = string.Equals(mode, "CabinButton", StringComparison.OrdinalIgnoreCase);
        bool callButton = string.Equals(mode, "Call", StringComparison.OrdinalIgnoreCase);
        bool cabin = string.Equals(mode, "Cabin", StringComparison.OrdinalIgnoreCase);
        if (!(landing || landingButton || cabinButton || callButton || cabin))
        {
            Logger.Warn($"Elevator binding '{groupName}' has unknown mode '{mode}'.");
            return null;
        }

        if (landing || landingButton)
        {
            // A landing binding must name a concrete door level. -1 is only
            // meaningful for a call button/cabin destination.
            if (level < 0)
            {
                Logger.Warn($"Elevator landing binding '{groupName}' requires a non-negative level.");
                return null;
            }
        }

        if (!Enum.TryParse(groupName, true, out ElevatorGroup group) ||
            !ElevatorChamber.TryGetChamber(group, out var chamber) || !chamber ||
            level < -1 || level >= chamber.LevelCount)
        {
            Logger.Warn($"Elevator binding '{groupName}/{mode}/{level}' has no matching native chamber.");
            return null;
        }

        var binding = anchor.AddComponent<ElevatorBinding>();
        binding.Chamber = chamber;
        binding.Level = level;
        binding.IsButton = callButton || cabinButton || landingButton;
        if (landing || landingButton)
        {
            if (chamber.TryGetDoorAtLevel(level, out var door) && door)
                return door.transform;

            Logger.Warn($"Elevator binding '{groupName}' has no door at stop {level}.");
            return null;
        }

        if (cabin || cabinButton) return chamber.transform;
        return callButton ? parent : null;
    }

    private InteractableToy? _toy;

    internal void Subscribe()
    {
        _toy = InteractableToy.Get(GetComponent<AdminToys.InvisibleInteractableToy>());
        if (_toy == null)
        {
            Logger.Warn($"Elevator binding '{name}' could not attach its interaction handler.");
            return;
        }
        _toy.OnInteracted += OnPressed;
    }

    private void OnPressed(Player player) => TryCall();

    private void OnDestroy()
    {
        if (_toy != null) _toy.OnInteracted -= OnPressed;
    }

    public bool TryCall()
    {
        if (!IsButton) return false;
        if (_independent != null)
            return _independent.IsReady && _independent.Controller?.RequestFloor(Level) == true;

        if (!Chamber || !Chamber.IsReadyForUserInput || Chamber.ActiveLocksAnyDoors != 0)
            return false;
        int target = Level < 0 ? Chamber.NextLevel : Level;
        if (target == Chamber.DestinationLevel || target >= Chamber.LevelCount) return false;
        Chamber.ServerSetDestination(target, false);
        return true;
    }
}
