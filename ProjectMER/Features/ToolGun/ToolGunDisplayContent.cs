using System.Globalization;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;

namespace ProjectMER.Features.ToolGun;

internal enum ToolGunMode { Ready, Create, Select, Delete }

internal readonly struct ToolGunDisplayContent
{
    internal readonly ToolGunMode Mode;
    internal readonly string Target, Badge, Selection, Position, Rotation, Scale, Controls;

    internal ToolGunDisplayContent(ToolGunMode mode, string target, string badge, string selection,
        string position, string rotation, string scale, string controls)
    {
        Mode = mode;
        Target = target;
        Badge = badge;
        Selection = selection;
        Position = position;
        Rotation = rotation;
        Scale = scale;
        Controls = controls;
    }

    // Estimate the line width in full-width characters. Keep complete text elements when eliding a name.
    internal static string PlainLabel(string? value, int limit)
    {
        if (limit < 1) return string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return "—";
        string text = value!.Replace('<', '‹').Replace('>', '›');
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) || c is '\u2028' or '\u2029' || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                text = text.Replace(c, ' ');
        }
        text = text.Trim();
        if (text.Length == 0) return "—";
        int width = 0, cut = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            int index = elements.ElementIndex;
            if (width <= (limit - 1) * 100) cut = index;
            char c = text[index];
            width += c switch
            {
                ' ' => 35,
                'w' or 'm' or 'M' or 'W' => 100,
                >= 'A' and <= 'Z' => 78,
                <= '~' => 65,
                _ => 100,
            };
            if (width > limit * 100) return text.Substring(0, cut) + "…";
        }
        return text;
    }
}

// One reader per panel. Only rebuild the labels whose source data has changed.
internal sealed class ToolGunContentReader
{
    private static readonly Dictionary<ToolGunObjectType, string> Badges = ToolGunItem.TypesDictionary.Keys
        .ToDictionary(type => type, type => $"{(int)type + 1:00} / {ToolGunItem.TypesDictionary.Count:00}");
    private static readonly Dictionary<Type, string> Names = ToolGunItem.TypesDictionary
        .ToDictionary(pair => pair.Value, pair => TypeName(pair.Key));
    private string? _target, _badge, _name, _map, _id;
    private string _targetText = "", _badgeText = "", _selectionText = "";
    internal MapEditorObject? Aimed { get; private set; }
    internal string? Placement { get; private set; }
    private int _count;
    private VectorLabel _position, _rotation, _scale;

