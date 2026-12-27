using HarmonyLib;
using Interactables.Interobjects;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    internal bool NativeGateB => _cabin is DiagonalCargoElevatorChamber;
    private Transform? _bridge;
    private Quaternion _bridgePose;

    // Move the network root: a child Transform alone never reaches a stock client.
    // Keep the actual docking point independent from the position of the panel.
    private void PositionGateBPanel(ElevatorDoor door,int index,Vector3 dock)
    {
        if (_settings.ButtonCenters == null) return;
        var panel = door.GetComponentInChildren<ElevatorPanel>(true);
        var box = panel.GetComponent<BoxCollider>();
        var t = door.transform;
        var target = t.TransformPoint(_settings.ButtonCenters[index]);
        t.position += target - box.transform.TransformPoint(box.center);
    }

    private void OpenGateBBridge()
    {
        _bridge = _cabin!.transform.Find("Trim_Elevator_GateB/Platform/Safety Rotation Axis");
        if (!_bridge || !_bridge!.Find("Bridge_safety"))
            throw new InvalidDataException("B 门翻板结构与当前游戏版本不匹配。");
        _bridgePose = _bridge.localRotation;
        _bridge.localRotation = Quaternion.identity;
    }

    // The native animator writes the hinge again during its fixed step.
    [HarmonyPatch(typeof(DiagonalCargoElevatorChamber), "FixedUpdate")]
    private static class GateBBridge
    {
        private static void Postfix(DiagonalCargoElevatorChamber __instance)
        {
            if (Routed.TryGetValue(__instance, out var lift) && lift._bridge)
                lift._bridge!.localRotation = Quaternion.identity;
        }
    }
}
