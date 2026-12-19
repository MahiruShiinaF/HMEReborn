using LabApi.Features.Wrappers;
using UnityEngine;

namespace ProjectMER.Features.Objects;

public class SchematicTeleportObject : MonoBehaviour
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Deadline> _nextUsePerPlayer = new();
    private sealed class Deadline { public double Until; }
    public float ArrivalOffsetY { get; set; }
    public string Id { get; set; }
    public float Cooldown { get; set; } = 5f;
    public List<string> Targets { get; set; } = [];
    public SchematicObject? SchematicObject { get; private set; }
    
    private void OnDestroy()
    {
        if (SchematicObject == null)
            return;
        if (SchematicObject.TeleportObjects.TryGetValue(Id, out var owner) && owner == this)
            SchematicObject.TeleportObjects.Remove(Id);
    }

    public void Register(SchematicObject? schematicObject)
    {
        if (schematicObject == null || SchematicObject != null)
            return;
        Id = Id?.Trim() ?? string.Empty;
        if (Id.Length == 0 || !schematicObject.TeleportObjects.TryAdd(Id, this))
        {
            Logger.Warn($"Ignored empty or duplicate teleporter '{Id}' in '{schematicObject.Name}'.");
            return;
        }
        SchematicObject = schematicObject;
    }
    
    public SchematicTeleportObject? GetRandomTarget()
    {
        if (Targets.Count == 0 || SchematicObject == null)
            return null;
        
        SchematicTeleportObject? choice = null;
        int count = 0;
        foreach (var id in Targets)
            if (!string.IsNullOrWhiteSpace(id) && SchematicObject.TeleportObjects.TryGetValue(id, out var point) &&
                point && point != this && UnityEngine.Random.Range(0, ++count) == 0) choice = point;
        return choice;
    }

    public void OnTriggerEnter(Collider other)
    {
        if (!other.CompareTag("Player"))
            return;
        
        Player? player = Player.Get(other.gameObject);
        if (player is null)
            return;

        if (_nextUsePerPlayer.TryGetValue(player, out var nextUse) && nextUse.Until > Time.realtimeSinceStartupAsDouble)
            return;

        SchematicTeleportObject? target = GetRandomTarget();
        if (target == null)
            return;

        double until = Time.realtimeSinceStartupAsDouble + Math.Max(.1f, Cooldown);
        _nextUsePerPlayer.GetValue(player, _ => new Deadline()).Until = until;
        target._nextUsePerPlayer.GetValue(player, _ => new Deadline()).Until = until;

        player.Position = target.transform.position + Vector3.up * target.ArrivalOffsetY;
        player.LookRotation = target.gameObject.transform.eulerAngles;
    }
}