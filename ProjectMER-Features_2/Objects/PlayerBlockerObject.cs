using AdminToys;
using LabApi.Features.Wrappers;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using PrimitiveObjectToy = AdminToys.PrimitiveObjectToy;

namespace ProjectMER.Features.Objects;

// Only track players for whom this object has actually overridden collision.
// A role change can replace the CharacterController without changing Player.
internal sealed class PlayerCollisionFilter
{
    private readonly Dictionary<Player, (Collider? Body, Collider? Surface)> _ignored = [];

    private static void Restore((Collider? Body, Collider? Surface) pair)
    {
        if (pair.Body && pair.Surface && pair.Body!.enabled && pair.Surface!.enabled &&
            Physics.GetIgnoreCollision(pair.Body, pair.Surface))
            Physics.IgnoreCollision(pair.Body, pair.Surface, false);
    }

    internal void Forget(Player player)
    {
        if (_ignored.TryGetValue(player, out var pair))
        {
            _ignored.Remove(player);
            Restore(pair);
        }
    }

    internal void Clear()
    {
        foreach (var pair in _ignored.Values) Restore(pair);
        _ignored.Clear();
    }

    internal void Apply(PrimitiveObjectToy toy, Player player, bool ignore)
    {
        if (!toy || player == null || player.IsDestroyed) return;
        var body = (player.RoleBase as IFpcRole)?.FpcModule.CharController;
        var surface = toy._collider;
        bool previous = _ignored.TryGetValue(player, out var old);
        ignore &= body != null;
        if (!ignore && !previous) return;

        if (previous && (!ignore || body != old.Body || surface != old.Surface))
            Forget(player);

        var connection = player.ConnectionToClient;
        if (connection != null && connection.isReady && toy.netId != 0)
        {
            var identity = toy.netIdentity;
            bool observing = identity.observers.ContainsKey(connection.connectionId);
            if (ignore && observing)
            {
                connection.RemoveFromObserving(identity, false);
                identity.RemoveObserver(connection);
            }
            else if (!ignore && !observing)
                identity.AddObserver(connection);
        }
        if (!ignore) return;
        _ignored[player] = (body, surface);
        if (body && surface && body!.enabled && surface.enabled && !Physics.GetIgnoreCollision(body, surface))
            Physics.IgnoreCollision(body, surface, true);
    }
}

public sealed class PlayerBlockerObject : MonoBehaviour
{
    public static readonly List<PlayerBlockerObject> AllPlayerBlockers = [];
    public bool BulletsAllowed = true;
    public bool ItemsAllowed = true;
    public HashSet<RoleTypeId> Roles = [];
    public PrimitiveObjectToy? Hitbox { get; private set; }
    private readonly PlayerCollisionFilter _filter = new();
    private PrimitiveObjectToy _primitive = null!;

    private void Awake() => _primitive = GetComponent<PrimitiveObjectToy>();

    public void Start()
    {
        AllPlayerBlockers.Add(this);
        UpdateState();
    }

    public void OnDestroy()
    {
        CancelInvoke();
        AllPlayerBlockers.Remove(this);
        _filter.Clear();
        RemoveHitbox();
    }

    public void HideForPlayer(Player player) => _filter.Apply(_primitive, player, true);
    public void ShowForPlayer(Player player) => _filter.Apply(_primitive, player, false);
    internal void Forget(Player player) => _filter.Forget(player);

    public void UpdateVisibility()
    {
        if (!this || !_primitive || ProjectMER.Singleton == null) return;
        foreach (var player in Player.ReadyList)
            if (player != null && !player.IsDestroyed)
                _filter.Apply(_primitive, player, Roles.Contains(player.Role));
    }

    private void RemoveHitbox()
    {
        var hitbox = Hitbox;
        Hitbox = null;
        if (!hitbox) return;
        hitbox!.NetworkPrimitiveFlags = PrimitiveFlags.None;
        if (hitbox.netId != 0 && NetworkServer.active) NetworkServer.Destroy(hitbox.gameObject);
        else Destroy(hitbox.gameObject);
    }

    public void UpdateState()
    {
        if (!_primitive) return;
        gameObject.layer = LayerMask.NameToLayer(ItemsAllowed ? "InvisibleCollider" : BulletsAllowed ? "Fence" : "Default");
        // Configure the layer immediately, but spawn the secondary toy only after the parent has an id.
        if (_primitive.netId == 0) return;
        if (ItemsAllowed && !BulletsAllowed)
        {
            if (!Hitbox)
                Hitbox = Instantiate(PrefabManager.PrimitiveObject, transform);
            Hitbox!.NetworkPrimitiveType = _primitive.NetworkPrimitiveType;
            Hitbox.NetworkPrimitiveFlags = PrimitiveFlags.Collidable;
            Hitbox.gameObject.layer = LayerMask.NameToLayer("Hitbox");
            Hitbox.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            // The child inherits scale. Inset by at most one centimetre without flipping thin slabs.
            static float Inset(float axis) => 1f - Mathf.Min(.1f, .01f / Mathf.Max(Mathf.Abs(axis), .00001f));
            var scale = transform.lossyScale;
            Hitbox.transform.localScale = new Vector3(Inset(scale.x), Inset(scale.y), Inset(scale.z));
            if (Hitbox.netId == 0) NetworkServer.Spawn(Hitbox.gameObject);
            PlaneCollision.Apply(Hitbox);
        }
        else RemoveHitbox();
        PlaneCollision.Apply(_primitive);
        if (!IsInvoking(nameof(UpdateVisibility)))
            Invoke(nameof(UpdateVisibility), .05f);
    }
}
