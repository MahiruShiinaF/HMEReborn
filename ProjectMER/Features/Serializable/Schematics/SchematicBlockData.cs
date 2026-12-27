using AdminToys;
using CommandSystem.Commands.Shared;
using FastResources;
using Footprinting;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items;
using InventorySystem.Items.Firearms.Attachments;
using LabApi.Features.Wrappers;
using MapGeneration;
using MapGeneration.Distributors;
using MEC;
using Mirror;
using PlayerRoles;
using ProjectMER.Events.Handlers.Internal;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Enums;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable.Lockers;
using UnityEngine;
using Utf8Json;
using CameraType = ProjectMER.Features.Enums.CameraType;
using CapybaraToy = AdminToys.CapybaraToy;
using LightSourceToy = AdminToys.LightSourceToy;
using LabApiLocker = LabApi.Features.Wrappers.Locker;
using LapApiLockerChamber = LabApi.Features.Wrappers.LockerChamber;
using Locker = MapGeneration.Distributors.Locker;
using PrimitiveObjectToy = AdminToys.PrimitiveObjectToy;
using Random = UnityEngine.Random;
using SpawnableCullingParent = AdminToys.SpawnableCullingParent;
using TextToy = AdminToys.TextToy;
using WaypointToy = AdminToys.WaypointToy;

namespace ProjectMER.Features.Serializable.Schematics;

public class SchematicBlockData
{
	public virtual string Name { get; set; }

	public virtual int ObjectId { get; set; }

	public virtual int ParentId { get; set; }

	public virtual string AnimatorName { get; set; }

	public virtual Vector3 Position { get; set; }

	public virtual Vector3 Rotation { get; set; }

	public virtual Vector3 Scale { get; set; }

	public virtual BlockType BlockType { get; set; }

	public virtual Dictionary<string, object> Properties { get; set; }

	internal Color PrimitiveColor(Color color)
	{
		if (!Properties.TryGetValue("EmissionIntensity", out var raw)) return color;
		float intensity = raw switch
		{
			float f => f,
			double d => (float)d,
			int i => i,
			long l => l,
			_ => float.TryParse(raw?.ToString(), System.Globalization.NumberStyles.Float,
				System.Globalization.CultureInfo.InvariantCulture, out float value) ? value : 0f
		};
		return SerializablePrimitive.Emissive(color, intensity);
	}

	internal bool IsPipe => BlockType == BlockType.NativePrefab && Properties.TryGetValue("Prefab", out var model) &&
		model is "Pipes Long Open Connector" or "Pipes Short Open Connector" or "Huge Orange Pipes Open Connector";

	// These connectors share the pipe prefab's static RoomConnector behaviour.
	// Exclude spawnable, lighted, interactable and custom-configured variants.
	internal bool CacheConnectorPose => IsPipe ||
	    (ProjectMER.Singleton.Config!.AutoOptimization && BlockType == BlockType.NativePrefab &&
	     Properties.TryGetValue("Prefab", out var name) && name is "Simple Boxes Open Connector" &&
	     string.IsNullOrEmpty(AnimatorName) && Properties.Count == 1);

	public bool ShouldCreateClientSideToy()
	{
		if (!ProjectMER.Singleton.Config!.UseClientSideStaticToys || Properties == null ||
			!Properties.TryGetValue("Static", out object isStatic) || !Convert.ToBoolean(isStatic))
		{
			return false;
		}

		if (!string.IsNullOrEmpty(AnimatorName))
			return false;

		return BlockType switch
		{
			// BlockType.Empty => !Properties.TryGetValue("Damageable", out object damageableObj) || !Convert.ToBoolean(damageableObj),
			BlockType.Primitive => (!Properties.TryGetValue("Scp106Passable", out object scp106Passable) 
			                        || !Convert.ToBoolean(scp106Passable)) && 
			                       (!Properties.TryGetValue("GhostlyPassable", out object ghostlyPassable) 
			                        || !Convert.ToBoolean(ghostlyPassable)),
			BlockType.Light => !Properties.TryGetValue("Flicker", out object flicker) || !Convert.ToBoolean(flicker),
			BlockType.Text => true,
			BlockType.Capybara => true,
			// BlockType.CullingParent => true,
			_ => false,
		};
	}

	public ClientSideToyAnchor CreateClientSideToyAnchor()
	{
		GameObject gameObject = new("Client-side toy anchor");
		var anchor = gameObject.AddComponent<ClientSideToyAnchor>();

		if (BlockType == BlockType.Primitive && GetPrimitiveFlags().HasFlag(PrimitiveFlags.Collidable))
			AddCollider(gameObject);

		return anchor;
	}

	public bool TryCreateClientSideToy(ClientSideToyAnchor anchor, Transform parentTransform, out ClientSideAdminToy? clientSideToy)
	{
		clientSideToy = null;
		if (!ShouldCreateClientSideToy())
			return false;

		ClientSideAdminToy toy = BlockType switch
		{
			BlockType.Empty => new ClientSidePrimitive()
			{
				Type = PrimitiveToyType.Cube,
				Color = Color.white,
				Flags = PrimitiveFlags.None
			},
			BlockType.Primitive => new ClientSidePrimitive
			{
				Type = (PrimitiveToyType)Convert.ToInt32(Properties["PrimitiveType"]),
				Color = PrimitiveColor(Properties["Color"].ToString().GetColorFromString()),
				Flags = GetPrimitiveFlags(),
			},
			BlockType.Light => CreateClientSideLight(),
			BlockType.Text => new ClientSideTextToy
			{
				Size = Properties["DisplaySize"].ToVector2() * 20f,
				TextFormat = Convert.ToString(Properties["Text"]),
			},
			BlockType.Capybara => new ClientSideCapybara()
			{
				Collidable = !Properties.TryGetValue("Collidable", out object collidableObj) || Convert.ToBoolean(collidableObj),
			},
			BlockType.CullingParent => new ClientSideCullingParent()
			{
				BoundsPosition	= parentTransform != null ? parentTransform.TransformPoint(Position) : Position,
				Size = Properties.TryGetValue("BoundsSize", out var value) ? value.ToVector3() : Scale,
			},
			_ => null!,
		};

		toy.LocalPosition = Position;
		toy.LocalRotation = Quaternion.Euler(Rotation);
		toy.Scale = Scale;
		toy.IsStatic = true;
		toy.NetId = anchor.NetId;
		toy.SetParent(parentTransform);
		clientSideToy = toy;
		return true;
	}

