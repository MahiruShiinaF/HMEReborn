using System;
using System.IO;
using AudioProjectMER.Factories;
using LabApi.Features.Console;
using ProjectMER.Events.Handlers;
using ProjectMER.Features.Objects;
using SecretLabNAudio.Core.FileReading;

namespace AudioProjectMER;

internal static class AudioModule
{
    public static string ShortClipsPath { get; private set; } = string.Empty;
    public static string ClipsPath { get; private set; } = string.Empty;
    
    // Only own the absolute-path entries we populate; other plugins also use this cache.
    private static readonly HashSet<string> Loaded = new(StringComparer.OrdinalIgnoreCase);
    internal static ClipName CacheKey(string path) => new(path, false);

    internal static bool LoadShortClip(string path)
    {
        var clip = ShortClipCache.AddFromFile(path, path);
        if (clip == null) return false;
        Loaded.Add(path);
        return clip.Length > 0;
    }

    internal static (int Loaded, int Failed) ReloadShortClips()
    {
        int count = 0, failed = 0;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(ShortClipsPath));
        while (pending.Count != 0)
        {
            var dir = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(dir))
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                if (!AudioHandler.SupportedAudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    continue;
                files.Add(path);
                try
                {
                    if (LoadShortClip(path)) { count++; continue; }
                }
                catch (Exception ex) { Logger.Warn($"Failed to reload {path}: {ex.Message}"); }
                failed++;
            }
        }
        foreach (var stale in Loaded.Except(files, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            ShortClipCache.Remove(CacheKey(stale), out _);
            Loaded.Remove(stale);
        }
        return (count, failed);
    }

    public static void Enable()
    {
        string audioPath = ProjectMER.ProjectMER.Singleton.Config!.AudioPath;
        ShortClipsPath = Path.Combine(audioPath, "ShortClips");
        ClipsPath = Path.Combine(audioPath, "Clips");
        
        if (!Directory.Exists(audioPath))
        {
            Logger.Warn("Audio directory does not exist. Creating...");
            Directory.CreateDirectory(audioPath);
        }

        if (!Directory.Exists(ShortClipsPath))
        {
            Logger.Warn("ShortClips directory does not exist. Creating...");
            Directory.CreateDirectory(ShortClipsPath);
        }

        if (!Directory.Exists(ClipsPath))
        {
            Logger.Warn("Clips directory does not exist. Creating...");
            Directory.CreateDirectory(ClipsPath);
        }
        
        NLayerSupport.RegisterFactory();
        NVorbisSupport.RegisterFactory();
        StaticUnityMethods.OnLateUpdate += SpatialAudioSendEngine.ClearListeners;
        ActionEventHostObject.OnAudioAction += ActionHandler.OnAudioAction;
        Schematic.SchematicSpawned += ActionHandler.OnSchematicSpawned;
    }

    public static void Disable()
    {
        foreach (var path in Loaded) ShortClipCache.Remove(CacheKey(path), out _);
        Loaded.Clear();
        StaticUnityMethods.OnLateUpdate -= SpatialAudioSendEngine.ClearListeners;
        SpatialAudioSendEngine.ClearListeners();
        ActionEventHostObject.OnAudioAction -= ActionHandler.OnAudioAction;
        Schematic.SchematicSpawned -= ActionHandler.OnSchematicSpawned;
    }
}
