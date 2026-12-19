using System.Collections;
using AdminToys;
using InventorySystem.Items;
using PlayerRoles;
using PlayerStatsSystem;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Features.Objects;

public sealed class DamageableObject : MonoBehaviour, IDestructible
{
    // for plugins
    public static event Action<DamageableObject> OnDamage;
    public static event Action<DamageableObject> OnDeath;
    public static event Action<DamageableObject> OnRegisterComplete;

    public uint NetworkId => _primitive.netId;
    public Vector3 CenterOfMass => transform.position;
    public int ObjectId;
    public SchematicObject? SchematicObject;

    public float Health = 100;
    public readonly HashSet<RoleTypeId> Roles = [];
    public bool RegistrationComplete { get; private set; }

    public readonly HashSet<ExplosionType> ExplosionTypes =
    [
        ExplosionType.Grenade,
        ExplosionType.SCP018,
        ExplosionType.PinkCandy,
        ExplosionType.Cola,
        ExplosionType.Disruptor,
        ExplosionType.Jailbird,
        ExplosionType.Custom
    ];

    public readonly HashSet<ItemType> Weapons = [];

    private static readonly WaitForEndOfFrame WaitForEndOfFrame = new WaitForEndOfFrame();
    private PrimitiveObjectToy _primitive;

    private void Awake()
    {
        _primitive = GetComponent<PrimitiveObjectToy>();
    }

    public bool Damage(float damage, DamageHandlerBase handler, Vector3 exactHitPos)
    {
        if (!RegistrationComplete)
            return false;
        if (Health <= 0)
            return false;
        if (handler is not AttackerDamageHandler attackerDamageHandler)
            return false;
        var role = attackerDamageHandler.Attacker.Role;
        if (!CheckDamagePerms(role))
            return false;
        switch (handler)
        {
            case ExplosionDamageHandler explosionDamageHandler
                when !CheckDamagePerms(explosionDamageHandler.ExplosionType):
            case FirearmDamageHandler firearmDamageHandler when !CheckDamagePerms(firearmDamageHandler.WeaponType):
                return false;
            default:
                ServerDamageObject(damage);
                return true;
        }
    }

    public void ServerDamageObject(float damage)
    {
        if (Health <= 0)
            return;
        Health -= damage;
        if (Health > 0)
        {
            OnDamage?.Invoke(this);
            if (SchematicObject != null)
                SchematicObject.RunActionsByEventId(ObjectId, nameof(OnDamage));
            return;
        }

        OnDeath?.Invoke(this);
        if (SchematicObject != null)
            SchematicObject.RunActionsByEventId(ObjectId, nameof(OnDeath));
    }

    public bool CheckDamagePerms(RoleTypeId roleType)
    {
        return Roles.Count == 0 || Roles.Contains(roleType);
    }

    public bool CheckDamagePerms(ItemType weapon)
    {
        return Weapons.Count == 0 || Weapons.Contains(weapon);
    }

    public bool CheckDamagePerms(ExplosionType explosionType)
    {
        return ExplosionTypes.Contains(explosionType);
    }

    public void RegisterChildDestructibles(List<SchematicBlockData>? blocks = null)
    {
        Dictionary<int,List<SchematicBlockData>>? index = null;
        if (blocks != null && SchematicObject)
        {
            index = new();
            foreach (var block in blocks)
            {
                if (!index.TryGetValue(block.ParentId, out var children))
                    index[block.ParentId] = children = [];
                children.Add(block);
            }
        }
        RegisterIndexed(index);
    }

    private bool _registering;
    internal void RegisterIndexed(Dictionary<int,List<SchematicBlockData>>? index)
    {
        if (_registering) return;
        _registering = true;
        StartCoroutine(RegisterOnce(index));
    }

    private IEnumerator RegisterOnce(Dictionary<int,List<SchematicBlockData>>? index)
    {
        var seen = new HashSet<Transform>();
        var pending = new Stack<(Transform Target, int? Id)>();
        pending.Push((transform, ObjectId));
        int budget = 64;
        while (pending.Count > 0)
        {
            if (budget-- == 0)
            {
                yield return WaitForEndOfFrame;
                budget = 63;
            }
            var (current, id) = pending.Pop();
            if (!current || !seen.Add(current)) continue;
            if (current != transform && current.TryGetComponent<DamageableObject>(out _)) continue;
            current.TryGetComponent<PlayerBlockerObject>(out var blocker);
            if (current != transform && !blocker && current.TryGetComponent(out Collider collider)
                && !collider.isTrigger && !current.TryGetComponent<SchematicTeleportObject>(out _)
                && !current.TryGetComponent<SchematicPlayerSpawnpointObject>(out _))
            {
                if (!current.TryGetComponent(out DamageableObjectChild childComponent))
                    childComponent = current.gameObject.AddComponent<DamageableObjectChild>();
                childComponent.Initialize(this);
            }
            // Visit logical edges first. Some network roots are detached from the Unity hierarchy.
            for (int i = 0; i < current.childCount; i++)
            {
                var child = current.GetChild(i);
                if (blocker && blocker.Hitbox && blocker.Hitbox.transform == child) continue;
                pending.Push((child, null));
            }
            if (id.HasValue && index != null && SchematicObject && index.TryGetValue(id.Value, out var children))
                foreach (var block in children)
                    if (SchematicObject!.ObjectFromId.TryGetValue(block.ObjectId, out var target) && target)
                        pending.Push((target, block.ObjectId));
        }
        _registering = false;
        RegistrationComplete = true;
        OnRegisterComplete?.Invoke(this);
    }
}
