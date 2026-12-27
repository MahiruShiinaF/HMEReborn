using DisplayKit.Elements;
using LabApi.Features.Permissions;
using LabApi.Features.Wrappers;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Objects;
using ProjectMER.Features.Serializable;
using ProjectMER.Features.ToolGun;
using ProjectMER.Performance;
using UnityEngine;
using UnityEngine.UIElements;

namespace ProjectMER.HSM;

internal sealed partial class ToolGunPanel
{
    private readonly DisplayText[] _labels = new DisplayText[45], _readings = new DisplayText[45];
    private MapEditorObject? _inspected;
    private string? _placement;
    private bool _aiming;
    private float _nextDetails, _nextServer;
    private static readonly Color Mint = new Color32(102, 225, 195, 255);
    private static readonly Color Blue = new Color32(124, 202, 255, 255);

    private void BuildTelemetry(int top, int pitch)
    {
        var side = _canvas.AddElement();
        side.Position.Position = Position.Absolute;
        side.Position.Left = Length.Percent(2);
        side.Position.Bottom = Length.Percent(3);
        side.Size.Width = Width;
        side.Size.Height = 40 + 25 * pitch + 24;
        side.Background.Color = Surface;
        var title = Text(16, 7, Width-32, 22, 14, parent:side);
        title.Content = "LIVE   /   全服与场景";
        Fade(title,Blue,1);
        for (int i = 0; i < _labels.Length; i++)
        {
            bool left = i >= 20;
            int y = left ? 32 + (i-20)*pitch + (i-20)/5*6 :
                top + 6 + i*pitch + (i>=5 ? 6 : 0) + (i>=11 ? 6 : 0) + (i>=14 ? 6 : 0);
            var panel = left ? side : _root;
            _labels[i] = Text(16,y,94,pitch,14,parent:panel);
            _readings[i] = Text(110,y,Width-126,pitch,14,right:true,parent:panel);
        }
        StyleTelemetry();
    }

    private void StyleTelemetry()
    {

        for (int i = 0; i < _labels.Length; i++)
        {
            Color accent = i switch { <5 => Mint, <11 => Blue, <14 => Mint, <20 => new Color32(255,204,108,255),
                <25 => Blue, <30 => Mint, <35 => new Color32(255,204,108,255), <40 => Blue, _ => Mint };
            Fade(_labels[i], accent, 1);
            Fade(_readings[i], Ink, 1);
        }
    }

    private void Row(int i, string key, string value)
    {
        Label(_labels[i], key);
        Label(_readings[i], value);
    }

