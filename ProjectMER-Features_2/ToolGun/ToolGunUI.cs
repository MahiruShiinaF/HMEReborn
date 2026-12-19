using System.Reflection;
using System.Text;
using LabApi.Features.Wrappers;
using NorthwoodLib.Pools;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using UnityEngine;
using YamlDotNet.Serialization;

namespace ProjectMER.Features.ToolGun;

public static class ToolGunUI
{
	// Legacy API for plugins explicitly requesting a text hint.
	public static string GetHintHUD(Player player)
	{
		var lines = new List<string>();
		int offset = 0;
		if (ToolGunHandler.TryGetSelectedMapObject(player, out var selected))
		{
			var instance = selected.Base;
			var properties = instance.GetType().GetProperties().ToList();
			offset = properties.Count(x => !Attribute.IsDefined(x, typeof(YamlIgnoreAttribute))) + 4;
			lines.Add($"MapName: {MapUtils.GetColoredMapName(selected.MapName)}");
			lines.Add($"ID: {MapUtils.GetColoredString(selected.Id)}");
			lines.AddRange(properties.GetColoredProperties(instance));
		}

		bool holding = player.CurrentItem.IsToolGun(out ToolGunItem toolGun);
		if (holding)
		{
			if (lines.Count > 0) lines.Add(string.Empty);
			lines.Add(GetToolGunModeString(player, toolGun));
			lines.Add($"{player.Position:F3}");
			lines.Add(GetRoomString(player));
		}

		var sb = StringBuilderPool.Shared.Rent();
		sb.Append("<font=\"LiberationSans SDF\">");
		for (int i = 0; i < 36 - offset; i++) sb.AppendLine("<size=50%> </size>");
		for (int i = 0; i < lines.Count; i++)
		{
			if (lines[i].Length > 0) sb.Append("<size=50%>").Append(lines[i]).Append("</size>");
			if (i < lines.Count - 1 || !holding) sb.AppendLine();
		}
		if (!holding && offset > 0) sb.AppendLine();
		if (holding) sb.Append("</font>");
		return StringBuilderPool.Shared.ToStringReturn(sb);
	}

	private static string GetToolGunModeString(Player player, ToolGunItem toolGun)
	{
		if (toolGun.CreateMode)
		{
			string output = toolGun.SelectedObjectToSpawn == ToolGunObjectType.Schematic
				? toolGun.GetSchematicName(player) ?? "暂无预制件" : toolGun.SelectedObjectToSpawn.ToString();
			return $"<color=green>CREATE</color>\n<color=yellow>{output}</color>";
		}

		string name = " ";
		if (ToolGunHandler.TryGetMapObject(player, out var mapEditorObject))
		{
			name = mapEditorObject.TryGetComponent(out SchematicObject schematicObject)
				? schematicObject.Name.ToUpper()
				: mapEditorObject.Base.GetType().Name.Replace("Serializable", "").ToUpper();
		}

		if (toolGun.DeleteMode)
			return $"<color=red>DELETE</color>\n<color=yellow>{name}</color>";

		if (toolGun.SelectMode)
			return $"<color=yellow>SELECT</color>\n<color=yellow>{name}</color>";

		return "\n ";
	}

	private static string GetRoomString(Player player)
	{
		Room room = RoomExtensions.GetRoomAtPosition(player.Camera.transform.position);
		ExtendedRoomName name = room.GetExtendedRoomName();
		List<Room> list = ListPool<Room>.Shared.Rent(Room.List.Where(
			x => x.Base != null 
			     && x.Zone == room.Zone 
			     && x.Shape == room.Shape 
			     && x.GetExtendedRoomName() == name));

		string roomString;
		if (list.Count == 1)
		{
			roomString = room.GetRoomStringId();
		}
		else
		{
			roomString = $"{room.GetRoomStringId()} ({list.IndexOf(room)}) ({list.Count})";
		}

		ListPool<Room>.Shared.Return(list);
		return roomString;
	}
}