    internal ToolGunDisplayContent Read(Player player, ToolGunItem gun)
    {
        ToolGunMode mode = gun.CreateMode ? ToolGunMode.Create : gun.SelectMode ? ToolGunMode.Select
            : gun.DeleteMode ? ToolGunMode.Delete : ToolGunMode.Ready;
        Aimed = null;
        Placement = null;
        string target, badge, controls;
        if (mode == ToolGunMode.Create)
        {
            var type = gun.SelectedObjectToSpawn;
            bool schematic = type == ToolGunObjectType.Schematic;
            string? name = schematic ? gun.GetSchematicName(player) : TypeName(type);
            if (schematic) Placement = name;
            target = name ?? "暂无预制件";
            badge = Badges[type];
            controls = name == null ? "暂无可放置的预制件  ·  换弹或丢弃切换类型"
                : schematic ? "点击放置 · 关灯瞄准后换弹 / 丢弃切预制件"
                : "点击放置  ·  换弹上一类  ·  丢弃下一类";
        }
        else if (mode is ToolGunMode.Select or ToolGunMode.Delete)
        {
            bool hit = ToolGunHandler.TryGetMapObject(player, out var aimed);
            if (hit) Aimed = aimed;
            target = hit ? ObjectName(aimed) : "未指向可编辑对象";
            badge = hit ? aimed.Id : "";
            controls = mode == ToolGunMode.Select
                ? "点击选择 · 点空取消 · 换弹 / 丢弃切换类型"
                : hit ? "点击删除准星目标  ·  打开手电返回创建" : "请先指向可编辑对象  ·  打开手电返回创建";
        }
        else
        {
            Placement = gun.GetSchematicName(player);
            target = Placement ?? "暂无预制件";
            badge = gun.SelectedObjectToSpawn == ToolGunObjectType.Schematic ? gun.CatalogIndex(player) : "预览";
            controls = "换弹 / 丢弃选模型 · 开灯松瞄准后点击放置";
        }

        if (_target != target)
        {
            _target = target;
            _targetText = ToolGunDisplayContent.PlainLabel(target, 11);
        }
        if (_badge != badge)
        {
            _badge = badge;
            _badgeText = string.IsNullOrEmpty(badge) ? "" : ToolGunDisplayContent.PlainLabel(badge, 8);
        }

        if (!ToolGunHandler.TryGetSelectedMapObject(player, out MapEditorObject selected) || selected.Base == null)
            return new(mode, _targetText, _badgeText, "未选中对象", _position.Format(player.Position), "", "", controls);

        string selectedName = ObjectName(selected);
        int count = ToolGunEdits.Count(player);
        if (_count != count || _name != selectedName || _map != selected.MapName || _id != selected.Id)
        {
            _count = count;
            _name = selectedName;
            _map = selected.MapName;
            _id = selected.Id;
            _selectionText = $"已选{count}  {ToolGunDisplayContent.PlainLabel(_name, 6)}  /  " +
                $"{ToolGunDisplayContent.PlainLabel(_map, 4)}  #{ToolGunDisplayContent.PlainLabel(_id, 6)}";
        }
        return new(mode, _targetText, _badgeText, _selectionText, _position.Format(selected.transform.position),
            _rotation.Format(selected.Base.Rotation), _scale.Format(selected.Base.Scale, 1000), controls);
    }

    private static string ObjectName(MapEditorObject obj) => obj.Base is SerializableSchematic schematic
        ? schematic.SchematicName : Names.TryGetValue(obj.Base.GetType(), out var name) ? name : "地图对象";

    private static string TypeName(ToolGunObjectType type) => type switch
    {
        ToolGunObjectType.Schematic => "预制件",
        ToolGunObjectType.Primitive => "基础图元",
        ToolGunObjectType.Light => "灯光",
        ToolGunObjectType.Door => "门",
        ToolGunObjectType.Workstation => "工作站",
        ToolGunObjectType.ItemSpawnpoint => "物品生成点",
        ToolGunObjectType.PlayerSpawnpoint => "玩家生成点",
        ToolGunObjectType.Capybara => "水豚",
        ToolGunObjectType.Text => "文字",
        ToolGunObjectType.Scp079Camera => "监控摄像头",
        ToolGunObjectType.ShootingTarget => "射击靶",
        ToolGunObjectType.Locker => "储物柜",
        ToolGunObjectType.Teleport => "传送点",
        ToolGunObjectType.Interactable => "交互对象",
        ToolGunObjectType.Waypoint => "路径点",
        ToolGunObjectType.PlayerBlocker => "玩家阻挡区",
        ToolGunObjectType.Generator => "发电机",
        ToolGunObjectType.TeslaGate => "电网",
        _ => "地图对象",
    };

    private struct VectorLabel
    {
        private Vector3 _last;
        private string? _text;

        internal string Format(Vector3 value, int precision = 100)
        {
            var rounded = new Vector3(Mathf.Round(value.x * precision), Mathf.Round(value.y * precision),
                Mathf.Round(value.z * precision)) / precision;
            if (_text != null && _last.Equals(rounded)) return _text;
            _last = rounded;
            return _text = string.Format(CultureInfo.InvariantCulture, "{0,8:0.0##}  {1,8:0.0##}  {2,8:0.0##}",
                rounded.x, rounded.y, rounded.z);
        }
    }
}
