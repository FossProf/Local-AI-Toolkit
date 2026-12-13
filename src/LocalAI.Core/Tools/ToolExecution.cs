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
    public const int MaxBindingIdentities = 4096;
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
    ClassificationDenied,
    RequiredAuditUnavailable
}

public sealed class ToolExecutionAuthority
{
    private readonly ToolAdmissionGate _admissionGate = new();
    private readonly HashSet<Guid> _invocations = new();
    private readonly HashSet<Guid> _executions = new();
    private readonly Dictionary<ToolRegistrationIdentity, ToolHandlerRegistry> _handlerBindings = new();
    private readonly int _capacity;

    public ToolExecutionAuthority(ToolAuthorizationAuthority authorization, int replayCapacity = ToolExecutionLimits.MaxReplayEntries)
    {
        Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        if (replayCapacity <= 0 || replayCapacity > ToolExecutionLimits.MaxReplayEntries) throw new ArgumentOutOfRangeException(nameof(replayCapacity));
        _capacity = replayCapacity;
    }

    public ToolAuthorizationAuthority Authorization { get; }

    internal void Attach(ToolRegistry registry, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(approvals);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        {
            // Preflight and attachment are one process-local transaction. The
            // shared gate is acquired before component locks so composition
            // cannot deadlock with admission or mutation.
            lock (_admissionGate.SyncRoot)
            {
                Authorization.ValidateAdmissionGate(_admissionGate);
                registry.ValidateAdmissionGate(_admissionGate);
                handlers.ValidateAdmissionGate(_admissionGate);
                approvals.ValidateAdmissionGate(_admissionGate);
                handlers.ValidateExecutionAuthority(this);
                Authorization.AttachAdmissionGate(_admissionGate);
                registry.AttachAdmissionGate(_admissionGate);
                approvals.AttachAdmissionGate(_admissionGate);
                handlers.AttachAdmissionGate(_admissionGate);
                handlers.AttachExecutionAuthority(this);
            }
        }
    }

    internal bool ReserveHandlerBinding(ToolRegistrationIdentity registration, ToolHandlerRegistry owner)
    {
        lock (_admissionGate.SyncRoot)
        {
            if (_handlerBindings.TryGetValue(registration, out var existing)) return ReferenceEquals(existing, owner);
            if (_handlerBindings.Count >= ToolExecutionLimits.MaxBindingIdentities) return false;
            _handlerBindings.Add(registration, owner);
            return true;
        }
    }

    internal bool CanReserveHandlerBindings(IEnumerable<ToolRegistrationIdentity> registrations, ToolHandlerRegistry owner)
    {
        lock (_admissionGate.SyncRoot)
        {
            var additions = registrations.Where(identity => !_handlerBindings.ContainsKey(identity)).Distinct().Count();
            if (_handlerBindings.Count + additions > ToolExecutionLimits.MaxBindingIdentities) return false;
            return registrations.All(identity => !_handlerBindings.TryGetValue(identity, out var existing) || ReferenceEquals(existing, owner));
        }
    }

