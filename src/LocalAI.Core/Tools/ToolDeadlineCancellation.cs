namespace LocalAI.Core.Tools;

internal sealed class ToolDeadlineCancellation(CancellationTokenSource source)
{
    private readonly object _gate = new();
    private TaskCompletionSource? _completion;
    private bool _stopped;

    public ToolExecutionError? Error { get; private set; }

    public void Signal()
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_stopped || _completion is not null)
            {
                return;
            }
            completion = _completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            source.Cancel();
        }
        catch (AggregateException)
        {
            Error = new ToolExecutionError(ToolExecutionErrorKind.CancellationCallbackFailure, "A deadline cancellation callback failed.");
        }
        finally
        {
            completion.SetResult();
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            _stopped = true;
            return _completion?.Task ?? Task.CompletedTask;
        }
    }
}
