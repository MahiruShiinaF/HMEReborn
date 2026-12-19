using System.Collections;
using LabApi.Features.Wrappers;
using LabApi.Features.Permissions;
using CommandSystem;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using UnityEngine;

namespace ProjectMER.Features.ToolGun;

internal static class ToolGunEdits
{
    private static readonly Dictionary<Player, MapEditorObject[]> Groups = new();
    private static readonly Dictionary<Player, History> Histories = new();
    private static readonly System.Reflection.PropertyInfo[] Tables = typeof(MapSchematic).GetProperties()
        .Where(p => typeof(IDictionary).IsAssignableFrom(p.PropertyType)).ToArray();

    // A map stores each type in its own dictionary, but removal is by ID across all types.
    internal static bool Current(MapEditorObject obj)
    {
        if (!obj || obj.Base == null || obj.MapName == null || obj.Id == null ||
            !MapUtils.LoadedMaps.TryGetValue(obj.MapName, out var map) || map.IsLoading ||
            !map.SpawnedObjects.Contains(obj) || !map.OwnsElement(obj.Id, obj.Base)) return false;
        int count = 0;
        foreach (var table in Tables)
            if (table.GetValue(map) is IDictionary entries && entries.Contains(obj.Id)) count++;
        return count == 1;
    }

    internal static void ClearGroup(Player player) => Groups.Remove(player);
    internal static void Forget(Player player) { Groups.Remove(player); Histories.Remove(player); }
    internal static void Reset() { Groups.Clear(); Histories.Clear(); }
    internal static int Count(Player player) => Groups.TryGetValue(player, out var group) ? group.Length : 1;

    internal static bool Select(Player player, ArraySegment<string> ids, out string response)
    {
        if (ids.Count > 32) { response = "最多同时选择 32 个对象。"; return false; }
        var objects = new List<MapEditorObject>();
        foreach (var id in ids)
        {
            if (!ToolGunHandler.TryResolve(id, out var obj, out response)) return false;
            if (!objects.Any(o => ReferenceEquals(o.Base, obj.Base))) objects.Add(obj);
        }
        if (objects.Count == 0) { response = "没有提供对象。"; return false; }
        ToolGunHandler.SelectObject(player, objects[0]);
        if (objects.Count > 1) Groups[player] = objects.ToArray();
        response = $"已选择 {objects.Count} 个对象。位置、旋转和缩放 add/set 会应用于全组，其他操作仅针对首个对象。";
        return true;
    }

    private sealed class History
    {
        internal readonly List<Edit> Undo = new(), Redo = new();
    }

    private sealed class Edit
    {
        internal readonly string Field;
        internal readonly MapEditorObject[] Items;
        private readonly Vector3[] _before, _after;
        private readonly int[] _generations;
        internal Edit(MapEditorObject[] items, string field, Vector3 value, bool add)
        {
            Items = items;
            Field = field;
            _before = items.Select(o => Read(o.Base)).ToArray();
            _after = _before.Select(v => add ? v + value : value).ToArray();
            _generations = items.Select(o => o.Map.Generation).ToArray();
        }
        private Vector3 Read(SerializableObject obj) => Field switch
        {
            "position" => obj.Position, "rotation" => obj.Rotation, "scale" => obj.Scale,
            _ => throw new InvalidOperationException()
        };

        private void Write(int index, Vector3 value)
        {
            var item = Items[index];
            switch (Field)
            {
                case "position": item.Base.Position = value; break;
                case "rotation": item.Base.Rotation = value; break;
                case "scale": item.Base.Scale = value; break;
            }
            item.UpdateObjectAndCopies();
        }

        internal bool Apply(bool undo, out string response)
        {
            var expected = undo ? _after : _before;
            var target = undo ? _before : _after;
            for (int i = 0; i < Items.Length; i++)
            {
                var obj = Items[i];
                if (!Current(obj) || obj.Map.Generation != _generations[i] || !Read(obj.Base).Equals(expected[i]))
                {
                    response = "对象已变更或地图已重载，未覆盖其他编辑。";
                    return false;
                }
                if (float.IsNaN(target[i].sqrMagnitude) || float.IsInfinity(target[i].sqrMagnitude))
                {
                    response = "数值无效或超出范围。";
                    return false;
                }
            }
            int index = 0;
            try
            {
                for (; index < Items.Length; ++index) Write(index, target[index]);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                for (; index >= 0; --index)
                    try { Write(index, expected[index]); } catch (Exception rollback) { Logger.Error(rollback); }
                response = "更新失败，已尝试恢复，请核对日志。";
                return false;
            }
            response = $"已更新 {Items.Length} 个对象，首个 {Field} = {target[0]:F3}";
            return true;
        }
    }

    internal static bool Transform(Player player, MapEditorObject first, string field, Vector3 value, bool add, out string response)
    {
        MapEditorObject[] items = Groups.TryGetValue(player, out var group) ? group : [first];
        if (!ReferenceEquals(first, items[0]) || items.Any(o => !Current(o)))
        {
            response = "选择中有失效对象，请重新选择。";
            return false;
        }
        var edit = new Edit(items, field, value, add);
        if (!edit.Apply(false, out response)) return false;
        if (!Histories.TryGetValue(player, out var history)) Histories[player] = history = new();
        history.Redo.Clear();
        if (history.Undo.Count >= 32) history.Undo.RemoveAt(0);
        history.Undo.Add(edit);
        return true;
    }

    internal static bool Replay(Player player, ICommandSender sender, bool redo, out string response)
    {
        response = "没有可用的变换记录。";
        if (!Histories.TryGetValue(player, out var history)) return false;
        var from = redo ? history.Redo : history.Undo;
        if (from.Count == 0) return false;
        var edit = from[from.Count - 1];
        if (!sender.HasAnyPermission("mpr." + edit.Field))
        {
            response = "缺少权限 mpr." + edit.Field;
            return false;
        }
        if (!edit.Apply(!redo, out response))
        {
            from.RemoveAt(from.Count - 1);
            return false;
        }
        from.RemoveAt(from.Count - 1);
        (redo ? history.Undo : history.Redo).Add(edit);
        return true;
    }
}