	private ClientSideLightSourceToy CreateClientSideLight()
	{
		ClientSideLightSourceToy light = new()
		{
			LightType = Properties.TryGetValue("LightType", out object lightType)
				? (LightType)Convert.ToInt32(lightType)
				: LightType.Point,
			LightColor = Properties["Color"].ToString().GetColorFromString(),
			LightIntensity = Convert.ToSingle(Properties["Intensity"]),
			LightRange = Convert.ToSingle(Properties["Range"]),
		};

		light.ShadowType = Properties.TryGetValue("ShadowType", out var mode)
			? (LightShadows)Convert.ToInt32(mode)
			: Properties.TryGetValue("Shadows", out var legacy) && Convert.ToBoolean(legacy)
				? LightShadows.Soft : LightShadows.None;
		light.LightShape = Properties.TryGetValue("Shape", out var shape) ? (LightShape)Convert.ToInt32(shape) : default;
		light.SpotAngle = Properties.TryGetValue("SpotAngle", out var angle) ? Mathf.Clamp(Convert.ToSingle(angle), 1f, 179f) : 30f;
		light.InnerSpotAngle = Mathf.Clamp(Properties.TryGetValue("InnerSpotAngle", out var inner) ? Convert.ToSingle(inner) : 21.8f, 0f, light.SpotAngle);
		light.ShadowStrength = Properties.TryGetValue("ShadowStrength", out var strength) ? Mathf.Clamp01(Convert.ToSingle(strength)) : 1f;
		return light;
	}

	// Keep serialized data intact: this instance may be spawned more than once.
    internal SchematicBlockData VisualCopy()
    {
        var copy = (SchematicBlockData)MemberwiseClone();
        copy.Properties = new Dictionary<string, object>(Properties, Properties.Comparer)
        {
            ["PrimitiveFlags"] = (byte)(GetPrimitiveFlags() & ~PrimitiveFlags.Collidable)
        };
        return copy;
    }

    internal PrimitiveFlags GetPrimitiveFlags()
	{
		if (Properties.TryGetValue("PrimitiveFlags", out object flags))
			return (PrimitiveFlags)Convert.ToByte(flags);

		PrimitiveFlags primitiveFlags = PrimitiveFlags.Visible;
		if (Scale.x >= 0f)
			primitiveFlags |= PrimitiveFlags.Collidable;
		return primitiveFlags;
	}

	private void AddCollider(GameObject gameObject)
	{
		PrimitiveToyType newPrim = (PrimitiveToyType)Convert.ToInt32(Properties["PrimitiveType"]);
		if (newPrim == PrimitiveToyType.Cube)
		{
			gameObject.AddComponent<BoxCollider>();
			return;
		}

		MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
		ReadOnlySpan<PrimitiveToyMeshPair> all = FastResourcesDatabase.GetAll<PrimitiveToyMeshPair>();
		foreach (var primitiveToyMeshPair in all)
		{
			if (primitiveToyMeshPair.Type == newPrim)
				{
                meshCollider.sharedMesh = newPrim == PrimitiveToyType.Plane
                    ? PlaneCollision.Simplify(primitiveToyMeshPair.Mesh) : primitiveToyMeshPair.Mesh;
                break;
            }
		}
		
		if (meshCollider.sharedMesh == null)
			return;
		
		meshCollider.convex = newPrim != PrimitiveToyType.Plane && newPrim != PrimitiveToyType.Quad && newPrim != PrimitiveToyType.Triangle && newPrim != PrimitiveToyType.Triangle90;
	}

	internal bool UseModelPose => BlockType is BlockType.Door or BlockType.NativePrefab or BlockType.TeslaGate
		or BlockType.Pickup or BlockType.Camera or BlockType.CameraTransfer or BlockType.Generator;

	internal Vector3 PlacementScale => BlockType switch
	{
		BlockType.Empty when Scale == Vector3.zero => Vector3.one,
		BlockType.CameraTransfer => Vector3.one * 0.01f,
		_ => Scale,
	};

	internal void Place(Transform target, Transform parent)
	{
		bool detach = BlockType is BlockType.Door or BlockType.CullingParent or BlockType.MirrorPrefab
			or BlockType.NativePrefab or BlockType.TeslaGate;
		target.SetParent(parent, BlockType == BlockType.Waypoint);
		var rotation = Quaternion.Euler(Rotation);
		var scale = PlacementScale;
		if (UseModelPose && PrefabManager.TryGetModelPose(target, out var pose))
			pose.Apply(target, Position, rotation, scale);
		else
		{
			target.SetLocalPositionAndRotation(Position, rotation);
			if (BlockType != BlockType.Waypoint) target.localScale = scale;
		}
		if (!detach) return;
		// Doors and other independent network roots must detach before Mirror spawns them.
		target.SetParent(null, true);
		if (target.TryGetComponent(out TeslaGate gate)) TeslaRooms.Place(gate);
	}

	private bool ReplacedByLegacyObject(SchematicObject root, Transform parent)
	{
		if (root.LoadingMap is not { IsLoading: true } map) return false;
		if (BlockType == BlockType.TeslaGate)
			return !root.KeepEmbeddedTeslaGates && map.MatchLegacyGate(Name, parent.TransformPoint(Position));
		// Native models were never split into standalone map entries.
		return BlockType != BlockType.NativePrefab && map.HasLoadedObject(Name);
	}

