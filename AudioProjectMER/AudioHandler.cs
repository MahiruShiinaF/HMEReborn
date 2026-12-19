using System;
using System.IO;
using ProjectMER.Features.Serializable;
using SecretLabNAudio.Core;
using SecretLabNAudio.Core.Extensions;
using SecretLabNAudio.Core.Extensions.Processors;
using SecretLabNAudio.Core.FileReading;
using SecretLabNAudio.Core.Pools;
using SecretLabNAudio.Core.Processors;
using SecretLabNAudio.Core.Providers;
using UnityEngine;

namespace AudioProjectMER;

public class AudioHandler : MonoBehaviour
{
    public AudioPlayerSettings Settings = null!;
    public AudioPlayer? AudioPlayer;
    public SpeedChangingSampleProvider? SpeedChangingSampleProvider;
    internal static readonly string[] SupportedAudioExtensions = { ".aiff", ".mp3", ".wav", ".ogg" };
    private static int _pendingPoolRemovalFrame = -1;
    private bool _temporaryPlayer;
    private bool _spawnHandled;
    private bool _played;
    private bool _autoPlayPending;

    internal void OnSpawn()
    {
        if (_spawnHandled) return;
        _spawnHandled = true;
        if (!Settings.PlayOnSpawn || _played) return;
        _autoPlayPending = Settings.Pause;
        if (!_autoPlayPending) Play();
    }

    private void CreateAudioPlayer()
    {
        var speakerSettings = new SpeakerSettings()
        {
            IsSpatial = Settings.IsSpatial,
            Volume = Settings.Volume,
            MinDistance = Settings.MinDistance,
            MaxDistance = Settings.MaxDistance,
        };
        // Unity can defer destruction of the pool marker until the frame ends.
        // A second rent during that interval could give both handlers the same speaker.
        _temporaryPlayer = _pendingPoolRemovalFrame == Time.frameCount;
        AudioPlayer = _temporaryPlayer
            ? AudioPlayer.Create(speakerSettings, Vector3.zero, transform, false)
            : AudioPlayerPool.Rent(speakerSettings, transform, Vector3.zero, false);
        if (AudioPlayer != null)
        {
            if (!_temporaryPlayer && AudioPlayerPool.IsPooled(AudioPlayer))
                _pendingPoolRemovalFrame = Time.frameCount;
            // LabAPI creates a fresh speaker in world space, but a pooled one in local space.
            // Normalize before Mirror snapshots its parent and pose.
            AudioPlayer.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            Mirror.NetworkServer.Spawn(AudioPlayer.gameObject);
            SpatialAudioSendEngine.Configure(AudioPlayer);
            // Ended can fire before the final partial packet is sent. Wait for an empty read.
            AudioPlayer.NoSamplesRead += ReleasePlayer;
        }
    }

    public void Play() => TryPlay(Settings.FileName);

    public void SetFileName(string fileName) => TryPlay(fileName);

    private void TryPlay(string fileName)
    {
        ProcessorChain? pending = null;
        bool hadPlayer = AudioPlayer != null;
        try
        {
            var root = Settings.IsShortClip ? AudioModule.ShortClipsPath : AudioModule.ClipsPath;
            string? path = ResolveAudioPath(root, fileName);
            if (path == null)
            {
                Logger.Warn($"Missing or unsupported audio file '{fileName}'.");
                return;
            }

            // Prepare independently. The library's UseFileSafe can leave the previous provider in place.
            pending = PrepareSource(path);
            if (pending == null)
            {
                Logger.Warn($"Cannot decode audio file '{fileName}'.");
                return;
            }

            pending.Speed(Settings.Speed);
            var speed = (SpeedChangingSampleProvider)pending.Master;
            if (!hadPlayer) CreateAudioPlayer();
            if (AudioPlayer == null)
                throw new InvalidOperationException("Audio player pool returned no player.");

            AudioPlayer.SampleProvider = pending;
            pending = null; // The player now owns the chain and releases it on replacement or pooling.
            SpeedChangingSampleProvider = speed;
            Settings.FileName = Path.HasExtension(fileName) ? fileName : fileName + Path.GetExtension(path);
            _played = true;
            _autoPlayPending = false;
            SetPause(false);
        }
        catch (Exception ex)
        {
            if (!hadPlayer) ReleasePlayer();
            Logger.Error($"Failed to play audio '{fileName}': {ex.Message}");
        }
        finally
        {
            pending?.Dispose();
        }
    }

