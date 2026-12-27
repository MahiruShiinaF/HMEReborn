using System.ComponentModel;
using System.IO;
using LabApi.Loader.Features.Paths;

namespace ProjectMER.Configs;

public class Config
{
    [Description("自动优化地图中的纯装饰并按实测预制件耗时分帧。关闭后保留原有显式配置。")]
    public bool AutoOptimization { get; set; } = true;

    [Description("仅在已确认的不透明静态墙体完全遮挡远处装饰时隐藏。")]
    public bool OccludeDecorations { get; set; } = true;
    public bool DetailLod { get; set; } = true;
    public bool StreamStaticLights { get; set; } = true;
    public bool SleepDecorativeAnimations { get; set; } = true;
    public bool ReuseStaticToys { get; set; } = true;
    public bool PrewarmFrequentSchematics { get; set; } = true;

    [Description("自动合并完整面相接且外观一致的装饰方块。")]
    public bool MergeVisualCubes { get; set; } = true;

    [Description("客户端物件队列每帧 Mirror 消息字节预算；0 关闭全局字节限制。")]
    public int ClientToyBytesPerFrame { get; set; } = 32768;

    [Description("单玩家每帧客户端物件 Mirror 消息字节预算；0 关闭单玩家字节限制。")]
    public int ClientToyBytesPerPlayerFrame { get; set; } = 16384;

    [Description("独立模型缓存目录，空值禁用磁盘缓存。")]
    public string SchematicCacheDirectory { get; set; } = @"F:\SCPSL\HMER15\Cache\Schematics";

    [Description("按玩家距离分批显示地图中的小型纯装饰。关闭后全部显示。")]
    public bool StreamDecorations { get; set; } = true;

    [Description("合并同父级静态盒碰撞；关闭可恢复独立碰撞。")]
    public bool MergeStaticBoxColliders { get; set; } = true;

    [Description("本机 SQL Server 实例（Windows 身份验证，数据库 HMERPerformance）。留空仅在内存学习。")]
    public string PerformanceSqlInstance { get; set; } = @"(localdb)\HMER15";

    [Description("Reduce creation and send budgets when server frames exceed target duration.")]
    public bool AdaptiveSpawnBudget { get; set; } = true;

    [Description("Limit distant decorative animation sync when all observers are far. 0 disables.")]
    public int FarAnimationHz { get; set; } = 5;

    [Description("Legacy setting, ignored. Primitive outlines are disabled.")]
    public int OutlineEdgeLimit { get; set; } = 0;

    public bool DebugSchematicActions { get; set; } = false;

	[Description("Enables FileSystemWatcher in this plugin. What it does is when you manually change values in a currently loaded map file, after saving the file the plugin will automatically reload the map in-game with the new changes so you won't need to do it yourself.")]
    public bool EnableFileSystemWatcher { get; set; } = false;

	[Description("Whether the object will be auto selected when spawning it.")]
	public bool AutoSelect { get; set; } = true;
	
	[Description("All objects and schematics will use world coordinates and will not be attached to rooms (useful if using a static seed)")]
	public bool UseAlwaysGlobalCoordinates { get; set; } = false;

	[Description("Enable/disable backward compatibility with the official version of MER (custom objects are converted to ToolGun objects when saving the map)")]
	public bool BackwardСompatibility { get; set; } = false;
	
	[Description("The radius at which SCP 2176 will turn off LightSourceToy (if they have Flicker enabled)")]
	public float LightDisablingRadiusScp2176 { get; set; } = 16.0f;

	[Description("Static primitive, light, and text schematic blocks are sent to clients without spawning their visual server objects. Collidable primitives retain a server-side collider.")]
	public bool UseClientSideStaticToys { get; set; } = true;

	[Description("Audio clip root directory (subfolders Clips and ShortClips are created automatically).")]
	public string AudioPath { get; set; } = Path.Combine(PathManager.Configs.FullName, "Audio");

