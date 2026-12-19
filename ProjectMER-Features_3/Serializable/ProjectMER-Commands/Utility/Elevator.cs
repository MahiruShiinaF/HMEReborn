using System.Globalization;
using CommandSystem;
using LabApi.Features.Permissions;
using ProjectMER.Features.Elevators;

namespace ProjectMER.Commands.Utility;

/// <summary>Console-only commands for isolated independent-elevator movement tests.</summary>
[CommandHandler(typeof(GameConsoleCommandHandler))]
[CommandHandler(typeof(RemoteAdminCommandHandler))] // LocalAdmin's slash route uses this handler; the sender check still applies.
public sealed class Elevator : ICommand
{
	private const string Usage = "Usage: elevator <create id x z floorY1,floorY2,... [speed]|call id floorIndex|status id|remove id>";

	public string Command => "elevator";
	public string[] Aliases => ["elv"];
	public string Description => "Creates and tests an experimental independent elevator carrier.";
	public bool SanitizeResponse => false;

	public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
	{
		if (ProjectMER.Singleton?.Config?.EnableIndependentElevatorTestMode != true)
		{
			response = "Independent-elevator test mode is disabled in the HMEReborn config.";
			return false;
		}

		if (sender is not ServerConsoleSender)
		{
			response = "This experimental command can only be run from the local server console.";
			return false;
		}

		if (!sender.HasAnyPermission("mpr.elevator"))
		{
			response = "You don't have permission to execute this command. Required permission: mpr.elevator";
			return false;
		}

		string[] args = arguments.ToArray();
		if (args.Length == 0)
		{
			response = Usage;
			return false;
		}

		switch (args[0].ToLowerInvariant())
		{
			case "create":
				return Create(args, out response);
			case "call":
				return Call(args, out response);
			case "status":
				return Status(args, out response);
			case "remove":
				return Remove(args, out response);
			default:
				response = Usage;
				return false;
		}
	}

	private static bool Create(string[] args, out string response)
	{
		if (args.Length is < 5 or > 6)
		{
			response = "Usage: elevator create <id> <worldX> <worldZ> <floorY1,floorY2,...> [speed]";
			return false;
		}

		if (!float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float worldX) ||
			!float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float worldZ))
		{
			response = "World X and Z must be invariant-culture numbers, for example -3.5 and 8.";
			return false;
		}

		string[] heightTokens = args[4].Split(',');
		float[] heights = new float[heightTokens.Length];
		for (int i = 0; i < heightTokens.Length; i++)
		{
			if (!float.TryParse(heightTokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out heights[i]))
			{
				response = $"Invalid floor height '{heightTokens[i]}'. Use invariant-culture numbers such as 0,3.5,7.";
				return false;
			}
		}

		float speed = 2f;
		if (args.Length == 6 && !float.TryParse(args[5], NumberStyles.Float, CultureInfo.InvariantCulture, out speed))
		{
			response = $"Invalid speed '{args[5]}'.";
			return false;
		}

		if (!IndependentElevatorController.TryCreate(args[1], worldX, worldZ, heights, speed,
			out IndependentElevatorController? controller, out string error))
		{
			response = error;
			return false;
		}

		response = $"Created test elevator '{controller!.Id}' at world ({worldX:0.###}, {heights[0]:0.###}, {worldZ:0.###}); {heights.Length} floors, speed {speed:0.###}. Its cyan 2m primitive is only a movement/synchronization carrier. Native elevator doors and buttons are not connected.";
		return true;
	}

	private static bool Call(string[] args, out string response)
	{
		if (args.Length != 3 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int floor))
		{
			response = "Usage: elevator call <id> <floorIndex>";
			return false;
		}

		if (!IndependentElevatorController.TryGet(args[1], out IndependentElevatorController? controller))
		{
			response = $"Test elevator '{args[1]}' was not found.";
			return false;
		}

		if (!controller!.RequestFloor(floor))
		{
			response = $"Floor {floor} is invalid or already active/queued for '{controller.Id}'.";
			return false;
		}

		response = $"Accepted floor {floor} for '{controller.Id}'.";
		return true;
	}

	private static bool Status(string[] args, out string response)
	{
		if (args.Length != 2)
		{
			response = "Usage: elevator status <id>";
			return false;
		}

		if (!IndependentElevatorController.TryGet(args[1], out IndependentElevatorController? controller))
		{
			response = $"Test elevator '{args[1]}' was not found.";
			return false;
		}

		IndependentElevatorStateMachine machine = controller!.StateMachine;
		response = $"{controller.Id}: state={machine.State}, currentFloor={machine.CurrentFloor}, targetFloor={machine.TargetFloor?.ToString(CultureInfo.InvariantCulture) ?? "none"}, Y={machine.PositionY:0.###}, travelProgress={machine.Progress:P0}, queued={machine.QueuedRequestCount}, needsTick={machine.NeedsTick}.";
		return true;
	}

	private static bool Remove(string[] args, out string response)
	{
		if (args.Length != 2)
		{
			response = "Usage: elevator remove <id>";
			return false;
		}

		if (IndependentElevatorController.TryGet(args[1], out var controller) && controller!.OwnedBySchematic)
		{
			response = $"Elevator '{controller.Id}' belongs to a Schematic. Remove that Schematic to remove its cabin, landings and buttons together.";
			return false;
		}

		if (!IndependentElevatorController.Remove(args[1]))
		{
			response = $"Test elevator '{args[1]}' was not found.";
			return false;
		}

		response = $"Removed test elevator '{args[1]}'.";
		return true;
	}
}