	public GameObject? Create(SchematicObject schematicObject, Transform parentTransform)
	{
		Properties ??= new();
		var commonBlock = BlockType is BlockType.Light or BlockType.Empty or BlockType.Interactable
			or BlockType.Primitive or BlockType.Schematic or BlockType.Pickup or BlockType.Waypoint or BlockType.Text;

		if (!commonBlock && ProjectMER.Singleton.Config!.BackwardСompatibility &&
		    ReplacedByLegacyObject(schematicObject, parentTransform))
		{
			GameObject obj = CreateEmpty();
			obj.name = Name;
			obj.transform.SetParent(parentTransform, false);
			obj.transform.SetLocalPositionAndRotation(Position, Quaternion.Euler(Rotation));
			obj.transform.localScale = Scale;
			return obj;
		}

		GameObject? gameObject = BlockType switch
		{
			BlockType.Empty => CreateEmpty(schematicObject),
			BlockType.Primitive => CreatePrimitive(),
			BlockType.Light => CreateLight(schematicObject),
			BlockType.Pickup => CreatePickup(schematicObject),
			BlockType.Schematic => CreateSchematicRoot(),
			BlockType.Workstation => CreateWorkstation(),
			BlockType.Teleport => CreateTeleport(schematicObject),
			BlockType.Text => CreateText(),
			BlockType.Interactable => CreateInteractable(),
			BlockType.Waypoint => CreateWaypoint(),
			BlockType.Locker => CreateLocker(),
			BlockType.Door => CreateDoor(),
			BlockType.NativePrefab => CreateNativePrefab(),
			BlockType.TeslaGate => SerializableTeslaGate.Create(Properties.TryGetValue("Prefab", out var model) ? model?.ToString() : null),
			BlockType.Camera => CreateCamera(),
			BlockType.ShootingTarget => CreateShootingTarget(),
			BlockType.PlayerSpawnPoint => CreatePlayerSpawnPoint(schematicObject, parentTransform),
			BlockType.Capybara => CreateCapybara(),
			BlockType.PlayerBlocker => CreatePlayerBlocker(),
			BlockType.CullingParent => CreateCullingParent(),
			BlockType.MirrorPrefab => CreateMirrorPrefab(),
			BlockType.Clutter => CreateClutter(),
			BlockType.Trigger => CreateTrigger(schematicObject),
			BlockType.AudioPlayer => CreateAudioPlayer(schematicObject),
			BlockType.CullingZone => CreateCullingZone(),
			BlockType.Generator => CreateGenerator(),
			BlockType.CameraTransfer => CreateCameraTransfer(schematicObject),
			_ => CreateEmpty(fallback: true)
		};
		
		if (gameObject == null)
			return null;
		gameObject.name = Name;

		Transform transform = gameObject.transform;
		Place(transform, parentTransform);
		
		if (gameObject.TryGetComponent(out AdminToyBase adminToyBase))
		{
			if (Properties != null)
			{
				if (Properties.TryGetValue("Static", out object isStatic) && Convert.ToBoolean(isStatic))
				{
					adminToyBase.NetworkIsStatic = true;
				} else if (Properties.TryGetValue("MovementSmoothing", out object movementSmoothing))
				{
					adminToyBase.NetworkMovementSmoothing = Convert.ToByte(movementSmoothing);
				} else
				{
					adminToyBase.NetworkMovementSmoothing = 60;
				}
			}

			if (adminToyBase is WaypointToy waypointToy)
			{
				waypointToy.BoundsSize = Scale;
			}
		}

		if (gameObject.TryGetComponent(out SpawnableCullingParent cullingParent))
		{
			cullingParent.NetworkBoundsPosition = gameObject.transform.position;
			if (Properties != null && Properties.TryGetValue("BoundsSize", out var value))
				cullingParent.NetworkBoundsSize = value.ToVector3();
			else
				cullingParent.NetworkBoundsSize = Scale;
		}

		// if (gameObject.TryGetComponent(out StructurePositionSync structurePositionSync))
		// {
		// 	structurePositionSync.Network_position = gameObject.transform.position;
		// 	structurePositionSync.Network_rotationY =
		// 		(sbyte)Mathf.RoundToInt(gameObject.transform.rotation.eulerAngles.y / 5.625f);
		// }

		if (BlockType == BlockType.Teleport)
			transform.position += Vector3.up * TeleportValue("TriggerOffsetY", 1f);

		return gameObject;
	}

	internal bool TryGetSchematicReference(out string schematicName, out string? folderPath)
	{
		schematicName = string.Empty;
		folderPath = null;

		if (Properties == null || !Properties.TryGetValue("SchematicName", out object nameValue) ||
		    nameValue is not string configuredName || string.IsNullOrWhiteSpace(configuredName))
		{
			Logger.Error($"Schematic block '{Name}' (ObjectId {ObjectId}) requires a non-empty Properties['SchematicName'] value.");
			return false;
		}

		if (Properties.TryGetValue("FolderPath", out object folderValue) && folderValue != null)
		{
			if (folderValue is not string configuredFolder)
			{
				Logger.Error($"Schematic block '{Name}' (ObjectId {ObjectId}) has an invalid Properties['FolderPath']; expected a string.");
				return false;
			}

			if (!string.IsNullOrWhiteSpace(configuredFolder))
				folderPath = configuredFolder.Trim();
		}

		schematicName = configuredName.Trim();
		return true;
	}

	private static GameObject? CreateSchematicRoot()
	{
		if (!PrefabManager.Initialized)
			PrefabManager.RegisterPrefabs();

		PrimitiveObjectToy root = UnityEngine.Object.Instantiate(PrefabManager.PrimitiveObject);
		root.NetworkPrimitiveFlags = PrimitiveFlags.None;
		root.NetworkMovementSmoothing = 60;
		if (!root.TryGetComponent(out NetworkIdentity _))
		{
			Logger.Error("HMEReborn's primitive prefab has no NetworkIdentity; cannot create a nested schematic root.");
			UnityEngine.Object.Destroy(root.gameObject);
			return null;
		}

		return root.gameObject;
	}