	[Description("Extra metres beyond a spatial speaker's MaxDistance to pre-send audio. Negative disables distance filtering. Global music, spectators and custom send engines are unaffected.")]
	public float SpatialAudioCullMargin { get; set; } = 2f;

	[Description("ToolGun HUD line height in pixels.")]
	public int ToolGunHudLineHeight { get; set; } = 22;

	[Description("Maximum transform updates per second on animated toys; zero uses native timing.")]
    public int AnimationSyncHz { get; set; } = 15;

    [Description("Legacy setting retained for compatibility. Lifts no longer change global frame or network rates.")]
    public int NativeLiftMotionHz { get; set; } = 0;

    [Description("Maximum exterior pose updates per second within 15 metres of a native lift. Riders and critical transfers bypass. 0 keeps native frame cadence.")]
    public int NativeLiftObserverHz { get; set; } = 0;

	[Description("Maximum schematic blocks to create in one server frame during async loading.")]
	public int SchematicSpawnBatchSize { get; set; } = 48;

	[Description("Approximate per-frame time budget in milliseconds for async schematic creation.")]
	public float SchematicSpawnFrameBudgetMs { get; set; } = 4f;

	[Description("Maximum map objects to create before yielding a frame during asynchronous map loading.")]
	public int MapSpawnBatchSize { get; set; } = 16;

	[Description("Global client-only toy spawn sends per frame, including late joiners.")]
	public int ClientToySendsPerFrame { get; set; } = 256;

	[Description("Enables console-only experimental independent-elevator commands for isolated testing. Keep disabled on production servers.")]
	public bool EnableIndependentElevatorTestMode { get; set; } = false;

    public bool ActionEnabled  { get; set; } = true;
	
	public List<string> BannedCommandsForActions { get; set; } =
	[
		"exit",
		"softrestart",
		"restartnextround",
		"quit",
		"ban",
		"offlineban",
		"unban",
		"setgroup",
		"executeas",
		"setspectatable",
	];
	
	[Description(
	"\n" +
	"# ------------------------------Actions on event------------------------------\n" +
	"# Below is the list of in-game events that you can use to call certain action.\n" +
	"# ----------------------------------------------------------------------------\n" +
	"# \n" +
	"# Map loading/unloading\n" +
	"# You can use it to load or unload a map on demand. It supports basic pattern matching, loading/unloading multiple maps or loading/unloading a random map from a list. Loading the same map again reloads it. Unloading the already unloaded map won't do anything.\n" +
	"# \n" +
	"# - load:CoolMap\n" +
	"#   Loads a map that is called CoolMap\n" +
	"# \n" +
	"# - unload:CoolMap\n" +
	"#   Unloads a map that is called CoolMap\n" +
	"# \n" +
	"# - load:LczMap,HczMap,EzMap\n" +
	"#   Loads ALL of the maps listed. You can also just load them individualy with multiple loads.\n" +
	"# \n" +
	"# - load:VariantA||VariantB||VariantC\n" +
	"#   Loads ONE of the maps listed, chances are equal, you can increase them by typing same map name multiple times\n" +
	"# \n" +
	"# - load:*\n" +
	"#   Loads all saved maps\n" +
	"# \n" +
	"# - unload:*\n" +
	"#   Loads all loaded maps, including the Untitled one\n" +
	"# \n" +
	"# Console command\n" +
	"# You can use it to run a custom console command. Remote Admin commands must be prefixed with \"/\"\n" +
	"# \n" +
	"# - console:buildinfo\n" +
	"#   Prints a buildinfo of the server\n" +
	"# \n" +
	"# - console:/bc 10 MER is cool\n" +
	"#   Sends a broadcast to all players\n"
	)]
	public List<string> OnWaitingForPlayers { get; set; } = [];
	public List<string> OnRoundStarted { get; set; } = [];
	public List<string> OnLczDecontaminationStarted { get; set; } = [];
	public List<string> OnWarheadStarted { get; set; } = [];
	public List<string> OnWarheadStopped { get; set; } = [];
	public List<string> OnWarheadDetonated { get; set; } = [];
}
