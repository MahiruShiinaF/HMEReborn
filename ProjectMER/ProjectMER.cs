global using Logger = LabApi.Features.Console.Logger;

using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using LabApi.Events.CustomHandlers;
using LabApi.Events.Handlers;
using LabApi.Loader.Features.Paths;
using LabApi.Loader.Features.Plugins;
using ProjectMER.Configs;
using ProjectMER.Events.Handlers.Internal;
using ProjectMER.Features;
using ProjectMER.Features.Elevators;
using ProjectMER.Features.Serializable.Schematics;

namespace ProjectMER;

public sealed class ProjectMER : Plugin<Config>
{
	private Harmony _harmony;
	private FileSystemWatcher? _mapFileSystemWatcher;

	public static ProjectMER Singleton { get; private set; }
	/// <summary>
	/// Server Specific Setting ID
	/// </summary>
	public const int MerSettingId = int.MaxValue;

	/// <summary>
	/// Gets the MapEditorReborn parent folder path.
	/// </summary>
	public static string PluginDir { get; private set; }

	/// <summary>
	/// Gets the folder path in which the maps are stored.
	/// </summary>
	public static string MapsDir { get; private set; }

	/// <summary>
	/// Gets the folder path in which the schematics are stored.
	/// </summary>
	public static string SchematicsDir { get; private set; }

	public GenericEventsHandler GenericEventsHandler { get; } = new();

	public ToolGunEventsHandler ToolGunEventsHandler { get; } = new();

	public ActionOnEventHandlers AcionOnEventHandlers { get; } = new();

	public PickupEventsHandler PickupEventsHandler { get; } = new();
	
	public FlickerEventsHandler FlickerEventsHandler { get; } = new();
	
	public InteractableEventsHandler InteractableEventsHandler { get; } = new();

	public override void Enable()
	{
		var startup = Stopwatch.StartNew();
		Singleton = this;
		Performance.SchematicCache.Configure(Config!);

		// Utf8Json generates formatters lazily. Prepare the nested types before the
		// first spawn so this one-time work stays outside the gameplay frame budget.
		try
		{
			_ = Utf8Json.JsonSerializer.Deserialize<SchematicObjectDataList>(
				"""{"RootObjectId":0,"Blocks":[{"Position":{"x":0,"y":0,"z":0},"BlockType":1,"Properties":{"Level":1}}]}""");
		}
		catch (Exception ex)
		{
			Logger.Warn($"Schematic JSON warm-up failed: {ex.Message}");
		}

		PluginDir = Path.Combine(PathManager.Configs.FullName, "ProjectMER");
		MapsDir = Path.Combine(PluginDir, "Maps");
		SchematicsDir = Path.Combine(PluginDir, "Schematics");

		if (!Directory.Exists(PluginDir))
		{
			Logger.Warn("Plugin directory does not exist. Creating...");
			Directory.CreateDirectory(PluginDir);
		}

		if (!Directory.Exists(MapsDir))
		{
			Logger.Warn("Maps directory does not exist. Creating...");
			Directory.CreateDirectory(MapsDir);
		}

		if (!Directory.Exists(SchematicsDir))
		{
			Logger.Warn("Schematics directory does not exist. Creating...");
			Directory.CreateDirectory(SchematicsDir);
		}

		Performance.PrefabCosts.Start(Config!);
		_maintenance = MEC.Timing.RunCoroutine(Maintain());

		CustomHandlersManager.RegisterEventsHandler(GenericEventsHandler);
		CustomHandlersManager.RegisterEventsHandler(ToolGunEventsHandler);
		CustomHandlersManager.RegisterEventsHandler(AcionOnEventHandlers);
		CustomHandlersManager.RegisterEventsHandler(PickupEventsHandler);
		CustomHandlersManager.RegisterEventsHandler(FlickerEventsHandler);
		CustomHandlersManager.RegisterEventsHandler(InteractableEventsHandler);
		ServerEvents.RoundRestarted += IndependentElevatorController.Clear;
		ServerEvents.RoundRestarted += NativeLiftInstance.Clear;
		AdminToysHandler.Register();
		
		_harmony = new Harmony($"michal78900.mapEditorReborn-{DateTime.Now.Ticks}");
		_harmony.PatchAll();
		AudioProjectMER.AudioModule.Enable();
		ToolGunEventsHandler.EnableHud();

		if (Config!.EnableFileSystemWatcher)
		{
			_mapFileSystemWatcher = new FileSystemWatcher(MapsDir)
			{
				NotifyFilter = NotifyFilters.LastWrite,
				Filter = "*.yml",
				EnableRaisingEvents = true,
			};

			_mapFileSystemWatcher.Changed += OnMapFileChanged;

			Logger.Debug("FileSystemWatcher enabled!");
		}

		PrintStartup(startup.ElapsedMilliseconds);
	}

