using DisplayKit.Elements;
using UserSettings.ServerSpecific;
using UnityEngine;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.CustomHandlers;
using LabApi.Features.Wrappers;
using MEC;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.ToolGun;
using ProjectMER.HSM;

namespace ProjectMER.Events.Handlers.Internal;

public class ToolGunEventsHandler : CustomEventsHandler
{
	private readonly Dictionary<Player, ToolGunPanel> _panels = new();
	private readonly HashSet<Player> _hudErrors = new();
	private CoroutineHandle _toolGunCoroutine;
	private bool _enabled;

	internal void EnableHud()
	{
		if (_enabled) return;
		_enabled = true;
		ServerSpecificSettingsSync.ServerOnSettingValueReceived += OnSetting;
		StartHud();
	}

	private void OnSetting(ReferenceHub hub, ServerSpecificSettingBase setting)
	{
		if (Player.Get(hub) is Player player)
			ToolGunItem.ReceiveSchematicSetting(player, setting);
	}

	internal void DisableHud()
	{
		if (!_enabled) return;
		_enabled = false;
		ServerSpecificSettingsSync.ServerOnSettingValueReceived -= OnSetting;
		Stop();
		ToolGunItem.RemoveSchematicSettings();
		ServerSpecificSettingsSync.SendToAll();
	}

	public override void OnServerWaitingForPlayers()
	{
		if (_enabled) StartHud();
	}

	private void StartHud()
	{
		Stop();
		ToolGunItem.RefreshSchematicSettings();
		_toolGunCoroutine = Timing.RunCoroutine(ToolGunGUI());
	}

	public override void OnPlayerChangedItem(PlayerChangedItemEventArgs ev)
	{
		// Round restart stops the poll before the next WaitingForPlayers event.
		if (!_enabled || !_toolGunCoroutine.IsRunning) return;
		if (!ev.NewItem.IsToolGun(out _)) RemovePanel(ev.Player);
		else UpdatePlayer(ev.Player, Time.unscaledTime);
	}

	public override void OnPlayerLeft(PlayerLeftEventArgs ev)
	{
		ToolGunItem.ForgetPlayer(ev.Player);
		ToolGunEdits.Forget(ev.Player);
		RemovePanel(ev.Player);
		_hudErrors.Remove(ev.Player);
		ToolGunHandler.PlayerSelectedObjectDict.Remove(ev.Player);
	}

	public override void OnServerRoundRestarted() => Stop();

	private void Stop()
	{
		Timing.KillCoroutines(_toolGunCoroutine);
		foreach (Player player in _panels.Keys.ToArray()) RemovePanel(player);
		_hudErrors.Clear();
		ToolGunEdits.Reset();
	}

	private void RemovePanel(Player player)
	{
		if (!_panels.TryGetValue(player, out var panel)) return;
		_panels.Remove(player);
		try { panel.Dispose(); }
		catch (Exception e) { Logger.Error(e); }
	}

	private IEnumerator<float> ToolGunGUI()
	{
		var holders = new List<Player>();
		float discoverAt = 0;
		while (true)
		{
			yield return Timing.WaitForSeconds(_panels.Count == 0 ? 0.15f : 0.05f);
			if (_panels.Count == 0 && ToolGunItem.ItemDictionary.Count == 0) continue;
			float now = Time.unscaledTime;
			if (now >= discoverAt)
			{
				discoverAt = now + 1f;
				foreach (Player player in Player.ReadyList) UpdatePlayer(player, now);
			}
			else
			{
				holders.Clear();
				foreach (var holder in _panels.Keys) holders.Add(holder);
				foreach (var holder in holders) UpdatePlayer(holder, now);
			}
		}
	}

	private void UpdatePlayer(Player player, float now)
	{
		try
		{
			RefreshPanel(player, now);
			_hudErrors.Remove(player);
		}
		catch (Exception e)
		{
			RemovePanel(player);
			if (_hudErrors.Add(player)) Logger.Error(e);
		}
	}

	private void RefreshPanel(Player player, float now)
	{
		if (player.IsDestroyed || !player.CurrentItem.IsToolGun(out var gun))
		{
			RemovePanel(player);
			return;
		}

		if (_panels.TryGetValue(player, out var panel))
		{
			panel.Tick(player, gun, now);
			return;
		}

		var canvas = DisplayCanvas.Create();
		try
		{
			panel = new ToolGunPanel(canvas, ProjectMER.Singleton.Config!.ToolGunHudLineHeight);
			panel.Spawn(player);
			_panels.Add(player, panel);
		}
		catch
		{
			canvas.Destroy();
			throw;
		}
	}

	public override void OnPlayerDryFiringWeapon(PlayerDryFiringWeaponEventArgs ev)
	{
		if (!ev.Weapon.IsToolGun(out ToolGunItem toolGun))
			return;

		ev.IsAllowed = false;
		toolGun.Shot(ev.Player);
	}

	public override void OnPlayerReloadingWeapon(PlayerReloadingWeaponEventArgs ev)
	{
		if (!ev.Weapon.IsToolGun(out ToolGunItem toolGun))
			return;

		ev.IsAllowed = false;
		toolGun.SelectedObjectToSpawn--;
	}

	public override void OnPlayerDroppingItem(PlayerDroppingItemEventArgs ev)
	{
		if (!ev.Item.IsToolGun(out ToolGunItem toolGun))
			return;

		ev.IsAllowed = false;
		toolGun.SelectedObjectToSpawn++;
	}
}
