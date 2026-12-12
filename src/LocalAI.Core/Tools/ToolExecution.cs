using System.Diagnostics;
using LocalAI.Core.Headless;

namespace LocalAI.Core.Tools;

public static class ToolExecutionLimits
{
    public const int MaxReplayEntries = 4096;
    public const int MaxErrorMessageCharacters = 4096;
    public const int MaxDiagnosticCharacters = 4096;
    public const int MaxDiagnosticCount = 64;
    public const int MaxAggregateDiagnosticCharacters = 32768;
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumDeadline = TimeSpan.FromMinutes(10);
}

public enum ToolExecutionStatus
{
    Rejected,
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
    InvalidHandlerResult,
    OutputSchemaViolation
}

public enum ToolExecutionAdmissionReason
{
    None,
    InvalidRequest,
    CrossRegistry,
    StaleInvocation,
    StaleDecision,
    PermissionDenied,
    ApprovalRequired,
    ApprovalUnavailable,
    ApprovalExpired,
    ApprovalRevoked,
    ApprovalConsumed,
    HandlerMissing,
    HandlerBindingStale,
    Busy,
    ReplayDetected,
    ReplayProtectionExhausted,
    CallerCancelled,
    ClassificationDenied
}

public sealed class ToolExecutionAuthority
{
    private readonly object _gate = new();
    private readonly HashSet<Guid> _invocations = new();
    private readonly HashSet<Guid> _executions = new();
    private readonly int _capacity;

    public ToolExecutionAuthority(ToolAuthorizationAuthority authorization, int replayCapacity = ToolExecutionLimits.MaxReplayEntries)
    {
        Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        if (replayCapacity <= 0 || replayCapacity > ToolExecutionLimits.MaxReplayEntries) throw new ArgumentOutOfRangeException(nameof(replayCapacity));
        _capacity = replayCapacity;
    }

    public ToolAuthorizationAuthority Authorization { get; }

    internal bool TryReserve(ToolExecutionRequest request, ToolRegistry registry, out ToolPermissionEvaluationContext currentContext, out ToolPermissionDecision fresh, out ToolExecutionAdmissionReason reason)
    {
        lock (_gate)
        {
            var current = Authorization.Current;
            currentContext = new ToolPermissionEvaluationContext(request.Invocation, current.Scope, current.Policy);
            fresh = new ToolPermissionEvaluator().Evaluate(registry, currentContext);
            if (request.Context.Scope != current.Scope || request.Context.Policy.PolicyId != current.Policy.PolicyId || !request.Decision.Matches(request.Invocation, request.Context.Policy, request.Context.Scope))
            {
                reason = ToolExecutionAdmissionReason.StaleDecision;
                return false;
            }
            if (fresh.Outcome == ToolPermissionDecisionOutcome.Denied)
            {
                reason = fresh.Reason is ToolPermissionDecisionReason.ClassificationDenied or ToolPermissionDecisionReason.UnsupportedClassification
                    ? ToolExecutionAdmissionReason.ClassificationDenied : ToolExecutionAdmissionReason.PermissionDenied;
                return false;
            }
            if (fresh.Outcome == ToolPermissionDecisionOutcome.Allowed && request.ApprovalRequestId is not null)
            {
                reason = ToolExecutionAdmissionReason.InvalidRequest;
                return false;
            }
            if (fresh.Outcome == ToolPermissionDecisionOutcome.ApprovalRequired && request.ApprovalRequestId is null)
            {
                reason = ToolExecutionAdmissionReason.ApprovalRequired;
                return false;
            }
            reason = ToolExecutionAdmissionReason.None;
            return true;
        }
    }

    internal bool TryReserveReplay(ToolExecutionRequest request, out ToolExecutionAdmissionReason reason)
    {
        lock (_gate)
        {
            if (_invocations.Contains(request.Invocation.Request.InvocationId) || _executions.Contains(request.Identity.ExecutionId))
            {
                reason = ToolExecutionAdmissionReason.ReplayDetected;
                return false;
            }
            if (_invocations.Count >= _capacity || _executions.Count >= _capacity)
            {
                reason = ToolExecutionAdmissionReason.ReplayProtectionExhausted;
                return false;
            }
            _invocations.Add(request.Invocation.Request.InvocationId);
            _executions.Add(request.Identity.ExecutionId);
            reason = ToolExecutionAdmissionReason.None;
            return true;
        }
    }
}

public enum ToolExecutionErrorKind
{
    None,
    HandlerFailure,
    InvalidHandlerResult,
    Cancellation,
    Timeout
}

public sealed class ToolExecutionIdentity
{
    public ToolExecutionIdentity(Guid executionId)
    {
        if (executionId == Guid.Empty) throw new ArgumentException("ExecutionId must not be empty.", nameof(executionId));
        ExecutionId = executionId;
    }

