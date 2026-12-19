using AdminToys;
using CustomPlayerEffects;
using LabApi.Features.Wrappers;
using Mirror;
using PlayerRoles;
using UnityEngine;
using PrimitiveObjectToy = AdminToys.PrimitiveObjectToy;

namespace ProjectMER.Features.Objects;

public sealed class PassableObject : MonoBehaviour
{
    public static readonly List<PassableObject> AllPassableObjects = [];
    public const string ColliderName = "Scp106PassableObject4jnrthfddfgmrt";
    private readonly PlayerCollisionFilter _filter = new();
    private PrimitiveObjectToy _visual = null!;
    public PrimitiveObjectToy Collider { get; private set; } = null!;
    public bool Scp106Passable { get; set; }
    public bool GhostlyPassable { get; set; }
    public bool Collidable { get; private set; }

    private void Awake()
    {
        _visual = GetComponent<PrimitiveObjectToy>();
        Collidable = (_visual.NetworkPrimitiveFlags & PrimitiveFlags.Collidable) != 0;
        _visual.NetworkPrimitiveFlags &= ~PrimitiveFlags.Collidable;
    }

    private void Start()
    {
        Collider = Instantiate(PrefabManager.PrimitiveObject, transform);
        Collider.gameObject.name = ColliderName;
        Collider.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        Collider.transform.localScale = Vector3.one;
        Collider.NetworkIsStatic = true;
        Refresh();
        NetworkServer.Spawn(Collider.gameObject);
        AllPassableObjects.Add(this);
    }

    public void OnDestroy()
    {
        CancelInvoke();
        AllPassableObjects.Remove(this);
        _filter.Clear();
        if (!Collider) return;
        if (Collider.netId != 0 && NetworkServer.active) NetworkServer.Destroy(Collider.gameObject);
        else Destroy(Collider.gameObject);
    }

    public void SetCollidable(bool value)
    {
        if (value == Collidable) return;
        Collidable = value;
        Refresh();
    }

    public void Refresh()
    {
        if (!_visual) return;
        _visual.NetworkPrimitiveFlags &= ~PrimitiveFlags.Collidable;
        if (!Collider) return;
        Collider.NetworkPrimitiveType = _visual.NetworkPrimitiveType;
        Collider.NetworkPrimitiveFlags = Collidable ? PrimitiveFlags.Collidable : PrimitiveFlags.None;
        if (Collidable) PlaneCollision.Apply(Collider);
        if (!IsInvoking(nameof(RefreshPlayers)))
            Invoke(nameof(RefreshPlayers), .05f);
    }

    private void RefreshPlayers()
    {
        if (!this || !Collider || ProjectMER.Singleton == null) return;
        foreach (var player in Player.ReadyList)
            RefreshPassableFor(player);
    }

    internal void Forget(Player player) => _filter.Forget(player);

    public void SetPassableFor(Player player, bool canPassable) =>
        _filter.Apply(Collider, player, Collidable && canPassable);

    public void RefreshPassableFor(Player player) => RefreshPassableFor(player, null);

    internal void RefreshPassableFor(Player player, bool? ghostly)
    {
        if (player == null || player.IsDestroyed) return;
        SetPassableFor(player, (Scp106Passable && player.Role == RoleTypeId.Scp106) ||
                               (GhostlyPassable && (ghostly ?? player.HasEffect<Ghostly>())));
    }
}
