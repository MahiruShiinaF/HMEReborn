using LabApi.Features.Wrappers;
using Mirror;
using ProjectMER.Features;
using ProjectMER.Features.Objects;
using ProjectMER.Features.ToolGun;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Performance;
using UnityEngine;

namespace ProjectMER.HSM;

internal sealed partial class ToolGunPanel
{
    private bool _dirty, _restricted;
    private float _refresh;
    private ToolGunScan? _scan;
    private long _ticks;
    private double _tickTime;

    private void StopDetail()
    {
        ResetTarget();
        ClearSpots();
    }

    private void ResetTarget()
    {
        _scan?.Dispose();
        _scan = null;
        _tickTime = 0;
    }

    private void AdvanceScan()
    {
        if (_scan is not { Ready:false } s) return;
        if (!s.Target) { StopDetail(); _dirty = true; return; }
        s.Advance();
        if (s.Ready) { _dirty = true; _refresh = Time.unscaledTime + 12; }
    }

    private void DrawAll(Vector3 position, MapEditorObject? obj, bool allowed, float now)
    {
        if (!allowed)
        {
            if (_restricted) return;
            _restricted = true;
            StopDetail();
            for (int i=5;i<45;i++) Row(i,"","");
            Row(5,"详细数据","需要 mpr.perf 权限");
            return;
        }
        if (_restricted) { _restricted = false; _nextServer = 0; }
        if (now >= _nextServer)
        {
            _nextServer = now + .8f;
            SampleServer();
            Row(20,"全服帧率",_frames);
            Row(21,"托管内存",_memory);
            Row(22,"物件队列",_toys);
            Row(23,"活动模型",$"{SchematicObject.Active.Count} 个  ·  限流 {ModelSchedule.Limited} 类");
            Row(24,"性能记录",ToolGunDisplayContent.PlainLabel(PrefabCosts.Report,18));
            Row(25,"自动优化",$"APO {On(ProjectMER.Singleton.Config!.AutoOptimization)}  ·  {ProjectMER.Singleton.Config.SchematicSpawnFrameBudgetMs:F2} ms / 帧");
            Hotspots(position,now);
        }
        var model = obj ? obj!.GetComponent<SchematicObject>() : null;
        var name = _placement ?? (model ? model!.Name : null);
        var f = ModelSchedule.Forecast(name);
        Row(26,"放置参考",ToolGunDisplayContent.PlainLabel(name,16));
        Row(27,"历史含等待",ModelSchedule.History(name) ?? "暂无样本");
        Row(28,"参考规模",f.Samples > 0 ? $"{f.Samples} 次 · 约 {f.Blocks:F0} 块 · 合并减 {f.Merged:F0}" : "—");
        Row(29,"同名趋势",f.Trend);
        Row(30,"同名实例",name == null ? "—" : SchematicObject.Active.Count(m=>m && m.Name==name).ToString());
        Row(31,"连放三次",f.Samples >= 3 ? $"约 {3*f.Blocks:F0} 块 · 串行 {3*f.Ms:F0} ms" : "需至少 3 次样本");
        Row(32,"延迟风险",f.Samples < 3 ? "样本不足" : f.Ms >= 400 ? "高 · 建议分批" : f.Ms >= 80 ? "中 · 避免连续放置" : "低");
        Row(33,"发送上限",$"{ProjectMER.Singleton.Config.ClientToySendsPerFrame} 条 / 帧");
        Row(34,"附近热点",$"40 m · 结构估算 · 标记 {_spots.Count} 个");

        if (!obj || obj!.Base == null || !ReferenceEquals(_scan?.Target,obj) ||
            (_scan is {Ready:true} && now >= _refresh))
        {
            ResetTarget();
            if (obj && obj!.Base != null) _scan = new ToolGunScan(obj);
        }
        if (_scan is not {Ready:true} s)
        {
            Row(5,"对象分析",_scan == null ? "瞄准或选中对象" : "正在读取组件…");
            for (int i=6;i<20;i++) Row(i,"","");
            for (int i=40;i<45;i++) Row(i,"","");
            return;
        }
        s.Listen();
        double stamp = Time.realtimeSinceStartupAsDouble, dt = stamp-s.Since;
        Row(5,s.Partial ? "部分组件" : "节点组件",$"{s.Components} 个 · 嵌套 {s.Nested} · 原块 {s.Blocks}");
        Row(6,"物理",$"碰撞 {s.Colliders} · 刚体 {s.Bodies} · 动态 {s.Dynamic}");
        Row(7,"灯光",$"点光 {s.Points} · 聚光 {s.Spots} · 阴影 {s.Shadows}");
        Row(8,"动画器",$"启用 {s.Running} · 暂停或禁用 {s.Paused}");
        Row(9,"含嵌套优化",$"轻量 {s.Auto} · 合并减 {s.Merged} · 跳过 {s.Skips}");
        Row(10,"碰撞优化",$"合并减 {s.Boxes} · 共享 {s.Shared}");
        int viewers = obj!.TryGetComponent<NetworkIdentity>(out var id) ? id.observers?.Count ?? 0 : 0;
        Row(11,"对象网络",$"ID {s.Ids.Count} · 锚点 {s.Anchors} · 根观察 {viewers}");
        Row(12,"生成与状态",$"{s.Poses} / {s.States} 条 · {dt:F1} s");
        Row(13,"两类出站",dt < .5 ? "采样中" : $"{s.Bytes/1024d/dt:F2} KiB/s · {s.Messages/dt:F1} 条/s");
        Diagnose(s);
        long ticks = s.Lifts.Sum(l=>l.HudTicks);
        Row(40,"独立电梯",$"{s.Lifts.Count} 台 · 休眠 {s.Lifts.Count(l=>l.Sleeping)} · ID {s.LiftIds.Count}");
        Row(41,"首梯状态",s.Lifts.FirstOrDefault()?.HudState ?? "—");
        Row(42,"首梯线路",s.Lifts.FirstOrDefault()?.HudRoute ?? "—");
        Row(43,"合计调度",_tickTime == 0 || stamp <= _tickTime ? "采样中" : $"{(ticks-_ticks)/(stamp-_tickTime):F1} 次/s");
        _tickTime = stamp; _ticks = ticks;
        Row(44,"生成与同步",dt < .5 ? "采样中" : $"{s.LiftPoses} / {s.LiftStates} 条 · {s.LiftBytes/1024d/dt:F2} KiB/s");
    }

