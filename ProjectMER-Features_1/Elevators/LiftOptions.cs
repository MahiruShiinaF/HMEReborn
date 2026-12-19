using System.Globalization;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;

namespace ProjectMER.Features.Elevators;

internal sealed class LiftOptions
{
    internal readonly string Mode, Id;
    internal readonly ElevatorGroup Group;
    internal readonly bool Enabled, Locked, Queue, AntiCrush, AutoOpen, AutoClose, All;
    internal readonly int Initial;
    internal readonly float Cooldown, Hold, OpenDelay, CloseDelay;
    internal readonly DoorPermissionFlags[] Permissions;

    internal LiftOptions(Dictionary<string,object> data)
    {
        string Get(string key,string fallback) => data.TryGetValue(key,out var v)
            ? Convert.ToString(v,CultureInfo.InvariantCulture)?.Trim() ?? "" : fallback;
        bool Flag(string key,bool fallback=false) => bool.Parse(Get(key,fallback.ToString()));
        int Integer(string key,int fallback,int min,int max)
        {
            if (!int.TryParse(Get(key,fallback.ToString()),out var n) || n<min || n>max)
                throw new InvalidDataException("Invalid lift option: "+key);
            return n;
        }
        float Seconds(string key,string fallback,float min=0)
        {
            if (!float.TryParse(Get(key,fallback),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)
                || !float.IsFinite(v) || v<min || v>300) throw new InvalidDataException("Invalid lift time: "+key);
            return v;
        }
        Mode=Get("ElevatorMode","Independent");
        if (Mode is not ("Independent" or "ReplaceNative" or "ReuseFreeGroup"))
            throw new InvalidDataException("未知电梯模式 "+Mode);
        string group=Get("NativeGroup",Get("Group",""));
        if (Mode!="Independent" && (!Enum.TryParse(group,true,out Group) ||
            !Enum.IsDefined(typeof(ElevatorGroup),Group) || !Group.ToString().Equals(group,StringComparison.OrdinalIgnoreCase)
            || Group.ToString()=="Scp914" || Group.ToString().StartsWith("SzMiniwave",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("不可用的原版电梯组 "+group);
        Id=Get("ElevatorId","");
        Enabled=Flag("IsEnabled",true);
        Locked=Flag("IsLocked");
        Queue=Flag("AllowQueue");
        AntiCrush=Flag("AntiCrush",true);
        AutoOpen=Flag("AutoOpen",true);
        AutoClose=Flag("AutoClose");
        Initial=Integer("InitialFloor",-1,-1,1);
        Cooldown=Seconds("ButtonCooldown","0.35");
        Hold=Seconds("StayOpenTime","5",.2f);
        OpenDelay=Seconds("OpenDelay","0");
        CloseDelay=Seconds("CloseDelay","0");
        All=Flag("RequireAll");
        int shared=Integer("RequiredPermissions",0,0,2047);
        Permissions=new[]{"LowerFloorPermissions","UpperFloorPermissions","CabinPermissions"}
            .Select(k=>(DoorPermissionFlags)(shared|Integer(k,0,0,2047))).ToArray();
    }
}