	private GameObject CreateEmpty(SchematicObject? schematicObject = null, bool fallback = false)
	{
		if (fallback)
			Logger.Warn($"{BlockType} is not yet implemented. Object will be an empty GameObject instead.");

		PrimitiveObjectToy primitive = GameObject.Instantiate(PrefabManager.PrimitiveObject);
		primitive.NetworkPrimitiveFlags = PrimitiveFlags.None;
		
		if (!Properties.TryGetValue("Damageable", out object damageableObj) &&
			!Properties.TryGetValue("IsDamaged", out damageableObj))
		{
			return primitive.gameObject;
		}
		
		var damageable = Convert.ToBoolean(damageableObj);
		if (!damageable)
		{
			return primitive.gameObject;
		}
		var damageableObject = primitive.gameObject.AddComponent<DamageableObject>();
		if (Properties.TryGetValue("Health", out object healthObj))
		{
			float health = Convert.ToSingle(healthObj);
			damageableObject.Health = float.IsNaN(health) || float.IsInfinity(health) ? 100f : Mathf.Max(.1f, health);
		}

		if (Properties.TryGetValue("Weapons", out object weaponsObj))
		{
			foreach (var weapon in (List<object>)weaponsObj)
			{
				damageableObject.Weapons.Add((ItemType)Convert.ToInt32(weapon));
			}
		}

		if (Properties.TryGetValue("ExplosionTypes", out object explosionTypesObj))
		{
			damageableObject.ExplosionTypes.Clear();
			foreach (var role in (List<object>)explosionTypesObj)
			{
				damageableObject.ExplosionTypes.Add((ExplosionType)Convert.ToInt32(role));
			}
		}

		if (Properties.TryGetValue("Roles", out object rolesObj))
		{
			foreach (var role in (List<object>)rolesObj)
			{
				damageableObject.Roles.Add((RoleTypeId)Convert.ToSByte(role));
			}
		}

		damageableObject.SchematicObject = schematicObject;
		damageableObject.ObjectId = ObjectId;
		return primitive.gameObject;
	}

	private GameObject CreatePrimitive()
	{
		PrimitiveObjectToy primitive = GameObject.Instantiate(PrefabManager.PrimitiveObject);

		primitive.NetworkPrimitiveType = (PrimitiveToyType)Convert.ToInt32(Properties["PrimitiveType"]);
		primitive.NetworkMaterialColor = PrimitiveColor(Properties["Color"].ToString().GetColorFromString());
		
		primitive.NetworkPrimitiveFlags = GetPrimitiveFlags();

		var scp106Passable = false;
		var ghostlyPassable = false;
		if (Properties.TryGetValue("Scp106Passable", out object scp106PassableObj))
		{
			scp106Passable = Convert.ToBoolean(scp106PassableObj);
		}

		if (Properties.TryGetValue("GhostlyPassable", out object ghostlyPassableObj))
		{
			ghostlyPassable = Convert.ToBoolean(ghostlyPassableObj);
		}

		if (scp106Passable || ghostlyPassable)
		{
			var passableObject = primitive.gameObject.AddComponent<PassableObject>();
			passableObject.Scp106Passable = scp106Passable;
			passableObject.GhostlyPassable = ghostlyPassable;
		}
		
		return primitive.gameObject;
	}

	private GameObject CreateLight(SchematicObject schematicObject)
	{
		LightSourceToy light = GameObject.Instantiate(PrefabManager.LightSource);

		var settings = CreateClientSideLight();
		light.NetworkLightType = settings.LightType;
		light.NetworkLightColor = settings.LightColor;
		light.NetworkLightIntensity = settings.LightIntensity;
		light.NetworkLightRange = settings.LightRange;
		light.NetworkShadowType = settings.ShadowType;
		light.NetworkLightShape = settings.LightShape;
		light.NetworkSpotAngle = settings.SpotAngle;
		light.NetworkInnerSpotAngle = settings.InnerSpotAngle;
		light.NetworkShadowStrength = settings.ShadowStrength;

		if (Properties.TryGetValue("Flicker", out object flickerEnable))
		{
			if (!Convert.ToBoolean(flickerEnable)) 
				return light.gameObject;
			var flicker = light.gameObject.AddComponent<FlickerController>();
			flicker.ObjectId = ObjectId;
			flicker.AddSchematic(schematicObject);
			if (Properties.TryGetValue("FlickerZone", out var obj))
			{
				flicker.Zone = (FacilityZone)Convert.ToInt32(obj);
			}

			if (Properties.TryGetValue("Cycle", out obj))
			{
				flicker.Cycle = Convert.ToBoolean(obj);
			}
			
			if (Properties.TryGetValue("RandomInRange", out obj))
			{
				flicker.RandomInRange = Convert.ToBoolean(obj);
			}

			if (flicker.RandomInRange)
			{
				if (Properties.TryGetValue("MaxOn", out obj))
				{
					flicker.MaxOn = Convert.ToSingle(obj);
				}

				if (Properties.TryGetValue("MinOn", out obj))
				{
					flicker.MinOn = Convert.ToSingle(obj);
				}

				if (Properties.TryGetValue("MaxOff", out obj))
				{
					flicker.MaxOff = Convert.ToSingle(obj);
				}

				if (Properties.TryGetValue("MinOff", out obj))
				{
					flicker.MinOff = Convert.ToSingle(obj);
				}
			}
			else
			{
				if (Properties.TryGetValue("TimeToOn", out obj))
				{
					flicker.TimeToOn = Convert.ToSingle(obj);
				}

				if (Properties.TryGetValue("TimeToOff", out obj))
				{
					flicker.TimeToOff = Convert.ToSingle(obj);
				}
			}
		}
		
		return light.gameObject;
	}