    private void UpdateTelemetry(Player player, MapEditorObject? selected, float now)
    {
        bool aiming = _reader.Aimed != null;
        var obj = aiming ? _reader.Aimed : selected;

        if (!_dirty && now < _nextDetails && ReferenceEquals(obj, _inspected) && _aiming == aiming &&
            _placement == _reader.Placement) return;
        _dirty = false;
        _inspected = obj;
        _aiming = aiming;
        _placement = _reader.Placement;
        _nextDetails = now + .8f;

        bool allowed = player.ReferenceHub.queryProcessor?._sender is { } sender && sender.HasAnyPermission("mpr.perf");
        if (obj && obj!.Base != null)
        {
            float distance = Vector3.Distance(obj.transform.position, player.Position);
            Row(0, aiming ? "准星对象" : "已选主对象",
                $"#{ToolGunDisplayContent.PlainLabel(obj.Id, 7)}   ·   距目标 {distance:F1} m");
            if (obj.TryGetComponent<SchematicObject>(out var s))
            {
                Row(1, "生成含等待", s.BuildMs > 0 ?
                    $"{s.BuildMs:F2} ms   ·   缓存{(s.FromCache ? "命中" : "未命中")}" : "生成中");
                Row(2, "构成", $"原块 {s.SourceBlocks}   ·   装饰 {s.DecorationNetIds.Count}   ·   动画 {s.AnimationCount}");
                Row(3, "自动优化", $"轻量化 {s.AutoVisuals}   ·   合并减少 {s.MergedVisuals}");
                Row(4, "物理与逻辑", $"碰撞合并 {s.MergedBoxes}  /  动作 {s.ActionsByObjectId.Count}  /  电梯 {s.LiftCount}");
            }
            else
            {
                if (obj.Base is SerializablePrimitive p)
                {
                    Row(1, "基础原件", p.PrimitiveType.ToString());
                    Row(2, "材质", $"{ToolGunDisplayContent.PlainLabel(p.Color, 8)}   ·   发光 {p.EmissionIntensity:F2}");
                    Row(3, "物理与显示", $"碰撞 {On(((int)p.PrimitiveFlags & 1) != 0)}   ·   可见 {On(((int)p.PrimitiveFlags & 2) != 0)}");
                }
                else if (obj.Base is SerializableLight l)
                {
                    Row(1, "灯光类型", $"{l.LightType}   ·   {l.Shape}");
                    Row(2, "照明", $"强度 {l.Intensity:F2}   ·   半径 {l.Range:F1} m");
                    Row(3, "渲染", $"阴影 {l.Shadows}   ·   闪烁 {On(l.Flicker)}");
                }
                else
                {
                    Row(1, "对象类型", ToolGunDisplayContent.PlainLabel(obj.Base.GetType().Name, 14));
                    Row(2, "所属地图", ToolGunDisplayContent.PlainLabel(obj.MapName, 12));
                    Row(3, "运行状态", obj.gameObject.activeInHierarchy ? "活动" : "禁用");
                }
                Row(4, "根节点网络", obj.TryGetComponent<Mirror.NetworkIdentity>(out var id)
                    ? $"Net ID {id.netId}   ·   观察者 {id.observers?.Count ?? 0}" : "无独立网络标识");
            }
        }
        else
        {
            Row(0, "放置参考", _placement == null ? "瞄准对象查看开销" : ToolGunDisplayContent.PlainLabel(_placement, 12));
            Row(1, "历史含等待", ModelSchedule.History(_placement) ?? "暂无预制件样本");
            Row(2, "自动优化", On(ProjectMER.Singleton.Config!.AutoOptimization));
            Row(3, "生成帧预算", $"{ProjectMER.Singleton.Config.SchematicSpawnFrameBudgetMs:F2} ms  ·  配置值");
            Row(4, "物件发送预算", $"{ProjectMER.Singleton.Config.ClientToySendsPerFrame} 条  ·  配置值");
        }
        DrawAll(player.Position,obj,allowed,now);
    }

    private static string On(bool value) => value ? "开" : "关";
    private static string _frames = "采样中", _memory = "", _toys = "";
    private static double _last;
    private static int _frame, _collections;
    private static long _sent;

    private static void SampleServer()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        double dt = now - _last;
        if (_last > 0 && dt < .75) return;
        int frames = Time.frameCount - _frame;
        int gc = GC.CollectionCount(0);
        long sent = ClientSideToyManager.Delivered;
        bool valid = _last > 0 && dt < 3 && frames > 0;
        _frames = valid ? $"{frames / dt:F1} FPS   ·   均帧 {1000 * dt / frames:F2} ms" : "采样中";
        _memory = $"{GC.GetTotalMemory(false) / 1048576d:F1} MiB   ·   GC0 " +
            (valid ? $"{(gc - _collections) / dt:F1} 次/s" : "采样中");
        _toys = $"{ClientSideToyManager.Count} 件  /  待发 {ClientSideToyManager.Backlog}  /  " +
            (valid && sent >= _sent ? $"{(sent - _sent) / dt:F0} 条/s" : "采样中");
        _last = now;
        _frame = Time.frameCount;
        _collections = gc;
        _sent = sent;
    }
}
