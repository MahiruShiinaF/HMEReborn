using Interactables.Interobjects;
using Mirror;
using UnityEngine;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    // SL15 builds Gate A's 11.2 m lintel from local prefab data. BoxCollider
    // edits are server-only. Adjust the lower door's network pose only for
    // upper-floor viewers; the lower call panel needs its original height.
    private sealed class GateClearance : IDisposable
    {
        private static readonly Dictionary<NetworkIdentity, GateClearance> ByDoor = new();
        private readonly HashSet<int> _shortened = new();
        private readonly NetworkIdentity _lower;
        private readonly Vector3 _upper;
        private readonly float _scale;
        private float _next;
        private bool _moving;

        internal GateClearance(ElevatorDoor lower, Vector3 upper, float scale)
        {
            _lower = lower.GetComponent<NetworkIdentity>();
            _upper = upper;
            _scale = scale;
            ByDoor.Add(_lower, this);
        }

        internal static void OnShow(NetworkIdentity door, NetworkConnection connection)
        {
            if (ByDoor.Count == 0 || !ByDoor.TryGetValue(door, out var clearance) ||
                connection is not NetworkConnectionToClient client) return;
            // A fresh full spawn always resets the scale, even on re-show.
            clearance.Forget(client.connectionId);
            clearance.Sync(client);
        }

        internal void Update(ElevatorChamber cab)
        {
            bool moving = cab.CurSequence is ElevatorChamber.ElevatorSequence.MovingAway
                or ElevatorChamber.ElevatorSequence.Arriving;
            float now = Time.unscaledTime;
            if (now < _next && !(_moving && !moving)) return;
            _moving = moving;
            _next = now + .2f;
            foreach (var client in _lower.observers.Values)
            {
                if (!client.isReady || !client.identity) continue;
                // The local cabin stays at the departure floor until handoff.
                if (moving && cab.WorldspaceBounds.Contains(client.identity.transform.position)) continue;
                Sync(client);
            }
        }

        private void Sync(NetworkConnectionToClient client)
        {
            if (!client.identity) return;
            int id = client.connectionId;
            bool shortened = _shortened.Contains(id);
            var offset = client.identity.transform.position - _upper;
            bool nearUpper = offset.y >= (shortened ? -.75f : -.25f) &&
                offset.sqrMagnitude <= (shortened ? 400f : 256f);
            if (nearUpper == shortened) return;
            var pose = Pose(_lower);
            if (nearUpper) pose.scale.y *= _scale;
            client.Send(pose, Channels.Reliable);
            if (nearUpper) _shortened.Add(id);
            else _shortened.Remove(id);
        }

        internal void Forget(int connectionId) => _shortened.Remove(connectionId);
        public void Dispose() => ByDoor.Remove(_lower);
    }
}