    private ProcessorChain? PrepareSource(string path)
    {
        if (Settings.IsShortClip)
        {
            // Use the full path as the key so subdirectories and extensions cannot alias.
            var key = AudioModule.CacheKey(path);
            if (!ShortClipCache.TryGet(key, out var clip))
            {
                if (!AudioModule.LoadShortClip(path) ||
                    !ShortClipCache.TryGet(key, out clip))
                    return null;
            }
            return clip.Length == 0 ? null : clip.WithLoop(Settings.Loop).ToCompatibleChain();
        }

        if (!StreamAudioProcessor.TryCreateFromFile(path, Settings.Loop, out var stream))
            return null;
        try
        {
            // An empty looping stream would repeatedly seek to zero without producing samples.
            if (stream.TotalTime > TimeSpan.Zero) return stream.ToCompatibleChain();
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        stream.Dispose();
        return null;
    }

    private static string? ResolveAudioPath(string basePath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName))
            return null;

        string root = Path.GetFullPath(basePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(root, fileName));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase) || candidate == root)
            return null;

        string extension = Path.GetExtension(candidate);
        foreach (string supported in SupportedAudioExtensions)
        {
            if (extension.Length == 0)
            {
                if (File.Exists(candidate + supported)) return candidate + supported;
            }
            else if (string.Equals(extension, supported, StringComparison.OrdinalIgnoreCase))
                return File.Exists(candidate) ? candidate : null;
        }

        return null;
    }

    public void SetIsShortClip(bool isShortClip)
    {
        Settings.IsShortClip = isShortClip;
    }

    public void SetPlayOnSpawn(bool isPlayOnSpawn)
    {
        Settings.PlayOnSpawn = isPlayOnSpawn;
        if (!isPlayOnSpawn) _autoPlayPending = false;
    }

    public void SetLoop(bool loop)
    {
        Settings.Loop = loop;
        if (AudioPlayer != null)
            AudioPlayer.Loop(loop);
    }

    public void SetIsSpatial(bool isSpatial)
    {
        Settings.IsSpatial = isSpatial;
        if (AudioPlayer != null)
        {
            AudioPlayer.IsSpatial = isSpatial;
            SpatialAudioSendEngine.Configure(AudioPlayer);
        }
    }

    public void SetVolume(float volume)
    {
        Settings.Volume = volume;
        if (AudioPlayer != null)
            AudioPlayer.Volume = volume;
    }

    public void SetMinDistance(float distance)
    {
        Settings.MinDistance = distance;
        if (AudioPlayer != null)
            AudioPlayer.MinDistance = distance;
    }

    public void SetMaxDistance(float distance)
    {
        Settings.MaxDistance = distance;
        if (AudioPlayer != null)
            AudioPlayer.MaxDistance = distance;
    }

    public void SetPause(bool pause)
    {
        Settings.Pause = pause;
        if (AudioPlayer != null)
            AudioPlayer.IsPaused = pause;
        else if (!pause && _autoPlayPending)
            Play();
    }

    public void SetSpeed(float speed)
    {
        Settings.Speed = speed;
        if (SpeedChangingSampleProvider != null)
            SpeedChangingSampleProvider.Speed = speed;
    }

    private void ReleasePlayer()
    {
        var player = AudioPlayer;
        AudioPlayer = null;
        SpeedChangingSampleProvider = null;
        if (player == null) return;
        player.NoSamplesRead -= ReleasePlayer;
        if (_temporaryPlayer || AudioPlayerPool.IsPooled(player))
            player.Destroy();
        else
            AudioPlayerPool.Return(player);
    }

    public void OnDestroy()
    {
        if (ActionHandler.AudioHandlers.TryGetValue(transform, out var owner) && ReferenceEquals(owner, this))
            ActionHandler.AudioHandlers.Remove(transform);
        ReleasePlayer();
    }
}