    internal bool TryAdmit(
        ToolExecutionRequest request,
        ToolRegistry registry,
        ToolHandlerRegistry handlers,
        ToolApprovalCoordinator approvals,
        out IToolHandler? handler,
        out ToolPermissionEvaluationContext currentContext,
        out ToolPermissionDecision fresh,
        out ToolExecutionAdmissionReason reason)
    {
        lock (_admissionGate.SyncRoot)
        {
            handler = null;
            if (request.Invocation.Registration.RegistryId != registry.RegistryId)
            {
                currentContext = new ToolPermissionEvaluationContext(request.Invocation, Authorization.Current.Scope, Authorization.Current.Policy);
                fresh = new ToolPermissionEvaluator().Evaluate(registry, currentContext);
                reason = ToolExecutionAdmissionReason.CrossRegistry;
                return false;
            }
            if (!registry.IsCurrent(request.Invocation))
            {
                var currentAuthorization = Authorization.Current;
                currentContext = new ToolPermissionEvaluationContext(request.Invocation, currentAuthorization.Scope, currentAuthorization.Policy);
                fresh = new ToolPermissionEvaluator().Evaluate(registry, currentContext);
                reason = ToolExecutionAdmissionReason.StaleInvocation;
                return false;
            }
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
            if (!handlers.TryGetCurrent(registry, request.Invocation, out handler))
            {
                reason = ToolExecutionAdmissionReason.HandlerMissing;
                return false;
            }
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
            if (fresh.Outcome == ToolPermissionDecisionOutcome.ApprovalRequired)
            {
                var consumed = approvals.TryConsumeForAdmission(_admissionGate, request.ApprovalRequestId!.Value, registry, currentContext);
                if (!consumed.IsConsumed)
                {
                    reason = MapConsumptionReason(consumed.Reason);
                    handler = null;
                    return false;
                }
            }
            _invocations.Add(request.Invocation.Request.InvocationId);
            _executions.Add(request.Identity.ExecutionId);
            reason = ToolExecutionAdmissionReason.None;
            return true;
        }
    }

    private static ToolExecutionAdmissionReason MapConsumptionReason(ToolApprovalConsumptionReason reason) => reason switch
    {
        ToolApprovalConsumptionReason.ApprovalExpired => ToolExecutionAdmissionReason.ApprovalExpired,
        ToolApprovalConsumptionReason.ApprovalRevoked => ToolExecutionAdmissionReason.ApprovalRevoked,
        ToolApprovalConsumptionReason.ApprovalConsumed => ToolExecutionAdmissionReason.ApprovalConsumed,
        ToolApprovalConsumptionReason.StaleRegistration => ToolExecutionAdmissionReason.StaleInvocation,
        _ => ToolExecutionAdmissionReason.ApprovalUnavailable
    };
}

public enum ToolExecutionErrorKind
{
    None,
    HandlerFailure,
    InvalidHandlerResult,
    Cancellation,
    Timeout,
    CancellationCallbackFailure
}

public enum ToolHandlerCompletionStatus
{
    NotInvoked,
    Returned,
    Faulted,
    CancellationException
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
        var values = new List<string>(ToolExecutionLimits.MaxDiagnosticCount);
        var aggregateLength = 0;
        foreach (var item in diagnostics ?? [])
        {
            if (values.Count == ToolExecutionLimits.MaxDiagnosticCount) break;
            if (string.IsNullOrWhiteSpace(item) || item.Length > ToolExecutionLimits.MaxDiagnosticCharacters || aggregateLength + item.Length > ToolExecutionLimits.MaxAggregateDiagnosticCharacters)
                throw new ArgumentException("Diagnostics must be bounded and nonempty.", nameof(diagnostics));
            values.Add(item);
            aggregateLength += item.Length;
        }
        Kind = kind;
        Message = message;
        Diagnostics = Array.AsReadOnly(values.ToArray());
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
        var bounded = new List<string>(ToolExecutionLimits.MaxDiagnosticCount);
        var aggregateLength = 0;
        foreach (var item in diagnostics)
        {
            if (bounded.Count == ToolExecutionLimits.MaxDiagnosticCount) break;
            if (string.IsNullOrWhiteSpace(item)) continue;
            var value = item.Length <= ToolExecutionLimits.MaxDiagnosticCharacters ? item : item[..ToolExecutionLimits.MaxDiagnosticCharacters];
            if (aggregateLength + value.Length > ToolExecutionLimits.MaxAggregateDiagnosticCharacters) break;
            bounded.Add(value);
            aggregateLength += value.Length;
        }
        Diagnostics = Array.AsReadOnly(bounded.ToArray());
    }

    public bool IsApplicable { get; }
    public bool IsValid { get; }
    public IReadOnlyList<string> Diagnostics { get; }
}

