namespace LocalAI.Core.Tools;

internal sealed class ToolAdmissionGate
{
    internal static object CompositionSyncRoot { get; } = new();
    internal object SyncRoot { get; } = new();
}
