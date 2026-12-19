using System.Text;
using CommandSystem;
using LabApi.Features.Permissions;
using LabApi.Features.Wrappers;
using NorthwoodLib.Pools;
using ProjectMER.Configs;
using ProjectMER.Features;
using ProjectMER.Features.Elevators;
using ProjectMER.Features.Enums;
using ProjectMER.Features.ToolGun;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable.Schematics;
using UnityEngine;
using static ProjectMER.Features.Extensions.StructExtensions;

namespace ProjectMER.Commands.ToolGunLike;

public class Create : ICommand
{
	/// <inheritdoc/>
	public string Command => "create";

	/// <inheritdoc/>
	public string[] Aliases { get; } = ["cr", "spawn"];

	/// <inheritdoc/>
	public string Description => "Creates a selected object at the point you are looking at.";

	/// <inheritdoc/>
	public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
	{
		if (!sender.HasAnyPermission($"mpr.{Command}"))
		{
			response = $"You don't have permission to execute this command. Required permission: mpr.{Command}";
			return false;
		}

		Player? player = Player.Get(sender)!;

		if (arguments.Count == 0)
		{
			StringBuilder sb = StringBuilderPool.Shared.Rent();
			sb.AppendLine();
			sb.Append("List of all spawnable objects:");
			sb.AppendLine();
			sb.AppendLine();
			foreach (ToolGunObjectType objectType in ToolGunItem.TypesDictionary.Keys)
			{
				if (objectType == ToolGunObjectType.Schematic)
					continue;

				sb.Append($"- {objectType} ({(int)objectType})");
				sb.AppendLine();
			}

			sb.AppendLine();
			sb.Append("To spawn a custom schematic, please use it's file name as an argument.");

			response = StringBuilderPool.Shared.ToStringReturn(sb);
			return true;
		}

		Vector3 position = Vector3.zero;
		if (arguments.Count >= 4 && !TryGetVector(arguments.At(1), arguments.At(2), arguments.At(3), out position))
		{
			response = "Invalid arguments. Usage: mp create <object> <posX> <posY> <posZ>";
			return false;
		}

		if (arguments.Count == 1)
		{
			if (player == null) { response = "控制台请指定 X Y Z 坐标。"; return false; }
			if (!ToolGunHandler.Raycast(player, out RaycastHit hit))
			{
				response = "Couldn't find a valid surface on which the object could be spawned!";
				return false;
			}

			position = hit.point;
		}
		else if (arguments.Count < 4)
		{
			response = "Invalid arguments. Usage: mp create <object> optionally: <posX> <posY> <posZ>";
			return false;
		}

		string objectName = arguments.At(0);

		if (Enum.TryParse(objectName, true, out ToolGunObjectType parsedEnum) && Enum.IsDefined(typeof(ToolGunObjectType), parsedEnum))
		{
			if (!ToolGunHandler.CreateFor(player, position, parsedEnum))
			{
				response = $"无法创建 {objectName}，请检查服务端日志。";
				return false;
			}

			response = $"{objectName} has been successfully spawned!";
			return true;
		}

		SchematicObjectDataList data;
		try
		{
			var file = MapUtils.ResolveSchematic(ProjectMER.SchematicsDir, objectName);
			if (file.Length >= MapUtils.AsyncReadThreshold)
			{
				response = $"正在分帧加载 {objectName}，完成后将返回实际生成数量。";
				ReportSpawn(sender, objectName, position, null, []);
				return true;
			}
			data = MapUtils.ReadSchematic(file);
		}
		catch (Exception e)
		{
			response = e.Message.ToString();
			return false;
		}

		if (!Validate(data, objectName, out response, out var selected)) return false;
		ReportSpawn(sender, objectName, position, data, selected);
		return true;
	}

