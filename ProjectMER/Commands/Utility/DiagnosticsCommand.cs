using CommandSystem;
using LabApi.Features.Permissions;
using ProjectMER.Features;
using ProjectMER.Features.Objects;
using ProjectMER.Features.ClientSideToys;
using ProjectMER.Features.Elevators;

namespace ProjectMER.Commands.Utility;

internal sealed class DiagnosticsCommand(string command) : ICommand
{
    public string Command => command;
    public string[] Aliases => [];
    public string Description => command switch {
        "profile" => "采样全服帧耗时和 Mirror 出站量（1–120 秒）",
        "validate" => "检查活动 Schematic 的对象及动作引用",
        _ => "性能统计 auto/top/network/animation/elevator/schematic" };
    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (!sender.HasAnyPermission("mpr." + command))
        {
            response = "需要权限 mpr." + command;
            return false;
        }
        if (command == "perf" && arguments.FirstOrDefault() == "elevator" && arguments.Count > 1)
            return Elevator(string.Join(" ",arguments.Skip(1)), out response);
        return Run(command, arguments.FirstOrDefault() ?? "", out response);
    }

    internal static bool Elevator(string arg, out string response)
    {
        if (arg == "stop")
        {
            NativeLiftMetrics.Stop();
            response = NativeLiftMetrics.Last;
            return true;
        }
        if (arg.StartsWith("profile ",StringComparison.Ordinal) &&
            int.TryParse(arg.Substring(8),out int seconds) && seconds is >= 1 and <= 1800)
        {
            bool started = NativeLiftMetrics.Start(seconds);
            response = NativeLiftMetrics.Last;
            return started;
        }
        response = "mp perf elevator | mp perf elevator profile 1–1800 | mp perf elevator stop";
        return false;
    }

    internal static bool Run(string mode, string arg, out string response)
    {
        if (mode == "profile")
        {
            if (arg == "") arg = "30";
            if (!int.TryParse(arg, out int seconds) || seconds < 1 || seconds > 120)
            {
                response = "mp profile 1–120";
                return false;
            }
            bool started = RuntimeProfile.Start(seconds);
            response = (started ? "已启动，完成后使用 mp perf network 查看。" : "已有采样。") + RuntimeProfile.Last;
            return started;
        }
        if (arg == "network" && mode == "perf")
        {
            response = RuntimeProfile.Last + $" | 客户端物件 {ClientSideToyManager.Count} 待发 {ClientSideToyManager.Backlog} 累计发送 {ClientSideToyManager.Delivered}";
            return true;
        }
        if (arg == "elevator" && mode == "perf")
        {
            response = NativeLiftMetrics.Last + "\n" + NativeLiftMetrics.Inventory();
            return true;
        }
        var roots = SchematicObject.Active.Where(s => s).ToArray();
        if (mode == "perf" && arg == "auto")
        {
            bool enabled = ProjectMER.Singleton.Config!.AutoOptimization;
            int automatic = roots.Sum(s => s.AutoVisuals);
            response = $"自动优化 {(enabled ? "开" : "关")} | 模型 {roots.Length} | 轻量化 {automatic} | 合并减少 {roots.Sum(s => s.MergedVisuals)}\n" +
                $"{Performance.SchematicCache.Report} | 降载 {Performance.ModelSchedule.Limited} | 待发 {ClientSideToyManager.Backlog} | {Performance.PrefabCosts.Report}";
            return true;
        }
        if (mode == "validate")
        {
            var errors = new List<string>();
            foreach (var root in roots)
            {
                int missing = root.MissingBlocks;
                if (missing > 0) errors.Add($"{root.Name} 有 {missing} 个尚未生成或已销毁的对象");
                foreach (var host in root.ActionHostsByObjectId)
                    foreach (var action in host.Value.ActionsByEventId.Values.SelectMany(x=>x))
                        if (action.TargetId != 0 && (!root.ObjectFromId.TryGetValue(action.TargetId, out var target) || !target))
                            errors.Add($"{root.Name} #{host.Key} 缺少动作目标 #{action.TargetId}");
            }
            response = $"共 {roots.Length} 个实例，{errors.Count} 项待核实（含生成中）\n" + string.Join("\n",errors.Take(20));
            return true;
        }
        if (arg is not ("" or "top" or "animation" or "elevator" or "schematic"))
        {
            response = "mp perf auto/top/network/animation/elevator/schematic";
            return false;
        }
        int Score(SchematicObject s) => arg switch {
            "animation" => s.AnimationCount,
            "elevator" => s.LiftCount,
            _ => s.ObjectFromId.Count - 1 + s.DecorationNetIds.Count };
        response = $"实例 {roots.Length} | 动画 {roots.Sum(s=>s.AnimationCount)} | 距离调频登记 {AnimationDistance.Count} | 整梯 {roots.Sum(s=>s.LiftCount)} | 预算 {SpawnFrameScheduler.Scale:P0}\n" +
            string.Join("\n",roots.Select(s=>(root:s,score:Score(s))).OrderByDescending(x=>x.score).Take(12).Select(x=>$"{x.root.Name} #{x.root.GetInstanceID()}  {x.score}"));
        return true;
    }
}
