namespace LocalAI.Core.Tools;

internal sealed class ToolAdmissionGate
{
    internal object SyncRoot { get; } = new();
}