    private GameObject CreatePickup(SchematicObject schematicObject)
    {
        if (Properties.TryGetValue("Chance", out object property))
        {
            float chance = Mathf.Clamp(Convert.ToSingle(property), 0f, 100f);
            // Random.Range(float, float) excludes the upper bound. Comparing
            // against the configured percentage gives exact 0% and 100% edges.
            if (UnityEngine.Random.Range(0f, 100f) >= chance)
                return new("Empty Pickup");
        }

#if EXILED
        if (Properties.TryGetValue("CustomItem", out object customItemObj))
        {
            string customItemName = Convert.ToString(customItemObj);

            if (!string.IsNullOrWhiteSpace(customItemName) &&
                Exiled.CustomItems.API.Features.CustomItem.TryGet(customItemName, out var customItem))
            {
                var exiledPickup = customItem!.Spawn(Vector3.zero);

                if (exiledPickup != null)
                {
                    var labPickup = LabApi.Features.Wrappers.Pickup.Get(exiledPickup.Base);
                    return labPickup.GameObject;
                }
            }
        }
#endif


		//fb
        Pickup fallback = Pickup.Create(
            (ItemType)Convert.ToInt32(Properties["ItemType"]),
            Vector3.zero,
            Quaternion.identity,
            Vector3.one,
            false
        )!;

        if (Properties.TryGetValue("Locked", out object locked) && Convert.ToBoolean(locked))
            schematicObject.TrackButton(PickupEventsHandler.Register(fallback, schematicObject));

        return fallback.GameObject;
    }

	private GameObject CreateWorkstation()
	{
		WorkstationController workstation = GameObject.Instantiate(PrefabManager.Workstation);
		workstation.NetworkStatus = (byte)(Properties.TryGetValue("IsInteractable", out object isInteractable) && Convert.ToBoolean(isInteractable) ? 0 : 4);
		NetworkServer.UnSpawn(workstation.gameObject);
		return workstation.gameObject;
	}

	private float TeleportValue(string key, float fallback)
	{
		if (!Properties.TryGetValue(key, out var raw) || raw == null ||
		    !float.TryParse(Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture),
			    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ||
		    float.IsInfinity(value) || float.IsNaN(value)) return fallback;
		return value;
	}

	private GameObject? CreateTeleport(SchematicObject schematicObject)
	{
		GameObject gameObject = new("Teleport");
		gameObject.AddComponent<BoxCollider>().isTrigger = true;
		var teleport = gameObject.AddComponent<SchematicTeleportObject>();
		teleport.Cooldown = Mathf.Max(0f, TeleportValue("Cooldown", .5f));
		teleport.ArrivalOffsetY = TeleportValue("ArrivalOffsetY", 0f);
		if (Properties.TryGetValue("Targets", out var raw) && raw is IEnumerable<object> list)
			teleport.Targets = list.OfType<string>().Select(id => id.Trim()).Where(id => id.Length > 0)
				.Distinct(StringComparer.Ordinal).ToList();

		teleport.Id = Name;
		teleport.Register(schematicObject);
		if (!teleport.SchematicObject)
		{
			GameObject.Destroy(gameObject);
			return null;
		}
		return gameObject;
	}

	private GameObject CreateLocker()
	{
		Locker lockerPrefab = (LockerType)Convert.ToInt32(Properties["LockerType"]) switch
		{
			LockerType.PedestalScp500 => PrefabManager.PedestalScp500,
			LockerType.LargeGun => PrefabManager.LockerLargeGun,
			LockerType.RifleRack => PrefabManager.LockerRifleRack,
			LockerType.Misc => PrefabManager.LockerMisc,
			LockerType.Medkit => PrefabManager.LockerRegularMedkit,
			LockerType.Adrenaline => PrefabManager.LockerAdrenalineMedkit,
			LockerType.PedestalScp018 => PrefabManager.PedestalScp018,
			LockerType.PedestalScp207 => PrefabManager.PedstalScp207,
			LockerType.PedestalScp244 => PrefabManager.PedestalScp244,
			LockerType.PedestalScp268 => PrefabManager.PedestalScp268,
			LockerType.PedestalScp1853 => PrefabManager.PedstalScp1853,
			LockerType.PedestalScp2176 => PrefabManager.PedestalScp2176,
			LockerType.PedestalScpScp1576 => PrefabManager.PedestalScp1576,
			LockerType.PedestalAntiScp207 => PrefabManager.PedestalAntiScp207,
			LockerType.PedestalScp1344 => PrefabManager.PedestalScp1344,
			LockerType.ExperimentalWeapon => PrefabManager.LockerExperimentalWeapon,
			_ => throw new InvalidOperationException(),
		};
		Locker locker = GameObject.Instantiate(lockerPrefab);

		List<SerializableLockerChamber> convertedChambers = new(((List<object>)Properties["Chambers"]).Count);
		foreach (var json in (List<object>)Properties["Chambers"])
		{
			var chamber = Convert.ToString(json);
			convertedChambers.Add(JsonSerializer.Deserialize<SerializableLockerChamber>(chamber));
		}

		List<SerializableLockerLoot> convertedLoot = new(((List<object>)Properties["Loot"]).Count);
		foreach (var json in (List<object>)Properties["Loot"])
		{
			var loot = Convert.ToString(json);
			convertedLoot.Add(JsonSerializer.Deserialize<SerializableLockerLoot>(loot));
		}

		LabApiLocker labApiLocker = LabApiLocker.Get(locker);
		labApiLocker.ClearLockerLoot();
		foreach (var loot in convertedLoot)
		{
			labApiLocker.AddLockerLoot(loot.TargetItem, loot.RemainingUses, loot.ProbabilityPoints, loot.MinPerChamber,
				loot.MaxPerChamber);
		}

		int i = 0;
		labApiLocker.ClearAllChambers();
		foreach (LapApiLockerChamber chamber in labApiLocker.Chambers)
		{
			if (i > convertedChambers.Count - 1)
				break;
			
			if (chamber.Base is PrecisionLockerChamber precisionLockerChamber && chamber.Base.Spawnpoint == null)
			{
				if (precisionLockerChamber._spawnpointOverrides.Length > 1)
					chamber.Base.Spawnpoint = precisionLockerChamber._spawnpointOverrides[1].Spawnpoint;
				else if (precisionLockerChamber._spawnpointOverrides.Length == 1)
					chamber.Base.Spawnpoint = precisionLockerChamber._spawnpointOverrides[0].Spawnpoint;
			}
			
			chamber.AcceptableItems = convertedChambers[i].AcceptableItems.ToArray();
			chamber.RequiredPermissions = convertedChambers[i].RequiredPermissions;
			i++;
		}

		NetworkServer.UnSpawn(locker.gameObject);

		Timing.CallDelayed(0.25f, () =>
		{
			i = 0;
			foreach (LapApiLockerChamber chamber in labApiLocker.Chambers)
			{
				if (i >= convertedChambers.Count) break;
				chamber.IsOpen = convertedChambers[i].IsOpen;
				i++;
			}
		});

		return locker.gameObject;
	}

