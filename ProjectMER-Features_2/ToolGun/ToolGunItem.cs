using InventorySystem.Items;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Attachments;
using InventorySystem.Items.Firearms.Modules;
using LabApi.Features.Wrappers;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.Serializable.Lockers;
using ProjectMER.Features.Serializable.Schematics;
using UserSettings.ServerSpecific;

namespace ProjectMER.Features.ToolGun;

public class ToolGunItem
{
	public static Dictionary<ushort, ToolGunItem> ItemDictionary { get; private set; } = [];

	public static Dictionary<ToolGunObjectType, Type> TypesDictionary { get; private set; } = new()
	{
		{ ToolGunObjectType.Primitive, typeof(SerializablePrimitive) },
		{ ToolGunObjectType.Light, typeof(SerializableLight) },
		{ ToolGunObjectType.Door, typeof(SerializableDoor) },
		{ ToolGunObjectType.Workstation, typeof(SerializableWorkstation) },
		{ ToolGunObjectType.ItemSpawnpoint, typeof(SerializableItemSpawnpoint)},
		{ ToolGunObjectType.PlayerSpawnpoint, typeof(SerializablePlayerSpawnpoint) },
		{ ToolGunObjectType.Capybara, typeof(SerializableCapybara) },
		{ ToolGunObjectType.Text, typeof(SerializableText)},
		{ ToolGunObjectType.Schematic, typeof(SerializableSchematic) },
		{ ToolGunObjectType.Scp079Camera, typeof(SerializableScp079Camera) },
		{ ToolGunObjectType.ShootingTarget, typeof(SerializableShootingTarget) },
		{ ToolGunObjectType.Locker, typeof(SerializableLocker) },
		{ ToolGunObjectType.Teleport, typeof(SerializableTeleport) },
		{ ToolGunObjectType.Interactable, typeof(SerializableInteractable) },
		{ ToolGunObjectType.Waypoint, typeof(SerializableWaypoint) },
		{ ToolGunObjectType.PlayerBlocker, typeof(SerializablePlayerBlocker) },
		{ ToolGunObjectType.Generator, typeof(SerializableGenerator) },
		{ ToolGunObjectType.TeslaGate, typeof(SerializableTeslaGate) },
	};

	private static string[] _names = [];
    private static readonly List<SSDropdownSetting> _menus = [];
    private static readonly SSGroupHeader Header = new("HMEReborn");
    private static readonly Dictionary<Player, int> _selectedSchematics = [];
    private const int PageSize = 200;
    private const int FirstPageId = ProjectMER.MerSettingId - 1000;

    internal static void RefreshSchematicSettings()
    {
        string[] names = MapUtils.GetAvailableSchematicNames()
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var settings = ServerSpecificSettingsSync.DefinedSettings ?? [];
        if (_menus.Count > 0 && names.SequenceEqual(_names) && settings.Contains(Header)
            && _menus.All(menu => settings.Contains(menu))) return;
        var entries = settings.Where(x => x != Header && !_menus.Contains(x)).ToList();
        entries.Add(Header);
        _names = names;
        _selectedSchematics.Clear();
        _menus.Clear();
        int pages = Math.Max(1, (names.Length + PageSize - 1) / PageSize);
        for (int page = 0; page < pages; page++)
        {
            // Native option count and selected index are bytes. Split large catalogs without losing entries.
            string[] options = new[] { names.Length == 0 ? "暂无预制件" : "请选择预制件" }
                .Concat(names.Skip(page * PageSize).Take(PageSize)).ToArray();
            var menu = new SSDropdownSetting(FirstPageId - page,
                pages == 1 ? "切换要创建的预制件" : $"切换预制件（{page + 1}/{pages}）",
                options, hint: "选择后工具枪自动切换到预制件创建类型。");
            _menus.Add(menu);
            entries.Add(menu);
        }
        ServerSpecificSettingsSync.DefinedSettings = entries.ToArray();
        ServerSpecificSettingsSync.SendToAll();
    }

    internal static void RemoveSchematicSettings()
    {
        ServerSpecificSettingsSync.DefinedSettings = (ServerSpecificSettingsSync.DefinedSettings ?? [])
            .Where(x => x != Header && !_menus.Contains(x)).ToArray();
        _menus.Clear();
        _selectedSchematics.Clear();
        _names = [];
    }

    internal static void ForgetPlayer(Player player) => _selectedSchematics.Remove(player);