public sealed class ToolExecutionEvidence
{
    internal ToolExecutionEvidence(
        ToolExecutionRequest request,
        ToolExecutionStatus status,
        ToolExecutionAdmissionReason admissionReason,
        bool handlerInvoked,
        ToolHandlerCompletionStatus handlerCompletion,
        ToolInvocationStatus? handlerReportedStatus,
        ToolOutputValidationResult outputValidation,
        ToolExecutionError? error,
        ToolExecutionError? cleanupError,
        TimeSpan elapsed)
    {
        ExecutionId = request.Identity.ExecutionId;
        InvocationId = request.Invocation.Request.InvocationId;
        Registration = request.Invocation.Registration;
        ApprovalRequestId = request.ApprovalRequestId;
        AdmissionReason = admissionReason;
        HandlerInvoked = handlerInvoked;
        HandlerCompletion = handlerCompletion;
        HandlerReportedStatus = handlerReportedStatus;
        OutputValidationApplicable = outputValidation.IsApplicable;
        OutputValidationSucceeded = outputValidation.IsValid;
        FinalStatus = status;
        ErrorKind = error?.Kind;
        CleanupErrorKind = cleanupError?.Kind;
        Elapsed = elapsed;
        SideEffectsMayHaveOccurred = handlerInvoked;
    }

    public Guid ExecutionId { get; }
    public Guid InvocationId { get; }
    public ToolRegistrationIdentity Registration { get; }
    public Guid? ApprovalRequestId { get; }
    public ToolExecutionAdmissionReason AdmissionReason { get; }
    public bool HandlerInvoked { get; }
    public ToolHandlerCompletionStatus HandlerCompletion { get; }
    public ToolInvocationStatus? HandlerReportedStatus { get; }
    public bool OutputValidationApplicable { get; }
    public bool OutputValidationSucceeded { get; }
    public ToolExecutionStatus FinalStatus { get; }
    public ToolExecutionErrorKind? ErrorKind { get; }
    public ToolExecutionErrorKind? CleanupErrorKind { get; }
    public TimeSpan Elapsed { get; }
    public bool SideEffectsMayHaveOccurred { get; }
}

public sealed class ToolExecutionResult
{
    internal ToolExecutionResult(
        ToolExecutionRequest request,
        ToolExecutionStatus status,
        ToolExecutionAdmissionReason admissionReason,
        bool handlerInvoked,
        ToolHandlerCompletionStatus handlerCompletion,
        ToolInvocationStatus? handlerReportedStatus,
        ToolInvocationResult? handlerResult,
        ToolOutputValidationResult outputValidation,
        ToolExecutionError? error,
        ToolExecutionError? cleanupError,
        TimeSpan elapsed)
    {
        Request = request;
        Status = status;
        AdmissionReason = admissionReason;
        HandlerInvoked = handlerInvoked;
        HandlerCompletion = handlerCompletion;
        HandlerReportedStatus = handlerReportedStatus;
        HandlerResult = handlerResult;
        OutputValidation = outputValidation;
        Error = error;
        CleanupError = cleanupError;
        Elapsed = elapsed;
        AuditEvidence = new ToolExecutionEvidence(request, status, admissionReason, handlerInvoked, handlerCompletion, handlerReportedStatus, outputValidation, error, cleanupError, elapsed);
    }

    public ToolExecutionRequest Request { get; }
    public ToolExecutionIdentity Identity => Request.Identity;
    public ToolExecutionStatus Status { get; }
    public ToolExecutionAdmissionReason AdmissionReason { get; }
    public bool HandlerInvoked { get; }
    public bool SideEffectsMayHaveOccurred => HandlerInvoked;
    public ToolHandlerCompletionStatus HandlerCompletion { get; }
    public ToolInvocationStatus? HandlerReportedStatus { get; }
    public ToolInvocationResult? HandlerResult { get; }
    public ToolOutputValidationResult OutputValidation { get; }
    public ToolExecutionError? Error { get; }
    public ToolExecutionError? CleanupError { get; }
    public TimeSpan Elapsed { get; }
    public ToolExecutionEvidence AuditEvidence { get; }
}

