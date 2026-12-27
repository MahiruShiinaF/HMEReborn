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
    private static readonly Dictionary<Player, int> _selectedSchematics = [];
    internal bool Standby => !Firearm.IsEmittingLight && AdsModule.AdsTarget;
    internal static void RefreshCatalog()
    {
        var names = MapUtils.GetAvailableSchematicNames().Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_names.SequenceEqual(names)) return;
        foreach (var player in _selectedSchematics.Keys.ToArray())
        {
            int index = _names.Length == 0 ? -1 : Array.IndexOf(names, _names[GetIndex(player)]);
            if (index < 0) _selectedSchematics.Remove(player);
            else _selectedSchematics[player] = index;
        }
        _names = names;
    }
    internal static void ForgetPlayer(Player player) => _selectedSchematics.Remove(player);
    internal static void ClearCatalog() { _selectedSchematics.Clear(); _names = []; }
    internal string CatalogIndex(Player player) => _names.Length == 0 ? "0 / 0" : $"{GetIndex(player)+1} / {_names.Length}";

    private static int GetIndex(Player player) => _selectedSchematics.TryGetValue(player, out int index)
        && index >= 0 && index < _names.Length ? index : 0;

    internal string? GetSchematicName(Player player) => _names.Length == 0 ? null : _names[GetIndex(player)];

    internal void CycleSchematic(Player player, int direction)
    {
        if (_names.Length == 0) return;
        if (SelectedObjectToSpawn == ToolGunObjectType.Schematic)
            _selectedSchematics[player] = (GetIndex(player) + direction + _names.Length) % _names.Length;
        else _selectedSchematics[player] = GetIndex(player);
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
		
        RefreshCatalog();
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
