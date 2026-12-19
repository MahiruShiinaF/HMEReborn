using System.Collections.Generic;
using ProjectMER.Events.Arguments;
using ProjectMER.Features.Actions;
using ProjectMER.Features.Extensions;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using UnityEngine;

namespace AudioProjectMER;

public static class ActionHandler
{
    public static Dictionary<Transform, AudioHandler> AudioHandlers = new();
    
    // A block can receive actions before the entire schematic finishes spawning.
    private static AudioHandler? GetOrCreate(SchematicObject schematic, int id)
    {
        if (!schematic.ObjectFromId.TryGetValue(id, out var target) || target == null)
            return null;
        if (AudioHandlers.TryGetValue(target, out var existing) && existing != null)
            return existing;
        if (!schematic.AudioPlayerSettingsByObjectId.TryGetValue(id, out var settings))
            return null;

        var handler = target.gameObject.AddComponent<AudioHandler>();
        handler.Settings = settings;
        AudioHandlers[target] = handler;
        return handler;
    }

    public static void OnAudioAction(SchematicObject schematicObject, ActionGame actionGame)
    {
        try
        {
            var handler = GetOrCreate(schematicObject, actionGame.TargetId);
            if (handler != null)
                Apply(handler, actionGame);
        }
        catch (System.Exception ex)
        {
            Logger.Error($"Audio action '{actionGame.Param}' failed on block {actionGame.TargetId}: {ex.Message}");
        }
    }

    private static void Apply(AudioHandler audioHandler, ActionGame actionGame)
    {
        switch (actionGame.Param)
        {
            case nameof(AudioPlayerSettings.FileName):
                audioHandler.SetFileName(actionGame.Value);
                break;
            case nameof(AudioPlayerSettings.IsShortClip):
                audioHandler.SetIsShortClip(actionGame.Value.ParseBool());
                break;
            case nameof(AudioPlayerSettings.PlayOnSpawn):
                audioHandler.SetPlayOnSpawn(actionGame.Value.ParseBool());
                break;
            case nameof(AudioPlayerSettings.Loop):
                audioHandler.SetLoop(actionGame.Value.ParseBool());
                break;
            case nameof(AudioPlayerSettings.IsSpatial):
                audioHandler.SetIsSpatial(actionGame.Value.ParseBool());
                break;
            case nameof(AudioPlayerSettings.Volume):
                audioHandler.SetVolume(actionGame.Value.ParseFloat());
                break;
            case nameof(AudioPlayerSettings.MinDistance):
                audioHandler.SetMinDistance(actionGame.Value.ParseFloat());
                break;
            case nameof(AudioPlayerSettings.MaxDistance):
                audioHandler.SetMaxDistance(actionGame.Value.ParseFloat());
                break;
            case nameof(AudioPlayerSettings.Pause):
                audioHandler.SetPause(actionGame.Value.ParseBool());
                break;
            case nameof(AudioPlayerSettings.Speed):
                audioHandler.SetSpeed(actionGame.Value.ParseFloat());
                break;
            case "Play":
                audioHandler.Play();
                break;
        }
    }

    public static void OnSchematicSpawned(SchematicSpawnedEventArgs ev)
    {
        foreach (int id in ev.Schematic.AudioPlayerSettingsByObjectId.Keys)
        {
            try
            {
                GetOrCreate(ev.Schematic, id)?.OnSpawn();
            }
            catch (System.Exception ex)
            {
                Logger.Error($"Audio initialization failed on block {id}: {ex.Message}");
            }
        }
    }
}