    private static Color GradeColor(int score) => score >= 97 ? new Color32(201,158,255,255) :
        score >= 80 ? Mint : score >= 70 ? Blue : score >= 60 ? Color.yellow :
        score >= 40 ? new Color32(255,165,64,255) : new Color32(255,107,98,255);

    private void Diagnose(ToolGunScan s)
    {
        var m = s.Model;
        var f = ModelSchedule.Forecast(m ? m!.Name : null);
        double frame = 1000d / Math.Max(1,(int)Server.MaxTps);
        int cost = (int)Math.Min(100, 18*s.Work/frame + s.Colliders*.05 + s.Dynamic*2 +
            s.Ids.Count*.03 + s.Shadows*3 + s.Running + Math.Min(20,f.Ms/20));
        int score = 100-cost;
        bool valid = m && m!.BuildMs > 0 && f.Samples >= 3 && !s.Partial &&
            Math.Abs(m.SourceBlocks-f.Blocks) <= f.Blocks*.15;
        string grade = score >= 97 ? "S+" : score >= 90 ? "S" : score >= 80 ? "A" :
            score >= 70 ? "B" : score >= 60 ? "C" : score >= 40 ? "D" : "F";
        Row(14,"负载估评",valid ? $"{grade}    {score} / 100 · 参考 {f.Samples} 次" : "需同规模模型历史样本");
        Fade(_readings[14],valid ? GradeColor(score) : Muted,1);
        Row(15,"方块主线程",m ? $"{s.Work:F3} ms · {(s.Work>frame ? "建议分批" : "含嵌套创建")}" : "—");
        Row(16,"动态刚体",s.Dynamic > 8 ? "检查静态装饰的刚体" : $"{s.Dynamic} 个");
        Row(17,"投影灯光",s.Shadows > 3 ? "建议减少重叠光源" : $"{s.Shadows} 盏");
        Row(18,"网络规模",s.Ids.Count > 300 ? "关注出站流量与观察者" : $"{s.Ids.Count} 个 ID");
        Row(19,"动画诊断",s.Running > 12 ? "检查远距休眠" : $"启用 {s.Running} 个");
    }

    private readonly List<ClientSidePrimitive> _spots = new();
    private float _nextSpot;
    private void ClearSpots()
    {
        if (_viewer != null && NetworkServer.active)
            foreach (var spot in _spots) spot.Destroy(_viewer);
        _spots.Clear();
        _nextSpot = 0;
    }

    private static double Pressure(SchematicObject s) =>
        s.BlockMs + .015*s.SourceBlocks + .15*s.AnimationCount;
    private void Hotspots(Vector3 pos,float now)
    {
        if (now < _nextSpot) return;
        ClearSpots();
        _nextSpot = now + 3;

        var nearby = SchematicObject.Active.Where(x=>x && x.BuildMs > 0 &&
            (x.Position-pos).sqrMagnitude <= 1600).OrderByDescending(Pressure).Take(5);

        int i = 34;
        foreach (var m in nearby)
        {
            int risk = (int)Math.Min(100,Pressure(m)*2);
            var color = GradeColor(100-risk);
            Row(++i,$"#{i-34}   {Vector3.Distance(m.Position,pos):F0} m",
                $"{ToolGunDisplayContent.PlainLabel(m.Name,10)}  ·  {m.BlockMs:F1} ms");
            Fade(_readings[i],color,1);
            if (_viewer == null || !m.TryGetComponent<NetworkIdentity>(out var n) || n.netId == 0 ||
                n.observers == null || !n.observers.ContainsKey(_viewer.connectionId)) continue;
            var spot = new ClientSidePrimitive
            {
                NetId = NetworkIdentity.GetNextNetworkId(), ParentNetId = n.netId, IsStatic = true,
                LocalRotation = Quaternion.identity, LocalPosition = Vector3.up * .5f,
                Scale = Vector3.one*.18f, Flags = AdminToys.PrimitiveFlags.Visible,
                Type = AdminToys.PrimitiveToyType.Sphere, Color = color
            };
            _spots.Add(spot);
            spot.Spawn(_viewer);
        }
        while (i<39) Row(++i,"","");


    }
}
