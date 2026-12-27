using System.Globalization;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;

namespace ProjectMER.Features.Elevators;

internal sealed class LiftOptions
{
    internal readonly string Mode, Id;
    internal readonly ElevatorGroup Group;
    internal readonly bool Enabled, Locked, Queue, AutoOpen, AutoClose, All;
    internal readonly int Initial;
    internal readonly float Cooldown, Hold, OpenDelay, CloseDelay;
    internal readonly DoorPermissionFlags[] Permissions;
    internal readonly UnityEngine.Vector3[]? ButtonCenters;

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
        if (Get("CabinPrefab","")=="DiagonalCargoElevator_GateB")
        {
            float Axis(string key, float fallback)
            {
                if (!data.ContainsKey(key)) return fallback;
                if (!float.TryParse(Get(key,""),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) ||
                    !float.IsFinite(value)) throw new InvalidDataException("Invalid lift coordinate: "+key);
                return value;
            }
            // Studio 15 exports offsets from the old (0, 1.24755, .5) anchor.
            UnityEngine.Vector3 Center(string key,float z) => new(Axis(key+"X",.00023f),
                1.24755f+Axis(key+"Y",-.227158f),.5f+Axis(key+"Z",z));
            ButtonCenters = new[]{Center("LowerButton",-9.3011f),Center("UpperButton",.44305658f)};
        }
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