	private GameObject? CreateNativePrefab()
    {
        var prefab = PrefabManager.FindNative(Convert.ToString(Properties["Prefab"]));
        if (!prefab) return null;
        var obj = GameObject.Instantiate(prefab);
        // Checkpoint prefabs rely on map generation to supply a unique room name.
        // A loose clone has no such name and must not register a blank tag.
        if (obj.TryGetComponent(out DoorNametagExtension tag) && string.IsNullOrEmpty(tag.GetName))
            tag.enabled = false;
		bool is914Door = prefab.name.Contains("914", StringComparison.OrdinalIgnoreCase) &&
			prefab.name.Contains("Door", StringComparison.OrdinalIgnoreCase);
        if (!is914Door && HasDoorSettings())
            foreach (var door in obj.GetComponentsInChildren<DoorVariant>(true))
                ApplyDoor(door);
        return obj;
    }

    private bool HasDoorSettings() => Properties.ContainsKey("IsOpen") || Properties.ContainsKey("IsClosed") ||
        Properties.ContainsKey("IsLocked") || Properties.ContainsKey("RequiredPermissions") ||
        Properties.ContainsKey("IsBreakable");

    private GameObject CreateDoor()
	{
		DoorType type = (DoorType)Convert.ToInt32(Properties["DoorType"]);
		var permissions = (DoorPermissionFlags)Convert.ToUInt16(Properties["RequiredPermissions"]);
		DoorVariant prefab = PrefabManager.GetDoorPrefab(type, permissions, PrefabManager.DoorEz);

		DoorVariant doorVariant = GameObject.Instantiate(prefab);
        ApplyDoor(doorVariant);
        return doorVariant.gameObject;
    }

    private void ApplyDoor(DoorVariant doorVariant)
    {
		var permissions = (DoorPermissionFlags)Convert.ToUInt16(Properties.GetValueOrDefault("RequiredPermissions", 0));
		if (doorVariant.TryGetComponent(out DoorRandomInitialStateExtension doorRandomInitialStateExtension))
			GameObject.Destroy(doorRandomInitialStateExtension);

		bool isOpen = Properties.TryGetValue("IsOpen", out var rawIsOpen)
			? Convert.ToBoolean(rawIsOpen)
			: !Convert.ToBoolean(Properties.GetValueOrDefault("IsClosed", false));
		doorVariant.NetworkTargetState = isOpen;
		doorVariant.ServerChangeLock(DoorLockReason.SpecialDoorFeature, Convert.ToBoolean(Properties.GetValueOrDefault("IsLocked", false)));
		doorVariant.RequiredPermissions = new DoorPermissionsPolicy(
			permissions,
			Convert.ToBoolean(Properties.GetValueOrDefault("RequireAll", true)));
		if (Properties.TryGetValue("IsBreakable", out var rawIsBreakable))
			SerializableDoor.ApplyBreakability(doorVariant, Convert.ToBoolean(rawIsBreakable));
		}

	private GameObject CreateCamera()
	{
		Scp079CameraToy prefab = (CameraType)Convert.ToInt32(Properties["CameraType"]) switch
		{
			CameraType.Lcz => PrefabManager.CameraLcz,
			CameraType.Hcz => PrefabManager.CameraHcz,
			CameraType.Ez => PrefabManager.CameraEz,
			CameraType.EzArm => PrefabManager.CameraEzArm,
			CameraType.Sz => PrefabManager.CameraSz,
			_ => throw new InvalidOperationException(),
		};
		
		Scp079CameraToy cameraVariant = GameObject.Instantiate(prefab);
		cameraVariant.NetworkScale = Scale == Vector3.zero ? Vector3.one : Scale;
		cameraVariant.NetworkMovementSmoothing = 60;
		cameraVariant.NetworkLabel = Convert.ToString(Properties["Label"]);
		cameraVariant.SetRoom(null, null);
		
		return cameraVariant.gameObject;
	}

	private GameObject CreateShootingTarget()
	{
		ShootingTarget prefab = (TargetType)Convert.ToInt32(Properties["TargetType"]) switch
		{
			TargetType.Binary => PrefabManager.ShootingTargetBinary,
			TargetType.ClassD => PrefabManager.ShootingTargetDBoy,
			TargetType.Sport => PrefabManager.ShootingTargetSport,
			_ => throw new InvalidOperationException(),
		};
		
		ShootingTarget shootingTarget = GameObject.Instantiate(prefab);
		return shootingTarget.gameObject;
	}

	private GameObject CreatePlayerSpawnPoint(SchematicObject schematicObject,Transform parent)
	{
		var spawn = new GameObject("PlayerSpawnpoint");
		var component = spawn.AddComponent<SchematicPlayerSpawnpointObject>();
		foreach (var role in (List<object>)Properties["Roles"])
		{
			component.Roles.Add((RoleTypeId)Convert.ToSByte(role));
		}
		return spawn;
	}

