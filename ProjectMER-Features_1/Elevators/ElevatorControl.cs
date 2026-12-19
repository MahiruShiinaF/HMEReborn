using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using UnityEngine;
using Player = LabApi.Features.Wrappers.Player;
using Phase = Interactables.Interobjects.ElevatorChamber.ElevatorSequence;
using Kind = ProjectMER.API.Elevators.ElevatorEvents.Kind;

namespace ProjectMER.API.Elevators;

public sealed partial class Elevator
{
    private int? pending, queued;
    private bool initialized, closing, dispatched, waitingForOpen;
    private float due, timeout, lastPress=float.NegativeInfinity;
    private float openAt=float.PositiveInfinity, closeAt=float.PositiveInfinity;
    private Phase lastPhase;
    private ElevatorInput origin;
    private Player? caller;
    internal bool AcceptQueue=>options.Queue && !car.IsReady && IsEnabled && !IsLocked;

    internal bool Press(ElevatorDoor? landing,Player user)
    {
        if(!IsValid || !user.IsAlive || Time.time-lastPress<options.Cooldown)return false;
        int slot=landing==null?2:landing==doors[0]?0:landing==doors[1]?1:-1;
        if(slot<0 || (slot==2 && !car.IsReady))return false;
        var requester=landing??car.DestinationDoor;
        if(!requester)return false;
        var policy=new DoorPermissionsPolicy(options.Permissions[slot],options.All);
        bool permitted=policy.CheckPermissions(user.ReferenceHub,requester,out var callback);
        var input=slot==2?ElevatorInput.Cabin:slot==0?ElevatorInput.Lower:ElevatorInput.Upper;
        bool accepted=permitted && Request(slot==2?1-car.DestinationLevel:slot,input,user);
        if(accepted)lastPress=Time.time;
        callback?.Invoke(requester,accepted);
        return accepted;
    }

    private bool Available=>initialized && !notifying && IsEnabled && !IsLocked && car.LevelCount==2;
    private bool Request(int floor,ElevatorInput input,Player? player)
    {
        if(!Available || floor is <0 or >1 || pending.HasValue || dispatched)return false;
        if(!car.IsReadyForUserInput)
        {
            if(!AcceptQueue || queued.HasValue || floor==car.DestinationLevel ||
                !Emit(Kind.Call,floor,input,player))return false;
            queued=floor; origin=input; caller=player;
            return true;
        }
        if(queued.HasValue || !Emit(Kind.Call,floor,input,player))return false;
        if(floor==car.DestinationLevel)return Manual(true,input,player);
        return Begin(floor,input,player);
    }

    private bool Begin(int floor,ElevatorInput input,Player? player)
    {
        pending=floor; origin=input; caller=player;
        waitingForOpen=false;
        openAt=closeAt=float.PositiveInfinity;
        due=Time.time+options.CloseDelay;
        if(options.CloseDelay>0)return true;
        if(StartClosing())return true;
        Cancel(); return false;
    }

    private bool Obstructed()
    {
        if(!options.AntiCrush)return false;
        var door=car.DestinationDoor.transform;
        foreach(var p in Player.List)
        {
            if(!p.IsAlive)continue;
            var pos=door.InverseTransformPoint(p.Position);
            if(Mathf.Abs(pos.z)<.62f && Mathf.Abs(pos.x)<1.35f && pos.y>-.3f && pos.y<2.8f)return true;
        }
        return false;
    }

    private bool StartClosing()
    {
        if(Obstructed() || !Emit(Kind.Close,car.DestinationLevel,origin,caller))return false;
        car.DestinationDoor.NetworkTargetState=false;
        closing=true; due=Time.time+.2f; timeout=Time.time+5;
        return true;
    }

    private bool Manual(bool open,ElevatorInput input=ElevatorInput.Plugin,Player? player=null)
    {
        if(!Available || !car.IsReadyForUserInput || dispatched)return false;
        if(!open && (pending.HasValue || closing))return false;
        if(open && !Emit(Kind.Open,car.DestinationLevel,input,player))return false;
        Cancel();
        if(open)
        {
            car.DestinationDoor.NetworkTargetState=true;
            ScheduleClose();
            return true;
        }
        origin=input;caller=player;
        if(StartClosing())return true;
        caller=null; ScheduleClose();return false;
    }