    public Guid ExecutionId { get; }
}

public sealed class ToolExecutionRequest
{
    public ToolExecutionRequest(
        ValidatedToolInvocation invocation,
        ToolPermissionEvaluationContext context,
        ToolPermissionDecision decision,
        Guid? approvalRequestId = null,
        TimeSpan? deadline = null,
        Guid? executionId = null)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(decision);
        if (!decision.Matches(invocation, context.Policy, context.Scope)) throw new ArgumentException("The permission decision does not match the execution context.", nameof(decision));
        var effectiveDeadline = deadline ?? ToolExecutionLimits.DefaultDeadline;
        if (effectiveDeadline <= TimeSpan.Zero || effectiveDeadline > ToolExecutionLimits.MaximumDeadline)
            throw new ArgumentOutOfRangeException(nameof(deadline));
        Invocation = invocation;
        Context = context;
        Decision = decision;
        ApprovalRequestId = approvalRequestId;
        Deadline = effectiveDeadline;
        Identity = new ToolExecutionIdentity(executionId ?? Guid.NewGuid());
    }

    public ValidatedToolInvocation Invocation { get; }
    public ToolPermissionEvaluationContext Context { get; }
    public ToolPermissionDecision Decision { get; }
    public Guid? ApprovalRequestId { get; }
    public TimeSpan Deadline { get; }
    public ToolExecutionIdentity Identity { get; }
}

public sealed class ToolExecutionError
{
    public ToolExecutionError(ToolExecutionErrorKind kind, string message, IEnumerable<string>? diagnostics = null)
    {
        if (!Enum.IsDefined(kind) || kind == ToolExecutionErrorKind.None) throw new ArgumentOutOfRangeException(nameof(kind));
        if (string.IsNullOrWhiteSpace(message) || message.Length > ToolExecutionLimits.MaxErrorMessageCharacters) throw new ArgumentException("A bounded error message is required.", nameof(message));
        var values = (diagnostics ?? []).Take(ToolExecutionLimits.MaxDiagnosticCount).ToArray();
        if (values.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > ToolExecutionLimits.MaxDiagnosticCharacters) || values.Sum(item => item.Length) > ToolExecutionLimits.MaxAggregateDiagnosticCharacters) throw new ArgumentException("Diagnostics must be bounded and nonempty.", nameof(diagnostics));
        Kind = kind;
        Message = message;
        Diagnostics = Array.AsReadOnly(values);
    }

    public ToolExecutionErrorKind Kind { get; }
    public string Message { get; }
    public IReadOnlyList<string> Diagnostics { get; }
}

public sealed class ToolOutputValidationResult
{
    internal ToolOutputValidationResult(bool applicable, bool valid, IReadOnlyList<string> diagnostics)
    {
        IsApplicable = applicable;
        IsValid = valid;
        Diagnostics = Array.AsReadOnly(diagnostics.Take(ToolExecutionLimits.MaxDiagnosticCount).Select(item => item.Length <= ToolExecutionLimits.MaxDiagnosticCharacters ? item : item[..ToolExecutionLimits.MaxDiagnosticCharacters]).ToArray());
    }

    public bool IsApplicable { get; }
    public bool IsValid { get; }
    public IReadOnlyList<string> Diagnostics { get; }
}

public sealed class ToolExecutionResult
{
    internal ToolExecutionResult(
        ToolExecutionRequest request,
        ToolExecutionStatus status,
        ToolExecutionAdmissionReason admissionReason,
        bool handlerInvoked,
        ToolInvocationResult? handlerResult,
        ToolOutputValidationResult outputValidation,
        ToolExecutionError? error,
        TimeSpan elapsed)
    {
        Request = request;
        Status = status;
        AdmissionReason = admissionReason;
        HandlerInvoked = handlerInvoked;
        HandlerResult = handlerResult;
        OutputValidation = outputValidation;
        Error = error;
        Elapsed = elapsed;
    }

    public ToolExecutionRequest Request { get; }
    public ToolExecutionIdentity Identity => Request.Identity;
    public ToolExecutionStatus Status { get; }
    public ToolExecutionAdmissionReason AdmissionReason { get; }
    public bool HandlerInvoked { get; }
    public ToolInvocationResult? HandlerResult { get; }
    public ToolOutputValidationResult OutputValidation { get; }
    public ToolExecutionError? Error { get; }
    public TimeSpan Elapsed { get; }
}

public sealed class ToolExecutionCoordinator
{
    private readonly object _gate = new();
    private readonly ToolRegistry _registry;
    private readonly ToolHandlerRegistry _handlers;
    private readonly ToolApprovalCoordinator _approvals;
    private readonly ToolExecutionAuthority _authority;
    private readonly bool _legacyAuthorization;
    private bool _active;