    internal static void ReceiveSchematicSetting(Player player, ServerSpecificSettingBase setting)
    {
        if (setting is not SSDropdownSetting dropdown) return;
        int page = _menus.FindIndex(menu => menu.SettingId == dropdown.SettingId);
        if (page < 0 || dropdown.SyncSelectionIndexRaw <= 0 || dropdown.SyncSelectionIndexRaw > PageSize) return;
        int index = page * PageSize + dropdown.SyncSelectionIndexRaw - 1;
        if (index >= _names.Length) return;
        _selectedSchematics[player] = index;
        foreach (ItemBase item in player.Inventory.UserInventory.Items.Values)
            if (item.IsToolGun(out var gun)) gun.SelectedObjectToSpawn = ToolGunObjectType.Schematic;
    }

    private int GetIndex(Player player) => _selectedSchematics.TryGetValue(player, out int index)
        && index >= 0 && index < _names.Length ? index : 0;

    internal string? GetSchematicName(Player player) => _names.Length == 0 ? null : _names[GetIndex(player)];

    internal void SelectNextSchematic(Player player)
    {
        if (_names.Length == 0) return;
        _selectedSchematics[player] = (GetIndex(player) + 1) % _names.Length;
        SelectedObjectToSpawn = ToolGunObjectType.Schematic;
    }

    private ToolGunObjectType _selectedObjectToSpawn;
	public ToolGunObjectType SelectedObjectToSpawn
	{
		get => _selectedObjectToSpawn;
		set
		{
			_selectedObjectToSpawn = value;
			if (TypesDictionary.Count <= (int)_selectedObjectToSpawn)
			{
				_selectedObjectToSpawn = 0;
				return;
			}

			if (_selectedObjectToSpawn < 0)
			{
				_selectedObjectToSpawn = (ToolGunObjectType)(TypesDictionary.Count - 1);
				return;
			}
		}
	}

	public static bool TryAdd(Player player)
	{
		Item? item = player.AddItem(ItemType.GunCOM18);
		if (item == null)
			return false;

		Firearm toolgun = (Firearm)item.Base;
		toolgun.ApplyAttachmentsCode(454, false);
		if (!toolgun.TryGetModules(out MagazineModule magazineModule, out AutomaticActionModule automaticActionModule))
		{
			Logger.Error("Modules not found. This error should never occur.");
			return false;
		}

		magazineModule.AmmoStored = 0;
		magazineModule.ServerResyncData();

		automaticActionModule.Cocked = true;
		automaticActionModule.ServerResync();

		player.AddAmmo(ItemType.Ammo9x19, 1);

		ItemDictionary.Add(toolgun.ItemSerial, new ToolGunItem(toolgun));
		
        RefreshSchematicSettings();
        ServerSpecificSettingsSync.SendToPlayer(player.ReferenceHub);
        if (_selectedSchematics.ContainsKey(player))
            ItemDictionary[toolgun.ItemSerial].SelectedObjectToSpawn = ToolGunObjectType.Schematic;

        return true;
	}

    public static bool Remove(Player player)
    {
        foreach (ItemBase itemBase in player.Inventory.UserInventory.Items.Values)
        {
            if (ItemDictionary.Remove(itemBase.ItemSerial))
            {
	            player.RemoveItem(itemBase);

return true;
            }
        }

        return false;
    }

	public bool CreateMode => Firearm.IsEmittingLight && !AdsModule.AdsTarget;
	public bool DeleteMode => !Firearm.IsEmittingLight && !AdsModule.AdsTarget;
	public bool SelectMode => Firearm.IsEmittingLight && AdsModule.AdsTarget;

	public void Shot(Player player)
	{
		if (CreateMode)
		{
			string? schematicName = GetSchematicName(player);
			if (SelectedObjectToSpawn == ToolGunObjectType.Schematic && schematicName == null) return;
			ToolGunHandler.CreateObject(player, SelectedObjectToSpawn, schematicName ?? string.Empty);
			return;
		}

		if (ToolGunHandler.TryGetMapObject(player, out MapEditorObject mapEditorObject) && DeleteMode)
		{
			ToolGunHandler.DeleteObject(mapEditorObject);
			return;
		}

		if (SelectMode)
			ToolGunHandler.SelectObject(player, mapEditorObject);
	}

	private ToolGunItem(Firearm firearm)
	{
		Firearm = firearm;
		if (!firearm.TryGetModule(out AdsModule))
		{
			throw new Exception("Module not found. This error should never occur.");
		}
	}

	private readonly Firearm Firearm;
	private readonly IAdsModule AdsModule;
}