	private static bool Validate(SchematicObjectDataList data, string objectName, out string response, out SchematicBlockData[] selected)
	{
		selected = [];
		if (data.Blocks == null || data.Blocks.Count == 0)
		{
			response = $"{objectName} 中没有可生成的方块。";
			return false;
		}
		var lifts = data.Blocks.Where(b => b.BlockType == BlockType.NativeLift).ToArray();
		if (!NativeLiftInstance.IsTestEnvironment && lifts.Any(b => !b.Properties.TryGetValue("ElevatorMode",out var mode) || mode?.ToString() is not ("ReplaceNative" or "ReuseFreeGroup")))
		{
			response = "该文件使用原版独立整梯。原版客户端无法同步额外门组，整梯暂限隔离测试。";
			return false;
		}
		var bindings = data.Blocks.Where(b => b.BlockType == BlockType.ElevatorBinding).ToArray();
		string targets = string.Join(", ", bindings.Where(b => IndependentElevatorLayout.GetId(b) == null &&
			IndependentElevatorLayout.TryReadRole(b.Properties, out var role) && role != ElevatorBindingRole.Call)
			.Select(b => b.Properties.TryGetValue("Group", out var g) ? g?.ToString() : "?").Distinct());
		string independent = string.Join(", ", bindings.Select(IndependentElevatorLayout.GetId)
			.Where(id => id != null).Distinct(StringComparer.OrdinalIgnoreCase));
		response = $"正在生成 {objectName}（{data.Blocks.Count} 个对象）。";
		if (targets.Length > 0) response += $" 原生绑定会出现在地图电梯 {targets} 的轿厢或层门处。";
		if (independent.Length > 0) response += $" 独立电梯 {independent} 会随 Schematic 在生成位置创建。";
		selected = bindings.Concat(lifts).ToArray();
		return true;
	}

	private static async void ReportSpawn(ICommandSender sender, string name, Vector3 position, SchematicObjectDataList? prepared, SchematicBlockData[] bindings)
	{
		bool success = false;
		string result;
		try
		{
			void Check(SchematicObjectDataList data)
			{
				if (!Validate(data, name, out string message, out bindings))
					throw new InvalidOperationException(message);
				if (bindings.Length > 0) Logger.Info(message);
			}
			var owner = await ToolGunHandler.CreateTracked(position, ToolGunObjectType.Schematic, name,
				prepared, prepared == null ? Check : null);
			var instance = owner.GetComponent<SchematicObject>();
			if (!instance) throw new InvalidOperationException("根节点缺少 SchematicObject。");
			var objects = instance.ObjectFromId;
			var count = objects.Count(o => o.Value && o.Value != instance.transform);
			var missing = bindings.Where(b => !objects.TryGetValue(b.ObjectId, out var t) || !t).ToArray();
			success = count > 0 && missing.Length == 0;
			result = $"{name} 已创建 {count} 个对象，根节点 {instance.transform.position}。";
			if (bindings.Length > 0)
			{
				var inventory = bindings.Where(b => b.BlockType == BlockType.NativeLift &&
					objects.TryGetValue(b.ObjectId, out var t) && t && t.GetComponent<NativeLiftInstance>())
					.Select(b => objects[b.ObjectId].GetComponent<NativeLiftInstance>().Inventory).ToArray();
				int kits = inventory.Length;
				int buttons = bindings.Count(b => b.BlockType == BlockType.ElevatorBinding &&
					objects.TryGetValue(b.ObjectId, out var t) && t && t.GetComponent<AdminToys.InvisibleInteractableToy>());
				int anchors = bindings.Length - missing.Length - kits - buttons;
				result += $" 电梯原生模型 {inventory.Sum(i => i.Models)} 个，原生面板 {inventory.Sum(i => i.Panels)} 个（当前已绑定 {inventory.Sum(i => i.Bound)} 个），绑定点 {anchors} 个，交互按钮 {buttons} 个。";
				if (kits == 0 && anchors > 0)
					result += " 绑定点本身不可见，未生成原版轿厢或层门。";
				else if (kits > 0) result += " 仅统计服务器实例，原版客户端门组未同步。";
			}
			if (missing.Length > 0) result += " 未绑定：" + string.Join("、", missing.Select(b => b.Name).Take(8));
			foreach (var b in bindings.Where(b => b.BlockType == BlockType.ElevatorBinding && IndependentElevatorLayout.TryReadRole(b.Properties, out var role) &&
				role is ElevatorBindingRole.Cabin or ElevatorBindingRole.Landing).Take(6))
				if (objects.TryGetValue(b.ObjectId, out var t) && t)
					result += $"\n{b.Name}  {t.position}";
			if (success) Logger.Info(result); else Logger.Warn(result);
		}
		catch (OperationCanceledException)
		{
			result = $"{name} 已取消生成。";
		}
		catch (Exception ex)
		{
			result = $"{name} 生成失败，{ex.Message}";
			Logger.Error($"mp create {name} failed: {ex}");
		}
		try { sender.Respond(result, success); }
		catch (Exception ex) { Logger.Warn($"生成结果回传失败：{ex.Message}"); }
	}

	private static Config Config => ProjectMER.Singleton.Config!;
}