	private GameObject CreateCapybara()
	{
		CapybaraToy capybaraToy = GameObject.Instantiate(PrefabManager.Capybara);
		if (Properties.TryGetValue("Collidable", out object collidableObj))
		{
			capybaraToy.NetworkCollisionsEnabled = Convert.ToBoolean(collidableObj);
		}
		else
		{
			capybaraToy.NetworkCollisionsEnabled = true;
		}
		return capybaraToy.gameObject;
	}

	private GameObject CreateText()
	{
		TextToy text = GameObject.Instantiate(PrefabManager.Text);

		text.TextFormat = Convert.ToString(Properties["Text"]);
		text.DisplaySize = Properties["DisplaySize"].ToVector2() * 20f;

		return text.gameObject;
	}

	private GameObject CreateInteractable()
	{
		InvisibleInteractableToy interactable = GameObject.Instantiate(PrefabManager.Interactable);
		interactable.NetworkShape = (InvisibleInteractableToy.ColliderShape)Convert.ToInt32(Properties["Shape"]);
		interactable.NetworkInteractionDuration = Convert.ToSingle(Properties["InteractionDuration"]);
		interactable.NetworkIsLocked = Properties.TryGetValue("IsLocked", out object isLocked) && Convert.ToBoolean(isLocked);

		return interactable.gameObject;
	}

	private GameObject CreateWaypoint()
	{
		WaypointToy waypoint = GameObject.Instantiate(PrefabManager.Waypoint);
		if (Properties.TryGetValue("Priority", out var priorityObj))
		{
			waypoint.NetworkPriority = Convert.ToSingle(priorityObj);
		}
		return waypoint.gameObject;
	}

	private GameObject CreatePlayerBlocker()
	{
		PrimitiveObjectToy primitive = GameObject.Instantiate(PrefabManager.PrimitiveObject);
		var primitiveType = (PrimitiveToyType)Convert.ToInt32(Properties["PrimitiveType"]);
		
		primitive.NetworkPrimitiveType = primitiveType;
		primitive.NetworkPrimitiveFlags = PrimitiveFlags.Collidable;

		var itemsAllowed = true;
		var bulletsAllowed = true;
		if (Properties.TryGetValue("ItemsAllowed", out object itemsAllowedObj))
		{
			itemsAllowed = Convert.ToBoolean(itemsAllowedObj);
		}

		if (Properties.TryGetValue("BulletsAllowed", out object bulletsAllowedObj))
		{
			bulletsAllowed = Convert.ToBoolean(bulletsAllowedObj);
		}
		
		var playerBlocker = primitive.gameObject.AddComponent<PlayerBlockerObject>();
		
		if (Properties.TryGetValue("Roles", out object rolesObj))
		{
			foreach (var role in (List<object>)rolesObj)
			{
				playerBlocker.Roles.Add((RoleTypeId)Convert.ToSByte(role));
			}
		}
		
		playerBlocker.BulletsAllowed = bulletsAllowed;
		playerBlocker.ItemsAllowed = itemsAllowed;
		playerBlocker.UpdateState();
		
		return primitive.gameObject;
	}

	private GameObject CreateCullingParent()
	{
		var cullingParent = GameObject.Instantiate(PrefabManager.CullingParent);
		return cullingParent.gameObject;
	}

	private GameObject CreateMirrorPrefab()
	{
		var type = (MirrorPrefabType)Convert.ToInt32(Properties["MirrorType"]);
		var prefab = PrefabManager.GetMirrorPrefab(type);
		return GameObject.Instantiate(prefab);
	}

	private GameObject? CreateClutter()
	{
		float chance = Convert.ToSingle(Properties["SpawnChance"]);
		if (float.IsNaN(chance) || float.IsInfinity(chance))
			chance = 100f;
		chance = Mathf.Clamp(chance, 0f, 100f);
		// Random.Range(float, float) can return its inclusive lower bound; use >=
		// to make 0% truly impossible and 100% guaranteed.
		return Random.Range(0f, 100f) >= chance ? null : CreateEmpty();
	}

	public GameObject? CreateTrigger(SchematicObject schematicObject)
	{
		var empty = CreateEmpty();
		var gameObject = empty.gameObject;
		gameObject.name = "Trigger";
		gameObject.layer = 29;
		
		var primitiveType = (PrimitiveType)Convert.ToInt32(Properties["PrimitiveType"]);
		Collider collider;
		switch (primitiveType)
		{
			case PrimitiveType.Sphere:
				collider = gameObject.AddComponent<SphereCollider>();
				break;
			case PrimitiveType.Capsule:
			case PrimitiveType.Cylinder:
				var capsuleCollider = gameObject.AddComponent<CapsuleCollider>();
				capsuleCollider.radius = 0.5f;
				capsuleCollider.height = 2f;
				collider = capsuleCollider;
				break;
			default:
				collider = gameObject.AddComponent<BoxCollider>();
				break;
		}
		
		collider.isTrigger = true;
		gameObject.AddComponent<Rigidbody>().isKinematic = true;
		var triggerObject = gameObject.AddComponent<TriggerObject>();
		triggerObject.SchematicObject = schematicObject;
		triggerObject.ObjectId = ObjectId;
		
		if (Properties.TryGetValue("TargetType", out object targetType))
		{
			triggerObject.TargetType = (TriggerTargetType)Convert.ToInt32(targetType);
		}
		
		return gameObject;
	}

