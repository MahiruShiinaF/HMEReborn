using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using ProjectMER.Features.Elevators;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;

namespace ProjectMER.API.Elevators;

public enum ElevatorState { Idle, WaitingToClose, Closing, Preparing, MovingUp, MovingDown, Opening, Locked, Disabled, Released }
public enum ElevatorInput { Plugin, Cabin, Lower, Upper, Automatic }

public sealed class ElevatorEvent
{
    internal ElevatorEvent(Elevator lift,int target,ElevatorInput input,Player? player)
        => (Elevator,Floor,Input,Player)=(lift,target,input,player);
    public Elevator Elevator { get; }
    public int Floor { get; }
    public ElevatorInput Input { get; }
    public Player? Player { get; }
    public bool IsAllowed { get; set; } = true;
}

public static class ElevatorEvents
{
    public static event Action<ElevatorEvent>? Calling, Departing, Arriving, Arrived,
        OpeningDoors, ClosingDoors, Locking, Unlocking;
    internal enum Kind { Call, Depart, Approach, Stop, Open, Close, Lock, Unlock }
    internal static bool Send(Kind kind,ElevatorEvent args)
    {
        var handlers=kind switch {
            Kind.Call=>Calling, Kind.Depart=>Departing, Kind.Approach=>Arriving, Kind.Stop=>Arrived,
            Kind.Open=>OpeningDoors, Kind.Close=>ClosingDoors, Kind.Lock=>Locking, _=>Unlocking };
        if (handlers==null) return true;
        foreach(Action<ElevatorEvent> handler in handlers.GetInvocationList())
        {
            try { handler(args); }
            catch(Exception e) { Logger.Warn($"[Elevator] {kind}: {e}"); args.IsAllowed=false; }
            if (!args.IsAllowed) return false;
        }
        return true;
    }
}

// All operations run on the Unity server thread. Floor indices are 0 and 1.
public sealed partial class Elevator
{
    private static readonly Dictionary<string,Elevator> Registry=new(StringComparer.OrdinalIgnoreCase);
    public static Elevator? Get(string id)=>Registry.TryGetValue(id,out var lift)?lift:null;
    public static IReadOnlyList<Elevator> List=>Registry.Values.ToArray();
    private readonly NativeLiftRuntime runtime;
    private readonly LiftOptions options;
    private readonly ElevatorChamber car;
    private readonly ElevatorDoor[] doors;
    private readonly bool[] ownedLocks=new bool[2];
    private bool enabled,locked,released,notifying;
    public string Id { get; }
    public string Mode=>options.Mode;
    public ElevatorGroup Group=>car.AssignedGroup;
    public bool IsValid=>!released && car && doors[0] && doors[1];
    public bool IsMoving=>IsValid && car.CurSequence is ElevatorChamber.ElevatorSequence.MovingAway or ElevatorChamber.ElevatorSequence.Arriving;
    public bool IsGoingUp=>IsMoving && car.GoingUp;
    public bool IsGoingDown=>IsMoving && !car.GoingUp;
    public bool IsOpen=>IsValid && car.IsReady && car.DestinationDoor && car.DestinationDoor.TargetState && car.DestinationDoor.IsConsideredOpen();
    // Gate A's closed pose reports ~0.112 and its open pose ~0.85.
    private static bool Shut(ElevatorDoor d)=>!d.TargetState && !d.IsConsideredOpen() && d.GetExactState()<=.16f;
    public bool IsClosed=>IsValid && Shut(doors[0]) && Shut(doors[1]) && runtime.InnerDoorClosed;
    public int CurrentFloor=>!IsValid?-1:car.IsReady?car.DestinationLevel:car.PreviousLevel;
    public int TargetFloor=>!IsValid?-1:pending??car.DestinationLevel;
    public int? QueuedFloor=>queued;
    public bool IsLocked=>IsValid && (locked || car.ActiveLocksAnyDoors!=0);
    public bool IsEnabled
    {
        get=>IsValid && enabled;
        set { if(IsValid&&!notifying && value!=enabled){enabled=value; ApplyLocks();} }
    }
    public float Speed
    {
        get=>runtime.Speed;
        set {
            if(!IsValid || !car.IsReady || pending.HasValue || notifying)throw new InvalidOperationException("电梯未停稳");
            runtime.Speed=value;
        }
    }
    public IReadOnlyList<Player> Passengers=>!IsValid?Array.Empty<Player>():
        Player.List.Where(p=>p.IsAlive && car.WorldspaceBounds.Contains(p.Position)).ToArray();
    public ElevatorState State=>!IsValid?ElevatorState.Released:IsGoingUp?ElevatorState.MovingUp:
        IsGoingDown?ElevatorState.MovingDown:!enabled?ElevatorState.Disabled:IsLocked?ElevatorState.Locked:
        closing?ElevatorState.Closing:pending.HasValue?ElevatorState.WaitingToClose:
        car.CurSequence switch {
            ElevatorChamber.ElevatorSequence.Ready=>ElevatorState.Idle,
            ElevatorChamber.ElevatorSequence.DoorOpening=>ElevatorState.Opening,
            ElevatorChamber.ElevatorSequence.DoorClosing=>ElevatorState.Closing,
            _=>ElevatorState.Preparing };
    internal Elevator(NativeLiftRuntime owner,ElevatorChamber chamber,ElevatorDoor[] stops,LiftOptions settings)
    {
        runtime=owner; car=chamber; doors=stops; options=settings;
        Id=settings.Id.Length==0?"lift-"+chamber.AssignedGroup:settings.Id;
        if(Registry.ContainsKey(Id)) throw new InvalidDataException("重复电梯 ID: "+Id);
        enabled=settings.Enabled; locked=settings.Locked;
        Registry.Add(Id,this);
    }
    internal void Release()
    {
        released=true; Registry.Remove(Id);
        for(int i=0;i<2;i++) if(ownedLocks[i] && doors[i])
            doors[i].NetworkActiveLocks=(ushort)(doors[i].ActiveLocks & ~(int)DoorLockReason.SpecialDoorFeature);
    }
    private bool Emit(ElevatorEvents.Kind kind,int floor,ElevatorInput input=ElevatorInput.Automatic,Player? player=null)
    {
        if(notifying)return false;
        notifying=true;
        try {return ElevatorEvents.Send(kind,new ElevatorEvent(this,floor,input,player)) && IsValid;}
        finally{notifying=false;}
    }
    private void ApplyLocks()
    {
        bool block=locked||!enabled;
        if(block) Cancel();
        const ushort mask=(ushort)DoorLockReason.SpecialDoorFeature;
        for(int i=0;i<2;i++)
        {
            var d=doors[i];
            if(block && (d.ActiveLocks&mask)==0){ownedLocks[i]=true;d.NetworkActiveLocks=(ushort)(d.ActiveLocks|mask);}
            else if(!block && ownedLocks[i]){ownedLocks[i]=false;d.NetworkActiveLocks=(ushort)(d.ActiveLocks&~mask);}
        }
    }
    private bool SetLock(bool value)
    {
        if(!IsValid || notifying || locked==value || !Emit(value?ElevatorEvents.Kind.Lock:ElevatorEvents.Kind.Unlock,TargetFloor,ElevatorInput.Plugin))return false;
        locked=value; ApplyLocks(); return true;
    }
    public bool Lock()=>SetLock(true);
    public bool Unlock()=>SetLock(false);
    public bool Call(int floor)=>Request(floor,ElevatorInput.Plugin,null);
    public bool GoTo(int floor)=>Call(floor);
    public bool OpenDoors()=>Manual(true);
    public bool CloseDoors()=>Manual(false);
}
