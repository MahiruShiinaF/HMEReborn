using System.Reflection;
using Interactables;
using Interactables.Interobjects;
using Mirror;
using UnityEngine;
using Player=LabApi.Features.Wrappers.Player;

namespace ProjectMER.Features.Elevators;

internal sealed partial class NativeLiftRuntime
{
    private readonly LiftOptions _settings;
    private Action? _restore;
    internal API.Elevators.Elevator Control { get; private set; }=null!;
    private float _duration, _speed;
    internal float Speed
    {
        get=>_speed;
        set
        {
            if(!float.IsFinite(value) || value is <.25f or >2f)throw new ArgumentOutOfRangeException(nameof(value));
            TravelTime!.SetValue(_cabin,_duration/value);
            _speed=value;
            if (_smoothVerticalRide) ConfigureVerticalRide();
        }
    }
    private static FieldInfo ChamberField(string name)=>typeof(ElevatorChamber).GetField(name,
        BindingFlags.NonPublic|BindingFlags.Instance)??throw new MissingFieldException(name);

    private static void RefreshPose(NetworkBehaviour part)
    {
        if(!NetworkServer.active || !part || part.netId==0)return;
        var pose=Pose(part.netIdentity);
        foreach(var conn in part.netIdentity.observers.Values)
            if(conn.isReady)conn.Send(pose,Channels.Reliable);
    }

    // Existing clients keep the original collider id. Clients joining after a
    // relocation compute it from the new panel height (SL 15 GetHashFromHeight).
    private readonly List<(ElevatorDoor Door, byte Id, ElevatorPanel Panel)> _landingAliases = new();
    private void RegisterLandingHeight(ElevatorDoor door)
    {
        var panel = door.GetComponentInChildren<ElevatorPanel>();
        if (!panel || panel.Target != door || !InteractableCollider.AllInstances.TryGetValue(door, out var entries))
            throw new InvalidOperationException("原梯外呼面板尚未注册。");
        byte id = unchecked((byte)(Mathf.RoundToInt(Mathf.Abs(panel.transform.position.y + 200f) * .3f) + 1));
        if (id == panel.ColliderId) return;
        if (entries.ContainsKey(id)) throw new InvalidOperationException("原梯外呼面板编号冲突。");
        entries.Add(id, panel);
        _landingAliases.Add((door, id, panel));
    }

    private void Borrow(NetworkIdentity model,NetworkIdentity door,Vector3 low,Vector3 high,Quaternion a,Quaternion b)
    {
        if(!ElevatorChamber.TryGetChamber(_group,out var car) || !car || !car.IsReadyForUserInput ||
            car.LevelCount!=2 || !car.TryGetDoorAtLevel(0,out var first) || !car.TryGetDoorAtLevel(1,out var second) ||
            !first || !second || car.GetType()!=model.GetComponent<ElevatorChamber>().GetType() ||
            !car.name.StartsWith(model.name,StringComparison.Ordinal) ||
            first.GetType()!=door.GetComponent<ElevatorDoor>().GetType() || second.GetType()!=first.GetType() ||
            !first.name.StartsWith(_group==ElevatorGroup.GateB?"Cargo Elevator Door":door.name,StringComparison.Ordinal) || !second.name.StartsWith(_group==ElevatorGroup.GateB?"Cargo Elevator Door":door.name,StringComparison.Ordinal) ||
            car.ActiveLocksAnyDoors!=0 || Player.List.Any(p=>p.IsAlive && car.WorldspaceBounds.Contains(p.Position)))
            throw new InvalidOperationException($"原梯 {_group} 不存在、型号不符、忙碌、锁定或有人乘坐。实际型号 {car?.name}");
        var parts=new NetworkBehaviour[]{first,second,car};
        if(parts.Any(x=>x.netId==0 || !NetworkServer.spawned.TryGetValue(x.netId,out var id) || id!=x.netIdentity))
            throw new InvalidOperationException("原梯尚未完成网络注册。");
        var saved=parts.Select(p=>(part:p,pos:p.transform.position,rot:p.transform.rotation)).ToArray();
        var savedTravel = new[]{
            (door:first, top:(Vector3)Top!.GetValue(first), bottom:(Vector3)Bottom!.GetValue(first)),
            (door:second, top:(Vector3)Top!.GetValue(second), bottom:(Vector3)Bottom!.GetValue(second))};
        var timer=(float)TravelTime!.GetValue(car);
        var auto=car.GetComponent<ElevatorAutoReturn>();
        bool active=auto && auto.enabled;
        var bounds=ChamberField("_cachedBoundsUpToDate");
        var path=ChamberField("_pathCacheToken");
        int initial=car.DestinationLevel;
        bool open=car.DestinationDoor.TargetState;
        _restore=()=>
        {
            foreach (var (d, id, panel) in _landingAliases)
                if (InteractableCollider.AllInstances.TryGetValue(d, out var entries) &&
                    entries.TryGetValue(id, out var value) && ReferenceEquals(value, panel))
                    entries.Remove(id);
            _landingAliases.Clear();
            foreach(var item in saved)if(item.part)item.part.transform.SetPositionAndRotation(item.pos,item.rot);
            foreach(var item in savedTravel) if(item.door)
            {
                Top!.SetValue(item.door,item.top);
                Bottom!.SetValue(item.door,item.bottom);
            }
            if(car)
            {
                TravelTime.SetValue(car,timer);
                bounds.SetValue(car,false);
                path.SetValue(car,null);
                if(auto)auto.enabled=active;
                if(first && second && car.IsReady)
                {
                    var stop=car.DestinationDoor;
                    car.transform.SetPositionAndRotation(stop.TargetPosition,stop.transform.rotation);
                    first.NetworkTargetState=stop==first && (initial!=car.DestinationLevel||open);
                    second.NetworkTargetState=stop==second && (initial!=car.DestinationLevel||open);
                }
            }
            Physics.SyncTransforms();
            foreach(var item in saved)RefreshPose(item.part);
        };
        _doors[0]=first; _doors[1]=second; _cabin=car;
        first.transform.SetPositionAndRotation(low,a);
        second.transform.SetPositionAndRotation(high,b);
        // Borrowed native doors retain cached local endpoints from the map.
        // Rebuild both segments for the replacement landing pair so they meet
        // at the same midpoint as an independently spawned lift.
        var borrowedTravel = second.TargetPosition - first.TargetPosition;
        FitTravel(first, Quaternion.Inverse(a) * borrowedTravel, true);
        FitTravel(second, Quaternion.Inverse(b) * borrowedTravel, true);
        PositionGateBPanel(first,0,first.TargetPosition);
        PositionGateBPanel(second,1,second.TargetPosition);
        car.transform.SetPositionAndRotation(car.DestinationDoor.TargetPosition,car.DestinationDoor.transform.rotation);
        bounds.SetValue(car,false);
        path.SetValue(car,null);
        Physics.SyncTransforms();
        RegisterLandingHeight(first);
        RegisterLandingHeight(second);
        foreach(var part in parts)RefreshPose(part);
    }
}