public sealed class ToolExecutionCoordinator
{
    private readonly object _gate = new();
    private readonly ToolRegistry _registry;
    private readonly ToolHandlerRegistry _handlers;
    private readonly ToolApprovalCoordinator _approvals;
    private readonly ToolExecutionAuthority _authority;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, string, IReadOnlyList<string>> _validateInstance;
    private bool _active;

    public ToolExecutionCoordinator(ToolRegistry registry, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals, ToolExecutionAuthority authority, TimeProvider? timeProvider = null)
        : this(registry, handlers, approvals, authority, timeProvider,
            static (schema, json) => StructuredSchemaValidator.ValidateInstance(schema, json))
    {
    }

    internal ToolExecutionCoordinator(ToolRegistry registry, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals, ToolExecutionAuthority authority, TimeProvider? timeProvider, Func<string, string, IReadOnlyList<string>> validateInstance)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
        _authority = authority ?? throw new ArgumentNullException(nameof(authority));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _validateInstance = validateInstance;
        _authority.Attach(_registry, _handlers, _approvals);
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteCoreAsync(request, null, cancellationToken);
    }

    /// <summary>Runs an audited attempt. Modification requires a durable admission event before handler invocation.</summary>
    public async Task<ToolAuditedExecutionResult> ExecuteAuditedAsync(
        ToolExecutionRequest request, IToolExecutionAuditStore auditStore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(auditStore);
        var audit = new ToolExecutionAuditAttempt(auditStore, _timeProvider);
        var result = await ExecuteCoreAsync(request, audit, cancellationToken).ConfigureAwait(false);
        return new ToolAuditedExecutionResult(result, audit.AdmissionWrite, audit.TerminalWrite, audit.TerminalRecord);
    }

    private async Task<ToolExecutionResult> ExecuteCoreAsync(
        ToolExecutionRequest request, ToolExecutionAuditAttempt? audit, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (cancellationToken.IsCancellationRequested)
        {
            return await CompleteAsync(new ToolExecutionResult(request, ToolExecutionStatus.Cancelled, ToolExecutionAdmissionReason.CallerCancelled, false, ToolHandlerCompletionStatus.NotInvoked, null, null, new ToolOutputValidationResult(false, true, Array.Empty<string>()), new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "Tool execution was cancelled before admission."), null, stopwatch.Elapsed)).ConfigureAwait(false);
        }

        var reason = TryAcquire(request, out var handler);
        if (reason != ToolExecutionAdmissionReason.None)
        {
            return await CompleteAsync(Rejected(request, reason, stopwatch.Elapsed)).ConfigureAwait(false);
        }

        try
        {
            if (audit is not null)
            {
                await audit.RecordAdmissionAsync(request).ConfigureAwait(false);
                if (audit.AdmissionWrite != ToolAuditWriteStatus.Persisted &&
                    request.Invocation.Definition.Classification == ToolRiskClassification.Modification)
                {
                    return await CompleteAsync(Rejected(request, ToolExecutionAdmissionReason.RequiredAuditUnavailable, stopwatch.Elapsed)).ConfigureAwait(false);
                }
            }
            var result = await ExecuteAdmittedAsync(request, handler!, stopwatch, cancellationToken).ConfigureAwait(false);
            return await CompleteAsync(result).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _active = false;
            }
        }

        async Task<ToolExecutionResult> CompleteAsync(ToolExecutionResult result)
        {
            if (audit is not null)
            {
                await audit.RecordTerminalAsync(result.AuditEvidence).ConfigureAwait(false);
            }
            return result;
        }
    }

    private ToolExecutionAdmissionReason TryAcquire(ToolExecutionRequest request, out IToolHandler? handler)
    {
        lock (_gate)
        {
            handler = null;
            if (_active)
            {
                return ToolExecutionAdmissionReason.Busy;
            }
            if (!_authority.TryAdmit(request, _registry, _handlers, _approvals, out handler, out _, out _, out var admissionReason))
            {
                return admissionReason;
            }
            _active = true;
            return ToolExecutionAdmissionReason.None;
        }
    }

    private async Task<ToolExecutionResult> ExecuteAdmittedAsync(
        ToolExecutionRequest request, IToolHandler handler, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        CancellationTokenSource? timeoutSource = null;
        CancellationTokenSource? linkedSource = null;
        DeadlineCancellation? deadlineCancellation = null;
        ITimer? deadlineTimer = null;
        var deadlineStart = 0L;
        var deadlineStarted = false;
        var handlerInvoked = false;
        var handlerCompletion = ToolHandlerCompletionStatus.NotInvoked;
        ToolInvocationStatus? handlerReportedStatus = null;
        ToolInvocationResult? handlerResult = null;
        var correlationValid = false;
        ToolExecutionStatus? handlerStatus = null;
        ToolExecutionError? executionError = null;
        ToolOutputValidationResult outputValidation = new(false, true, Array.Empty<string>());
        ToolExecutionError? validationError = null;
        ToolExecutionError? cleanupError = null;
        try
        {
            try
            {
                deadlineStart = _timeProvider.GetTimestamp();
                deadlineStarted = true;
                timeoutSource = new CancellationTokenSource();
                linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
                deadlineCancellation = new DeadlineCancellation(timeoutSource);
                deadlineTimer = _timeProvider.CreateTimer(
                    static state => ((DeadlineCancellation)state!).Signal(),
                    deadlineCancellation,
                    request.Deadline,
                    Timeout.InfiniteTimeSpan);
            }
            catch (Exception)
            {
                executionError = new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "Tool execution initialization failed.");
            }

            if (executionError is null && !DeadlineExceeded(deadlineStart, request.Deadline, deadlineStarted) && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    handlerInvoked = true;
                    handlerResult = await handler.InvokeAsync(request.Invocation, linkedSource!.Token).ConfigureAwait(false);
                    handlerCompletion = ToolHandlerCompletionStatus.Returned;
                    handlerStatus = ClassifyHandlerResult(request, handlerResult, out executionError, out correlationValid);
                    handlerReportedStatus = correlationValid ? handlerResult?.Status : null;
                }
                catch (OperationCanceledException)
                {
                    handlerCompletion = ToolHandlerCompletionStatus.CancellationException;
                    executionError = new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "The tool handler raised an unrelated cancellation exception.");
                }
                catch (Exception)
                {
                    handlerCompletion = ToolHandlerCompletionStatus.Faulted;
                    executionError = new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "The tool handler failed.");
                }

                if (handlerCompletion == ToolHandlerCompletionStatus.Returned)
                {
                    try
                    {
                        outputValidation = ValidateOutput(request, handlerResult);
                    }
                    catch (Exception)
                    {
                        validationError = new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler output could not be validated.");
                    }
                }
            }

        }
        finally
        {
            try
            {
                if (deadlineTimer is not null)
                {
                    // Handler completion can resume inline during Cancel. Awaiting the timer
                    // here lets that callback return before either source is disposed.
                    await deadlineTimer.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception) { cleanupError ??= new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "Execution resource cleanup failed."); }
            if (deadlineCancellation is not null)
            {
                // Close access to the source even if an injected timer fails to dispose.
                await deadlineCancellation.StopAsync().ConfigureAwait(false);
                cleanupError ??= deadlineCancellation.Error;
            }
            try { linkedSource?.Dispose(); }
            catch (Exception) { cleanupError ??= new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "Execution resource cleanup failed."); }
            try { timeoutSource?.Dispose(); }
            catch (Exception) { cleanupError ??= new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "Execution resource cleanup failed."); }
        }

        return ConstructTerminalResult();

        ToolExecutionResult ConstructTerminalResult()
        {
            var deadlineExceeded = DeadlineExceeded(deadlineStart, request.Deadline, deadlineStarted);
            var final = ClassifyFinalOutcome(
                request,
                handlerInvoked,
                handlerCompletion,
                handlerStatus,
                handlerResult,
                executionError,
                validationError,
                outputValidation,
                cancellationToken.IsCancellationRequested,
                deadlineExceeded);
            var safeHandlerResult = final.Status == ToolExecutionStatus.Succeeded && correlationValid && handlerStatus == ToolExecutionStatus.Succeeded && outputValidation.IsValid
                ? handlerResult
                : null;
            return new ToolExecutionResult(request, final.Status, ToolExecutionAdmissionReason.None, handlerInvoked, handlerCompletion, handlerReportedStatus, safeHandlerResult, outputValidation, final.Error, cleanupError, stopwatch.Elapsed);
        }
    }

    private sealed class DeadlineCancellation(CancellationTokenSource source)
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

    private bool DeadlineExceeded(long startTimestamp, TimeSpan deadline, bool started) =>
        started && _timeProvider.GetElapsedTime(startTimestamp) >= deadline;

    private static (ToolExecutionStatus Status, ToolExecutionError? Error) ClassifyFinalOutcome(
        ToolExecutionRequest request,
        bool handlerInvoked,
        ToolHandlerCompletionStatus handlerCompletion,
        ToolExecutionStatus? handlerStatus,
        ToolInvocationResult? handlerResult,
        ToolExecutionError? executionError,
        ToolExecutionError? validationError,
        ToolOutputValidationResult outputValidation,
        bool callerCancelled,
        bool deadlineExceeded)
    {
        if (deadlineExceeded)
            return (ToolExecutionStatus.TimedOut, new ToolExecutionError(ToolExecutionErrorKind.Timeout, "Tool execution exceeded its deadline."));
        if (callerCancelled)
            return (ToolExecutionStatus.Cancelled, new ToolExecutionError(ToolExecutionErrorKind.Cancellation, "Tool execution was cancelled."));
        if (executionError is not null)
        {
            var status = handlerStatus ?? ToolExecutionStatus.Failed;
            return (status, executionError);
        }
        if (!handlerInvoked || handlerCompletion == ToolHandlerCompletionStatus.NotInvoked)
            return (ToolExecutionStatus.Failed, new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "Tool execution did not invoke its handler."));
        if (handlerStatus is null || handlerResult is null)
            return (ToolExecutionStatus.InvalidHandlerResult, validationError ?? new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler returned no result."));
        if (validationError is not null)
            return (ToolExecutionStatus.InvalidHandlerResult, validationError);
        if (handlerStatus == ToolExecutionStatus.Succeeded && !outputValidation.IsValid)
            return (ToolExecutionStatus.OutputSchemaViolation, new ToolExecutionError(ToolExecutionErrorKind.InvalidHandlerResult, "The handler output failed the declared output schema."));
        return (handlerStatus.Value, null);
    }

    private static ToolExecutionStatus ClassifyHandlerResult(ToolExecutionRequest request, ToolInvocationResult? result, out ToolExecutionError? error, out bool correlationValid)
    {
        error = null;
        correlationValid = false;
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
        correlationValid = true;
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

    private ToolOutputValidationResult ValidateOutput(ToolExecutionRequest request, ToolInvocationResult? result)
    {
        if (request.Invocation.Definition.OutputSchemaJson is null) return new ToolOutputValidationResult(false, true, Array.Empty<string>());
        if (result?.OutputJson is null) return new ToolOutputValidationResult(true, false, new[] { "A declared output schema requires JSON output." });
        var diagnostics = _validateInstance(request.Invocation.Definition.OutputSchemaJson, result.OutputJson);
        return new ToolOutputValidationResult(true, diagnostics.Count == 0, diagnostics.Count == 0 ? Array.Empty<string>() : new[] { "Output schema validation failed." });
    }

    private static ToolExecutionResult Rejected(ToolExecutionRequest request, ToolExecutionAdmissionReason reason, TimeSpan elapsed) =>
        new(request, ToolExecutionStatus.Rejected, reason, false, ToolHandlerCompletionStatus.NotInvoked, null, null, new ToolOutputValidationResult(false, true, Array.Empty<string>()), null, null, elapsed);
}