    public ToolExecutionCoordinator(ToolRegistry registry, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals)
        : this(registry, handlers, approvals, null)
    {
    }

    public ToolExecutionCoordinator(ToolRegistry registry, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals, ToolExecutionAuthority? authority)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
        _legacyAuthorization = authority is null;
        _authority = authority ?? new ToolExecutionAuthority(new ToolAuthorizationAuthority(new ToolPermissionPolicy(), new ToolScopeIdentity("legacy")));
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteCoreAsync(request, cancellationToken);
    }

    private async Task<ToolExecutionResult> ExecuteCoreAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (cancellationToken.IsCancellationRequested)
            return new ToolExecutionResult(request, ToolExecutionStatus.Cancelled, ToolExecutionAdmissionReason.CallerCancelled, false, null, new ToolOutputValidationResult(false, true, Array.Empty<string>()), new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "Tool execution was cancelled before admission."), stopwatch.Elapsed);

        IToolHandler handler;
        ToolPermissionEvaluationContext currentContext;
        ToolPermissionDecision fresh;
        lock (_gate)
        {
            if (_active) return Rejected(request, ToolExecutionAdmissionReason.Busy, stopwatch.Elapsed);
            if (request.Invocation.Registration.RegistryId != _registry.RegistryId) return Rejected(request, ToolExecutionAdmissionReason.CrossRegistry, stopwatch.Elapsed);
            if (!_registry.IsCurrent(request.Invocation)) return Rejected(request, ToolExecutionAdmissionReason.StaleInvocation, stopwatch.Elapsed);
            if (_legacyAuthorization)
            {
                currentContext = request.Context;
                fresh = new ToolPermissionEvaluator().Evaluate(_registry, currentContext);
                if (!request.Decision.Matches(request.Invocation, request.Context.Policy, request.Context.Scope)) return Rejected(request, ToolExecutionAdmissionReason.StaleDecision, stopwatch.Elapsed);
            }
            else if (!_authority.TryReserve(request, _registry, out currentContext!, out fresh!, out var admissionReason)) return Rejected(request, admissionReason, stopwatch.Elapsed);
            if (fresh.Outcome == ToolPermissionDecisionOutcome.Denied)
                return Rejected(request, fresh.Reason is ToolPermissionDecisionReason.ClassificationDenied or ToolPermissionDecisionReason.UnsupportedClassification ? ToolExecutionAdmissionReason.ClassificationDenied : ToolExecutionAdmissionReason.PermissionDenied, stopwatch.Elapsed);
            if (fresh.Outcome == ToolPermissionDecisionOutcome.Allowed && request.ApprovalRequestId is not null)
                return Rejected(request, ToolExecutionAdmissionReason.InvalidRequest, stopwatch.Elapsed);
            if (fresh.Outcome == ToolPermissionDecisionOutcome.ApprovalRequired && request.ApprovalRequestId is null)
                return Rejected(request, ToolExecutionAdmissionReason.ApprovalRequired, stopwatch.Elapsed);
            if (!_handlers.TryGetCurrent(_registry, request.Invocation, out handler!))
                return Rejected(request, ToolExecutionAdmissionReason.HandlerMissing, stopwatch.Elapsed);
            if (!_authority.TryReserveReplay(request, out var replayReason)) return Rejected(request, replayReason, stopwatch.Elapsed);
            if (fresh.Outcome == ToolPermissionDecisionOutcome.ApprovalRequired)
            {
                var consumed = _approvals.TryConsume(request.ApprovalRequestId!.Value, _registry, currentContext);
                if (!consumed.IsConsumed)
                    return Rejected(request, MapConsumptionReason(consumed.Reason), stopwatch.Elapsed);
            }
            _active = true;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            lock (_gate) _active = false;
            return new ToolExecutionResult(request, ToolExecutionStatus.Cancelled, ToolExecutionAdmissionReason.None, false, null, new ToolOutputValidationResult(false, true, Array.Empty<string>()), new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "Tool execution was cancelled before handler invocation."), stopwatch.Elapsed);
        }

        var timeoutSource = new CancellationTokenSource(request.Deadline);
        var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        var timedOut = 0;
        using var timeoutRegistration = timeoutSource.Token.Register(() => Interlocked.Exchange(ref timedOut, 1));
        ToolInvocationResult? handlerResult = null;
        ToolExecutionError? error = null;
        ToolExecutionStatus status;
        try
        {
            handlerResult = await handler.InvokeAsync(request.Invocation, linkedSource.Token).ConfigureAwait(false);
            status = ClassifyHandlerResult(request, handlerResult, out error);
            if (Volatile.Read(ref timedOut) != 0) { status = ToolExecutionStatus.TimedOut; error = new ToolExecutionError(ToolExecutionErrorKind.Timeout, "Tool execution exceeded its deadline."); }
            else if (cancellationToken.IsCancellationRequested) { status = ToolExecutionStatus.Cancelled; error = new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "Tool execution was cancelled."); }
            var outputValidation = ValidateOutput(request, handlerResult);
            if (status == ToolExecutionStatus.Succeeded && !outputValidation.IsValid)
            {
                status = ToolExecutionStatus.OutputSchemaViolation;
                error = new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler output failed the declared output schema.", outputValidation.Diagnostics);
            }
            return new ToolExecutionResult(request, status, ToolExecutionAdmissionReason.None, true, handlerResult, outputValidation, error, stopwatch.Elapsed);
        }
        catch (OperationCanceledException)
        {
            var timeout = Volatile.Read(ref timedOut) != 0;
            status = timeout ? ToolExecutionStatus.TimedOut : ToolExecutionStatus.Cancelled;
            error = new ToolExecutionError(timeout ? ToolExecutionErrorKind.Timeout : ToolExecutionErrorKind.Cancellation, timeout ? "Tool execution exceeded its deadline." : "Tool execution was cancelled.");
            return new ToolExecutionResult(request, status, ToolExecutionAdmissionReason.None, true, handlerResult, new ToolOutputValidationResult(false, true, Array.Empty<string>()), error, stopwatch.Elapsed);
        }
        catch (Exception)
        {
            error = new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "The tool handler failed.");
            return new ToolExecutionResult(request, ToolExecutionStatus.Failed, ToolExecutionAdmissionReason.None, true, handlerResult, new ToolOutputValidationResult(false, true, Array.Empty<string>()), error, stopwatch.Elapsed);
        }
        finally
        {
            linkedSource.Dispose();
            timeoutSource.Dispose();
            lock (_gate) _active = false;
        }
    }

    private static ToolExecutionStatus ClassifyHandlerResult(ToolExecutionRequest request, ToolInvocationResult? result, out ToolExecutionError? error)
    {
        error = null;
        if (result is null)
        {
            error = new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler returned no result.");
            return ToolExecutionStatus.InvalidHandlerResult;
        }
        try { result.ValidateCorrelation(request.Invocation.Request); }
        catch (ArgumentException)
        {
            error = new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler result did not match the invocation.");
            return ToolExecutionStatus.InvalidHandlerResult;
        }
        return result.Status switch
        {
            ToolInvocationStatus.Succeeded => ToolExecutionStatus.Succeeded,
            ToolInvocationStatus.Failed => SetError(ToolExecutionStatus.Failed, out error, new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "The tool handler reported failure.")),
            ToolInvocationStatus.Cancelled => SetError(ToolExecutionStatus.Cancelled, out error, new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "The tool handler reported cancellation.")),
            _ => SetError(ToolExecutionStatus.InvalidHandlerResult, out error, new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler returned an invalid execution status."))
        };
    }

    private static ToolExecutionStatus SetError(ToolExecutionStatus status, out ToolExecutionError? target, ToolExecutionError error)
    {
        target = error;
        return status;
    }

    private static ToolOutputValidationResult ValidateOutput(ToolExecutionRequest request, ToolInvocationResult? result)
    {
        if (request.Invocation.Definition.OutputSchemaJson is null) return new ToolOutputValidationResult(false, true, Array.Empty<string>());
        if (result?.OutputJson is null) return new ToolOutputValidationResult(true, false, new[] { "A declared output schema requires JSON output." });
        var diagnostics = StructuredSchemaValidator.ValidateInstance(request.Invocation.Definition.OutputSchemaJson, result.OutputJson);
        return new ToolOutputValidationResult(true, diagnostics.Count == 0, Array.AsReadOnly(diagnostics.Take(ToolExecutionLimits.MaxDiagnosticCharacters).ToArray()));
    }

    private static ToolExecutionAdmissionReason MapConsumptionReason(ToolApprovalConsumptionReason reason) => reason switch
    {
        ToolApprovalConsumptionReason.ApprovalExpired => ToolExecutionAdmissionReason.ApprovalExpired,
        ToolApprovalConsumptionReason.ApprovalRevoked => ToolExecutionAdmissionReason.ApprovalRevoked,
        ToolApprovalConsumptionReason.ApprovalConsumed => ToolExecutionAdmissionReason.ApprovalConsumed,
        ToolApprovalConsumptionReason.StaleRegistration => ToolExecutionAdmissionReason.StaleInvocation,
        _ => ToolExecutionAdmissionReason.ApprovalUnavailable
    };

    private static ToolExecutionResult Rejected(ToolExecutionRequest request, ToolExecutionAdmissionReason reason, TimeSpan elapsed) =>
        new(request, ToolExecutionStatus.Rejected, reason, false, null, new ToolOutputValidationResult(false, true, Array.Empty<string>()), null, elapsed);
}