    private void ScheduleClose()
    {
        waitingForOpen=options.AutoClose && !IsOpen;
        closeAt=options.AutoClose && !waitingForOpen ? Time.time+options.Hold : float.PositiveInfinity;
    }
    private void Cancel()
    {
        if(closing && !dispatched && car.IsReady && car.DestinationDoor)
            car.DestinationDoor.NetworkTargetState=true;
        closing=dispatched=false; pending=queued=null;caller=null;
        waitingForOpen=false;
        openAt=closeAt=float.PositiveInfinity;
    }
    private void ArrivalDoors()
    {
        var d=car.DestinationDoor;
        if(!d)return;
        if(!options.AutoOpen || options.OpenDelay>0)
        {
            d.NetworkTargetState=false;
            if(options.AutoOpen)openAt=Time.time+options.OpenDelay;
        }
        else if(!Emit(Kind.Open,car.DestinationLevel))d.NetworkTargetState=false;
        else d.NetworkTargetState=true;
    }

    internal void Tick()
    {
        if(!IsValid)return;
        float now=Time.time;
        var phase=car.CurSequence;
        if(!initialized)
        {
            if(!car.IsReady || !car.DestinationDoor)return;
            initialized=true;lastPhase=phase;
            ApplyLocks();
            if(options.Initial>=0 && options.Initial!=car.DestinationLevel)
            {
                car.ServerSetDestination(options.Initial,false);
                return;
            }
            ArrivalDoors();
            if(car.DestinationDoor.TargetState)ScheduleClose();
        }
        if(phase!=lastPhase)
        {
            lastPhase=phase;
            if(!car.IsReady)
            {
                closing=dispatched=false;pending=null;
                if(!queued.HasValue)caller=null;
                closeAt=float.PositiveInfinity;
            }
            if(phase==Phase.Arriving)Emit(Kind.Approach,car.DestinationLevel);
            if(phase==Phase.DoorOpening)ArrivalDoors();
            if(car.IsReady)
            {
                Emit(Kind.Stop,car.DestinationLevel);
                if(car.DestinationDoor.TargetState)ScheduleClose();
                due=now+options.Hold;
            }
        }
        if(!Available)
        {
            if(pending.HasValue || queued.HasValue || closing)Cancel();
            return;
        }
        if(now>=openAt)
        {
            openAt=float.PositiveInfinity;
            if(Emit(Kind.Open,car.DestinationLevel))
            {
                car.DestinationDoor.NetworkTargetState=true;
                ScheduleClose();
            }
        }
        if(!car.IsReadyForUserInput)return;
        if(waitingForOpen && IsOpen)ScheduleClose();
        if(queued.HasValue && now>=due && !float.IsFinite(openAt) && !waitingForOpen)
        {
            int next=queued.Value; queued=null;
            if(next!=car.DestinationLevel)Begin(next,origin,caller);
            else caller=null;
            return;
        }
        if(dispatched){ if(now>timeout)Cancel(); return; }
        if(closing)
        {
            if(now>timeout || car.DestinationDoor.TargetState || Obstructed())
            {
                Cancel(); ScheduleClose();return;
            }
            if(now<due || !Shut(car.DestinationDoor) || !runtime.InnerDoorClosed)return;
            if(pending.HasValue)
            {
                if(!Emit(Kind.Depart,pending.Value,origin,caller)){Cancel();return;}
                dispatched=true;timeout=now+1;
                car.ServerSetDestination(pending.Value,false);
            }
            else if(Shut(car.DestinationDoor))
            {
                closing=false;caller=null;
            }
            return;
        }
        if(pending.HasValue)
        {
            if(now>=due && !StartClosing()){Cancel();ScheduleClose();}
        }
        else if(now>=closeAt && !queued.HasValue)
        {
            if(!Manual(false,ElevatorInput.Automatic))ScheduleClose();
        }
    }
}
