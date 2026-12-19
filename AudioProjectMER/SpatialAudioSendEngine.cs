using LabApi.Features.Wrappers;
using PlayerRoles;
using SecretLabNAudio.Core;
using SecretLabNAudio.Core.SendEngines;
using UnityEngine;
using VoiceChat.Networking;

namespace AudioProjectMER;

internal sealed class SpatialAudioSendEngine(AudioPlayer source) : SendEngine
{
    // AudioPlayer may send several packets per Update. Share one snapshot across all speakers.
    private static readonly List<(Player Player, Vector3? Camera)> Listeners = new();
    private static int _frame = -1;

    internal static void Configure(AudioPlayer player)
    {
        if (player.IsSpatial && ProjectMER.ProjectMER.Singleton?.Config?.SpatialAudioCullMargin >= 0)
        {
            if (ReferenceEquals(player.SendEngine, DefaultEngine))
                player.SendEngine = new SpatialAudioSendEngine(player);
        }
        else if (player.SendEngine is SpatialAudioSendEngine)
        {
            player.SendEngine = DefaultEngine;
        }
    }

    internal static void ClearListeners()
    {
        Listeners.Clear();
        _frame = -1;
    }

    public override void Broadcast(AudioMessage message)
    {
        float margin = ProjectMER.ProjectMER.Singleton?.Config?.SpatialAudioCullMargin ?? -1f;
        float range = source.MaxDistance;
        float radius = range + margin;
        bool validRange = margin >= 0 && range > 0 && range >= source.MinDistance && radius < float.PositiveInfinity;
        if (!source.IsSpatial || !validRange || source.TryGetComponent<SpeakerPersonalization>(out _))
        {
            base.Broadcast(message);
            return;
        }

        if (_frame != Time.frameCount)
        {
            Listeners.Clear();
            foreach (var player in Player.ReadyList)
                Listeners.Add((player, ListenerPosition(player)));
            _frame = Time.frameCount;
        }

        Vector3 origin = source.transform.position;
        float radiusSquared = radius * radius;
        foreach (var (player, camera) in Listeners)
        {
            if (player.IsDestroyed)
                continue;
            float distanceSquared = camera.HasValue ? (camera.Value - origin).sqrMagnitude : 0f;
            if (distanceSquared > radiusSquared && distanceSquared < float.PositiveInfinity)
                continue;
            base.Broadcast(player, message);
        }
    }

    private static Vector3? ListenerPosition(Player player)
    {
        // Spectators and remote cameras may hear from a point unrelated to their body.
        if (player.RoleBase is not HumanRole role || role.RoleTypeId == RoleTypeId.CustomRole ||
            role.Team is not (Team.ClassD or Team.Scientists or Team.ChaosInsurgency or Team.FoundationForces) ||
            player.IsOverwatchEnabled || !role.FpcModule || !player.Camera)
            return null;

        Vector3 camera = player.Camera.position;
        return (camera - role.FpcModule.Position).sqrMagnitude <= 16f ? camera : null;
    }
}
