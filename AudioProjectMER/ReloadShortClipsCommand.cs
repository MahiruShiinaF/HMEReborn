using System;
using CommandSystem;
using System.IO;

namespace AudioProjectMER;

[CommandHandler(typeof(RemoteAdminCommandHandler))]
public class ReloadShortClipsCommand : ICommand
{
    public string Command { get; } = "ReloadShortClips";
    public string[] Aliases { get; } = ["reloadClips"];
    public string Description { get; } = "Reloads all shortclips from the shortclip dictionary.";
    
    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        try
        {
            var result = AudioModule.ReloadShortClips();
            response = $"ShortClips: {result.Loaded} loaded, {result.Failed} failed.";
            return result.Failed == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            response = ex.Message;
            return false;
        }
    }
}
