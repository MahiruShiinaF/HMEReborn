using LabApi.Events;
using ProjectMER.Events.Arguments;

namespace ProjectMER.Events.Handlers;

public static class Schematic
{
	public static event LabEventHandler<SchematicSpawningEventArgs> SchematicSpawning;

	public static event LabEventHandler<SchematicSpawnedEventArgs> SchematicSpawned;

	public static event LabEventHandler<ButtonInteractedEventArgs> ButtonInteracted;

	public static event LabEventHandler<SchematicDestroyedEventArgs> SchematicDestroyed;

	// The built-in audio handler has no work on a visual-only root. External
	// listeners must still receive the complete destroy/spawn lifecycle.
	internal static bool HasLifetimeHooks => SchematicSpawning != null || SchematicDestroyed != null ||
	    (SchematicSpawned != null && SchematicSpawned != AudioProjectMER.ActionHandler.OnSchematicSpawned);

	internal static void OnSchematicSpawning(SchematicSpawningEventArgs ev) => InvokeEvent(SchematicSpawning, ev);

	internal static void OnSchematicSpawned(SchematicSpawnedEventArgs ev) => InvokeEvent(SchematicSpawned, ev);

	internal static void OnButtonInteracted(ButtonInteractedEventArgs ev) => InvokeEvent(ButtonInteracted, ev);

	internal static void OnSchematicDestroyed(SchematicDestroyedEventArgs ev) => InvokeEvent(SchematicDestroyed, ev);

    private static void InvokeEvent<T>(LabEventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null)
            return;

        foreach (LabEventHandler<T> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(args);
            }
            catch (Exception exception)
            {
                Logger.Error(exception);
            }
        }
    }
}

