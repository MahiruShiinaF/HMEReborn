using CommandSystem;
using LabApi.Features.Wrappers;
using ProjectMER.Features.ToolGun;

namespace ProjectMER.Commands.ToolGunLike;

internal sealed class TransformHistory(bool redo) : ICommand
{
    public string Command => redo ? "redo" : "undo";
    public string[] Aliases => [];
    public string Description => "撤销或重做位置、旋转、缩放的 add/set 操作。";
    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (Player.Get(sender) is not Player player) { response = "请从游戏内执行。"; return false; }
        return ToolGunEdits.Replay(player, sender, redo, out response);
    }
}
