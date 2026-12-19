using PlayerRoles.PlayableScps.Scp079.Cameras;
using UnityEngine;
using Camera = LabApi.Features.Wrappers.Camera;

namespace ProjectMER.Features.Objects;

public sealed class CameraTransferObject : MonoBehaviour
{
    private static readonly Dictionary<ushort, (CameraTransferObject Owner, ushort Target)> CameraTransfers = new();
    public Camera CameraObject { get; private set; }
    public Camera TargetCamera { get; private set; }
    
    private ushort _initCameraId;
    
    public void Init(Scp079Camera initCamera, Scp079Camera targetCamera)
    {
        CameraObject = Camera.Get(initCamera);
        TargetCamera = Camera.Get(targetCamera);

        RemoveMapping();
        _initCameraId = initCamera.SyncId;
        CameraTransfers[initCamera.SyncId] = (this, targetCamera.SyncId);
    }

    public void OnDestroy() => RemoveMapping();

    private void RemoveMapping()
    {
        if (CameraTransfers.TryGetValue(_initCameraId, out var mapping) && ReferenceEquals(mapping.Owner, this))
            CameraTransfers.Remove(_initCameraId);
    }

    public static ushort GetCameraByTransfer(ushort syncIdTransfer)
    {
        return CameraTransfers.TryGetValue(syncIdTransfer, out var mapping) ? mapping.Target : syncIdTransfer;
    }
}