	private void PrintStartup(long elapsedMs)
	{
		// LocalAdmin treats each color segment as a separate console line.
		var version = typeof(ProjectMER).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
			?.InformationalVersion ?? $"v{Version}";
		bool auto = Config!.AutoOptimization;
		var apiVersion = LabApi.Features.LabApiProperties.CurrentVersion.ToString();
		if (apiVersion == "2.0.0") apiVersion += " beta2";
		Logger.Raw($"╭─ {Name} {version}  ──  LabAPI {apiVersion}", ConsoleColor.Cyan);
		Logger.Raw($"│  Automatic Prefab Optimization      ·  APO 5.0{(auto ? "" : "  [OFF]")}",
			auto ? ConsoleColor.White : ConsoleColor.Yellow);
		Logger.Raw("│  Elevator Performance Optimization  ·  EPO 2.0", ConsoleColor.White);
		Logger.Raw($"╰─ READY   ·   端口 {LabApi.Features.Wrappers.Server.Port}   ·   初始化 {elapsedMs} ms", ConsoleColor.Green);
	}

	private async void OnMapFileChanged(object sender, FileSystemEventArgs ev)
	{
		// FileSystemWatcher invokes this on a worker. All map lookups and reloads belong to Unity.
		await UnityEngine.Awaitable.MainThreadAsync();
		try
		{
			if (!ReferenceEquals(sender, _mapFileSystemWatcher) || !ReferenceEquals(Singleton, this)) return;
			string mapName = Path.GetFileNameWithoutExtension(ev.Name);
			if (!MapUtils.LoadedMaps.TryGetValue(mapName, out var map)) return;
			int generation = map.Generation;
			await UnityEngine.Awaitable.WaitForSecondsAsync(0.1f);
			if (!ReferenceEquals(sender, _mapFileSystemWatcher) || !ReferenceEquals(Singleton, this) ||
			    !MapUtils.LoadedMaps.TryGetValue(mapName, out var current) || !ReferenceEquals(map, current) ||
			    generation != map.Generation || map.FileModifiedUtc == File.GetLastWriteTimeUtc(ev.FullPath)) return;
			MapUtils.LoadMap(mapName);
		}
		catch (Exception ex) { Logger.Error(ex); }
	}

	private MEC.CoroutineHandle _maintenance;
	private static IEnumerator<float> Maintain()
	{
		while (true)
		{
			yield return MEC.Timing.WaitForSeconds(30f);
			Features.ClientSideToys.ClientSideToyManager.Sweep();
			Performance.StaticToyPool.Trim(UnityEngine.Time.unscaledTime);
			Performance.SchematicCache.Trim(DateTime.UtcNow.Ticks);
			Performance.VisualPlan.Trim(DateTime.UtcNow.Ticks);
		}
	}

	public override void Disable()
	{
		MEC.Timing.KillCoroutines(_maintenance);
		Features.AnimationDistance.Clear();
		Features.RuntimeProfile.Stop();
		Performance.SchematicCache.Clear();
		Performance.PrefabCosts.Stop();
		ToolGunEventsHandler.DisableHud();
		if (_mapFileSystemWatcher != null)
		{
			_mapFileSystemWatcher.Changed -= OnMapFileChanged;
			_mapFileSystemWatcher.Dispose();
			_mapFileSystemWatcher = null;
		}
		MapUtils.UnloadAll();
		Performance.StaticToyPool.Trim(0, true);
		TeslaRooms.DestroyOwned();
		ServerEvents.RoundRestarted -= IndependentElevatorController.Clear;
		ServerEvents.RoundRestarted -= NativeLiftInstance.Clear;
		NativeLiftInstance.Clear();
		IndependentElevatorController.Clear();
		Features.Objects.SchematicObject.ReleaseBundles();
		Features.Objects.PlaneCollision.Release();
		Events.Handlers.Internal.PickupEventsHandler.Clear();
		Features.ClientSideToys.ClientSideToyManager.Clear();
		AudioProjectMER.AudioModule.Disable();
		Singleton = null!;

		CustomHandlersManager.UnregisterEventsHandler(GenericEventsHandler);
		CustomHandlersManager.UnregisterEventsHandler(ToolGunEventsHandler);
		CustomHandlersManager.UnregisterEventsHandler(AcionOnEventHandlers);
		CustomHandlersManager.UnregisterEventsHandler(PickupEventsHandler);
		CustomHandlersManager.UnregisterEventsHandler(FlickerEventsHandler);
		CustomHandlersManager.UnregisterEventsHandler(InteractableEventsHandler);
		AdminToysHandler.Unregister();
		
		_harmony.UnpatchAll(_harmony.Id);
	}

	public override string Name => "HMEReborn";

	public override string Description => $"HMEReborn v{Version} | MER for LabAPI";

	public override string Author => "'椎名真昼' | Derived from Michal78900/Smer4k.";

	public override Version Version { get; } = new(typeof(ProjectMER).Assembly.GetName().Version.ToString(3));

	public override Version RequiredApiVersion => new Version(2, 0, 0);
}
