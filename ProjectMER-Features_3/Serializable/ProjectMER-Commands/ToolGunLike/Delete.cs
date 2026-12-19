using CommandSystem;
using LabApi.Features.Permissions;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Objects;
using ProjectMER.Features.ToolGun;

namespace ProjectMER.Commands.ToolGunLike;

public class Delete : ICommand
{
	/// <inheritdoc/>
	public string Command => "delete";

	/// <inheritdoc/>
	public string[] Aliases { get; } = ["del", "remove", "rm"];

	/// <inheritdoc/>
	public string Description => "Deletes the object which you are looking at.";

	public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
	{
		if (!sender.HasAnyPermission($"mpr.{Command}"))
		{
			response = $"You don't have permission to execute this command. Required permission: mpr.{Command}";
			return false;
		}

		Player? player = Player.Get(sender);
		if (player is null)
		{
			response = "This command can't be run from the server console.";
			return false;
		}

		MapEditorObject obj;
		if (arguments.Count > 1) { response = "每次仅能删除一个 ID。"; return false; }
		if (arguments.Count == 1)
		{
			if (!ToolGunHandler.TryResolve(arguments.At(0), out obj, out response)) return false;
		}
		else if (!ToolGunHandler.TryGetMapObject(player, out obj))
		{
			response = "请指向可编辑对象。";
			return false;
		}
		bool removed = ToolGunHandler.TryDelete(obj);
		response = removed ? "已删除对象及其房间副本。" : "对象已失效、地图加载中或 ID 冲突。";
		return removed;
	}
}
