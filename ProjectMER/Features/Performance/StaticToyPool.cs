using Mirror;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Performance;

// Only HMER-owned, childless client anchors. Never pool a spawned Mirror identity,
// interactive object or a user-supplied prefab. Return before Unity starts teardown.
internal static class StaticToyPool
{
    private static readonly Queue<(ClientSideToyAnchor Anchor, float Since)> Boxes = new(), Plain = new();
    internal static int Count => Boxes.Count + Plain.Count;
    internal static int Reused { get; private set; }

    internal static ClientSideToyAnchor Rent(SchematicBlockData block, bool box)
    {
        var queue = box ? Boxes : Plain;
        while (queue.Count > 0)
        {
            var anchor = queue.Dequeue().Anchor;
            if (!anchor) continue;
            anchor.NetId = NetworkIdentity.GetNextNetworkId();
            anchor.gameObject.SetActive(true);
            Reused++;
            return anchor;
        }
        return block.CreateClientSideToyAnchor();
    }

    internal static void Return(ClientSideToyAnchor anchor)
    {
        if (!anchor || Count >= 1024 || anchor.transform.childCount != 0) return;
        bool box = anchor.TryGetComponent<BoxCollider>(out var collider);
        if (anchor.GetComponents<Component>().Length != (box ? 3 : 2) || anchor.gameObject.layer != 0 ||
            (box && (collider.isTrigger || collider.sharedMaterial))) return;
        ClientSideToyManager.Unregister(anchor.NetId);
        anchor.NetId = 0;
        anchor.gameObject.SetActive(false);
        anchor.transform.SetParent(null, false);
        if (box)
        {
            collider.center = Vector3.zero;
            collider.size = Vector3.one;
            collider.enabled = true;
        }
        (box ? Boxes : Plain).Enqueue((anchor, Time.unscaledTime));
    }

    internal static void Trim(float now, bool clear = false)
    {
        void Expire(Queue<(ClientSideToyAnchor Anchor, float Since)> queue)
        {
            int budget = clear ? int.MaxValue : 64;
            while (budget-- > 0 && queue.Count > 0 && (clear || now - queue.Peek().Since >= 90f))
            {
                var anchor = queue.Dequeue().Anchor;
                if (anchor) UnityEngine.Object.Destroy(anchor.gameObject);
            }
        }
        Expire(Boxes);
        Expire(Plain);
    }
}