	public GameObject? CreateAudioPlayer(SchematicObject schematicObject)
	{
		GameObject gameObject = CreateEmpty();
		var settings = new AudioPlayerSettings();
		
		if (Properties.TryGetValue("FileName", out object fileNameObj))
			settings.FileName = Convert.ToString(fileNameObj);
		
		if (Properties.TryGetValue("IsShortClip", out object isShortClipObj))
			settings.IsShortClip = Convert.ToBoolean(isShortClipObj);
		
		if (Properties.TryGetValue("PlayOnSpawn", out object playOnSpawnObj))
			settings.PlayOnSpawn = Convert.ToBoolean(playOnSpawnObj);
		if (Properties.TryGetValue("Pause", out object paused))
			settings.Pause = Convert.ToBoolean(paused);
		
		if (Properties.TryGetValue("Loop", out object loopObj))
			settings.Loop = Convert.ToBoolean(loopObj);

		if (Properties.TryGetValue("IsSpatial", out object isSpatialObj))
			settings.IsSpatial = Convert.ToBoolean(isSpatialObj);

		if (Properties.TryGetValue("Volume", out object volumeObj))
			settings.Volume = Convert.ToSingle(volumeObj);
		
		if (Properties.TryGetValue("MinDistance", out object minDistanceObj))
			settings.MinDistance = Convert.ToSingle(minDistanceObj);

		if (Properties.TryGetValue("MaxDistance", out object maxDistanceObj))
			settings.MaxDistance = Convert.ToSingle(maxDistanceObj);
		
		if (Properties.TryGetValue("Speed", out object speedObj))
			settings.Speed = Convert.ToSingle(speedObj);
		
		schematicObject.AudioPlayerSettingsByObjectId.Add(ObjectId, settings);
		return gameObject;
	}

	public GameObject? CreateCullingZone()
	{
		var empty = CreateEmpty();
		var cullingZoneObject = empty.AddComponent<CullingZoneObject>();
		empty.layer = 29; // fence
		
		if (Properties.TryGetValue("ObjectPerSpawn", out object numberOfObjectPerSpawnObj))
			cullingZoneObject.NumberOfObjectPerSpawn = Convert.ToInt32(numberOfObjectPerSpawnObj);

		var colliderShape = InvisibleInteractableToy.ColliderShape.Sphere;
		if (Properties.TryGetValue("ColliderShape", out object colliderShapeObj))
			colliderShape = (InvisibleInteractableToy.ColliderShape)Convert.ToInt32(colliderShapeObj);

		var colliderSize = Vector3.one;
		if (Properties.TryGetValue("ColliderSize", out object colliderSizeObj))
		{
			colliderSize = colliderSizeObj.ToVector3();
		}
		
		var center = Properties.TryGetValue("ColliderCenter", out var offset) ? offset.ToVector3() : Vector3.zero;
		switch (colliderShape)
		{
			case InvisibleInteractableToy.ColliderShape.Sphere:
				var sphereCollider = cullingZoneObject.gameObject.AddComponent<SphereCollider>();
				sphereCollider.isTrigger = true;
				sphereCollider.center = center;
				sphereCollider.radius = colliderSize.x;
				break;
			case InvisibleInteractableToy.ColliderShape.Box:
				var boxCollider = cullingZoneObject.gameObject.AddComponent<BoxCollider>();
				boxCollider.isTrigger = true;
				boxCollider.size = colliderSize;
				if (Properties.TryGetValue("ColliderCenter", out object colliderCenterObj))
					boxCollider.center = colliderCenterObj.ToVector3();
				break;
			case InvisibleInteractableToy.ColliderShape.Capsule:
				var capsuleCollider = cullingZoneObject.gameObject.AddComponent<CapsuleCollider>();
				capsuleCollider.isTrigger = true;
				capsuleCollider.center = center;
				capsuleCollider.height = colliderSize.y;
				capsuleCollider.radius = colliderSize.x;
				break;
			default:
				sphereCollider = cullingZoneObject.gameObject.AddComponent<SphereCollider>();
				sphereCollider.isTrigger = true;
				sphereCollider.center = center;
				sphereCollider.radius = colliderSize.x;
				break;
		}
		
		return empty;
	}

	public GameObject? CreateGenerator()
	{
		var generator = GameObject.Instantiate(PrefabManager.Generator);
		Scp079Generator.GeneratorFlags flags = Scp079Generator.GeneratorFlags.None;
		
		if (Properties.TryGetValue("GeneratorFlags", out object generatorFlagsObj))
		{
			flags = (Scp079Generator.GeneratorFlags)Convert.ToByte(generatorFlagsObj);
		}

		if (flags.HasFlag(Scp079Generator.GeneratorFlags.Unlocked))
		{
			generator.IsUnlocked = true;
		}

		if (flags.HasFlag(Scp079Generator.GeneratorFlags.Open))
		{
			generator.IsOpen = true;
		}

		if (flags.HasFlag(Scp079Generator.GeneratorFlags.Activating))
		{
			generator.Activating = true;
			generator._leverStopwatch.Restart();
			generator.LastActivator = new Footprint();
		}

		if (flags.HasFlag(Scp079Generator.GeneratorFlags.Engaged))
		{
			generator.Engaged = true;
		}

		if (Properties.TryGetValue("RequiredPermissions", out object requiredPermissionsObj))
		{
			generator.RequiredPermissions = (DoorPermissionFlags)Convert.ToUInt16(requiredPermissionsObj);
		}

		if (Properties.TryGetValue("TotalActivationTime", out object totalActivationTimeObj))
		{
			generator.TotalActivationTime = Convert.ToSingle(totalActivationTimeObj);
		}

		if (Properties.TryGetValue("TotalDeactivationTime", out object totalDeactivationTimeObj))
		{
			generator.TotalDeactivationTime = Convert.ToSingle(totalDeactivationTimeObj);
		}
		
		return generator.gameObject;
	}

	public GameObject? CreateCameraTransfer(SchematicObject schematicObject)
	{
		Scp079CameraToy prefab;
		if (Properties.TryGetValue("CameraType", out object cameraObj))
		{
			prefab = (CameraType)Convert.ToInt32(cameraObj) switch
			{
				CameraType.Lcz => PrefabManager.CameraLcz,
				CameraType.Hcz => PrefabManager.CameraHcz,
				CameraType.Ez => PrefabManager.CameraEz,
				CameraType.EzArm => PrefabManager.CameraEzArm,
				CameraType.Sz => PrefabManager.CameraSz,
				_ => throw new InvalidOperationException(),
			};
		}
		else
		{
			prefab = PrefabManager.CameraLcz;
		}
		
		var camera = GameObject.Instantiate(prefab);

		return camera.gameObject;
	}
}
