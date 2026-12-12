namespace LocalAI.Core.Tools;

public static class ToolApprovalLimits
{
    public const int MaxPendingRequests = 256;
    public const int MaxRetainedRequests = 1024;
    public const int MaxPreviewCharacters = 4096;
    public const int MaxDiagnosticCharacters = 4096;
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(7);
}

public enum ToolApprovalStatus
{
    Pending,
    Approved,
    Rejected,
    Cancelled,
    Expired,
    Invalidated
}

public enum ToolApprovalResolutionReason
{
    ApprovedByHost,
    RejectedByHost,
    CancelledByHost,
    ExpiredByClock,
    InvalidatedByStateChange,
    InvalidatedByInvocationMismatch,
    InvalidatedByRegistrationChange,
    InvalidatedByPolicyChange,
    InvalidatedByScopeChange,
    InvalidatedByPermissionChange
}

public sealed class ToolApprovalResolution
{
    internal ToolApprovalResolution(Guid resolutionId, ToolApprovalStatus status, ToolApprovalResolutionReason reason, DateTimeOffset resolvedAt)
    {
        ResolutionId = resolutionId;
        Status = status;
        Reason = reason;
        ResolvedAt = resolvedAt;
    }

    public Guid ResolutionId { get; }
    public ToolApprovalStatus Status { get; }
    public ToolApprovalResolutionReason Reason { get; }
    public DateTimeOffset ResolvedAt { get; }
}

public sealed class ToolApprovalRequestSnapshot
{
    internal ToolApprovalRequestSnapshot(
        Guid requestId,
        ValidatedToolInvocation invocation,
        ToolPermissionDecision permissionDecision,
        ToolScopeIdentity scope,
        string preview,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        ToolApprovalStatus status,
        ToolApprovalResolution? resolution,
        bool isRevoked,
        DateTimeOffset? revokedAt,
        bool isConsumed,
        DateTimeOffset? consumedAt)
    {
        RequestId = requestId;
        Invocation = invocation;
        PermissionDecision = permissionDecision;
        Registration = invocation.Registration;
        PolicyId = permissionDecision.PolicyId;
        Scope = scope;
        Preview = preview;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Status = status;
        Resolution = resolution;
        IsRevoked = isRevoked;
        RevokedAt = revokedAt;
        IsConsumed = isConsumed;
        ConsumedAt = consumedAt;
    }

    public Guid RequestId { get; }
    public ValidatedToolInvocation Invocation { get; }
    public ToolPermissionDecision PermissionDecision { get; }
    public ToolRegistrationIdentity Registration { get; }
    public Guid PolicyId { get; }
    public ToolScopeIdentity Scope { get; }
    public string Preview { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public ToolApprovalStatus Status { get; }
    public ToolApprovalResolution? Resolution { get; }
    public bool IsRevoked { get; }
    public DateTimeOffset? RevokedAt { get; }
    public bool IsConsumed { get; }
    public DateTimeOffset? ConsumedAt { get; }
}

public enum ToolApprovalAdmissionReason
{
    Eligible,
    UnknownRequest,
    NotApproved,
    ApprovalExpired,
    InvocationMismatch,
    RegistrationMismatch,
    PolicyMismatch,
    ScopeMismatch,
    PermissionChanged,
    StaleRegistration,
    ApprovalRevoked,
    ApprovalConsumed
}

public enum ToolApprovalConsumptionReason
{
    Consumed,
    UnknownRequest,
    NotApproved,
    ApprovalExpired,
    ApprovalRevoked,
    ApprovalConsumed,
    InvocationMismatch,
    RegistrationMismatch,
    PolicyMismatch,
    ScopeMismatch,
    PermissionChanged,
    StaleRegistration
}

public sealed class ToolApprovalConsumptionResult
{
    internal ToolApprovalConsumptionResult(bool consumed, ToolApprovalConsumptionReason reason, ToolApprovalRequestSnapshot? snapshot)
    {
        IsConsumed = consumed;
        Reason = reason;
        Snapshot = snapshot;
    }

    public bool IsConsumed { get; }
    public ToolApprovalConsumptionReason Reason { get; }
    public ToolApprovalRequestSnapshot? Snapshot { get; }
}

public sealed class ToolApprovalAdmissionResult
{
    internal ToolApprovalAdmissionResult(Guid requestId, bool eligible, ToolApprovalAdmissionReason reason, Guid policyId, string invocationFingerprint)
    {
        RequestId = requestId;
        IsEligible = eligible;
        Reason = reason;
        PolicyId = policyId;
        InvocationFingerprint = invocationFingerprint;
    }

    public Guid RequestId { get; }
    public bool IsEligible { get; }
    public ToolApprovalAdmissionReason Reason { get; }
    public Guid PolicyId { get; }
    public string InvocationFingerprint { get; }
}

public sealed class ToolApprovalCoordinator
{
    private readonly record struct ApprovalKey(
        string InvocationFingerprint,
        ToolRegistrationIdentity Registration,
        Guid PolicyId,
        ToolScopeIdentity Scope);

    private sealed class Entry
    {
        public required Guid RequestId { get; init; }
        public required ValidatedToolInvocation Invocation { get; init; }
        public required ToolPermissionDecision PermissionDecision { get; set; }
        public ToolRegistrationIdentity Registration => Invocation.Registration;
        public Guid PolicyId => PermissionDecision.PolicyId;
        public required ToolScopeIdentity Scope { get; init; }
        public required string Preview { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public ToolApprovalStatus Status { get; set; } = ToolApprovalStatus.Pending;
        public ToolApprovalResolution? Resolution { get; set; }
        public bool IsRevoked { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public bool IsConsumed { get; set; }
        public DateTimeOffset? ConsumedAt { get; set; }
        public bool ExpirationObserved { get; set; }
    }

    private readonly object _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<Guid, Entry> _entries = new();
    private ToolAdmissionGate? _admissionGate;

    public ToolApprovalCoordinator(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal void AttachAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("An approval coordinator cannot belong to multiple execution admission authorities.");
            _admissionGate = gate;
        }
    }

    internal void ValidateAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("An approval coordinator cannot belong to multiple execution admission authorities.");
        }
    }

    public ToolApprovalRequestSnapshot CreatePending(
        ToolRegistry registry,
        ToolPermissionEvaluationContext context,
        ToolPermissionDecision decision,
        string preview,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(decision);
        ValidatePreview(preview);
        if (lifetime <= TimeSpan.Zero || lifetime > ToolApprovalLimits.MaximumLifetime)
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        if (!decision.Matches(context.Invocation, context.Policy, context.Scope) || decision.Outcome != ToolPermissionDecisionOutcome.ApprovalRequired)
            throw new InvalidOperationException("Only a current ApprovalRequired decision can create an approval request.");

        var fresh = new ToolPermissionEvaluator().Evaluate(registry, context);
        if (!fresh.Matches(context.Invocation, context.Policy, context.Scope) || fresh.Outcome != ToolPermissionDecisionOutcome.ApprovalRequired)
            throw new InvalidOperationException("Permission changed before approval admission.");

        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            ExpireDueLocked(now);
            MarkObservedExpiredLocked(now);
            var key = new ApprovalKey(context.Invocation.ArgumentsFingerprint, context.Invocation.Registration, context.Policy.PolicyId, context.Scope);
            if (_entries.Values.Any(item => IsActive(item, now) && Key(item) == key))
                throw new InvalidOperationException("An active approval request already exists for this invocation, registration, policy, and scope.");
            if (_entries.Values.Count(item => item.Status == ToolApprovalStatus.Pending) >= ToolApprovalLimits.MaxPendingRequests)
                throw new InvalidOperationException("The pending approval request limit has been reached.");
            if (_entries.Count >= ToolApprovalLimits.MaxRetainedRequests && RemoveTerminalLocked(1) == 0)
                throw new InvalidOperationException("The retained approval request limit has been reached by active approvals.");
            var entry = new Entry
            {
                RequestId = Guid.NewGuid(),
                Invocation = context.Invocation,
                PermissionDecision = fresh,
                Scope = context.Scope,
                Preview = preview,
                CreatedAt = now,
                ExpiresAt = now + lifetime
            };
            _entries.Add(entry.RequestId, entry);
            return Snapshot(entry);
        }
    }

    public ToolApprovalRequestSnapshot? Get(Guid requestId)
    {
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            ExpireDueLocked(now);
            MarkObservedExpiredLocked(now);
            return _entries.TryGetValue(requestId, out var entry) ? Snapshot(entry) : null;
        }
    }

    public IReadOnlyList<ToolApprovalRequestSnapshot> ListPending()
    {
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            ExpireDueLocked(now);
            MarkObservedExpiredLocked(now);
            return Array.AsReadOnly(_entries.Values.Where(entry => entry.Status == ToolApprovalStatus.Pending).Select(Snapshot).ToArray());
        }
    }

    public int RemoveTerminalRequests(int maximumToRemove = int.MaxValue)
    {
        if (maximumToRemove < 0) throw new ArgumentOutOfRangeException(nameof(maximumToRemove));
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            ExpireDueLocked(now);
            MarkObservedExpiredLocked(now);
            return RemoveTerminalLocked(maximumToRemove);
        }
    }

    public ToolApprovalRequestSnapshot Revoke(Guid requestId)
    {
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var entry = GetEntryLocked(requestId);
            if (entry.Status != ToolApprovalStatus.Approved) throw new InvalidOperationException("Only an approved request can be revoked.");
            if (entry.IsConsumed) throw new InvalidOperationException("A consumed approval cannot be revoked.");
            if (entry.IsRevoked) return Snapshot(entry);
            entry.IsRevoked = true;
            entry.RevokedAt = _timeProvider.GetUtcNow();
            return Snapshot(entry);
        }
    }

    public ToolApprovalRequestSnapshot Approve(Guid requestId, ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var entry = GetPendingLocked(requestId);
            if (entry.Invocation.ArgumentsFingerprint != context.Invocation.ArgumentsFingerprint)
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByInvocationMismatch);
            if (entry.Registration != context.Invocation.Registration)
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByRegistrationChange);
            if (entry.PolicyId != context.Policy.PolicyId)
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByPolicyChange);
            if (entry.Scope != context.Scope)
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByScopeChange);
            if (!Matches(entry, context)) return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByStateChange);
            if (!registry.IsCurrent(context.Invocation))
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByRegistrationChange);
            if (_timeProvider.GetUtcNow() >= entry.ExpiresAt)
                return ResolveLocked(entry, ToolApprovalStatus.Expired, ToolApprovalResolutionReason.ExpiredByClock);
            var fresh = new ToolPermissionEvaluator().Evaluate(registry, context);
            if (!fresh.Matches(context.Invocation, context.Policy, context.Scope) || fresh.Outcome != ToolPermissionDecisionOutcome.ApprovalRequired)
                return ResolveLocked(entry, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByPermissionChange);
            entry.PermissionDecision = fresh;
            return ResolveLocked(entry, ToolApprovalStatus.Approved, ToolApprovalResolutionReason.ApprovedByHost);
        }
    }

    public ToolApprovalRequestSnapshot Reject(Guid requestId) => Resolve(requestId, ToolApprovalStatus.Rejected, ToolApprovalResolutionReason.RejectedByHost);
    public ToolApprovalRequestSnapshot Cancel(Guid requestId) => Resolve(requestId, ToolApprovalStatus.Cancelled, ToolApprovalResolutionReason.CancelledByHost);
    public ToolApprovalRequestSnapshot Expire(Guid requestId)
    {
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            if (!_entries.TryGetValue(requestId, out var entry)) throw new KeyNotFoundException("Approval request was not found.");
            if (entry.Status == ToolApprovalStatus.Expired) return Snapshot(entry);
            if (entry.Status != ToolApprovalStatus.Pending) throw new InvalidOperationException("Approval request is already resolved.");
            if (_timeProvider.GetUtcNow() < entry.ExpiresAt)
                throw new InvalidOperationException("Approval request has not reached its expiration deadline.");
            return ResolveLocked(entry, ToolApprovalStatus.Expired, ToolApprovalResolutionReason.ExpiredByClock);
        }
    }
    public ToolApprovalRequestSnapshot Invalidate(Guid requestId) => Resolve(requestId, ToolApprovalStatus.Invalidated, ToolApprovalResolutionReason.InvalidatedByStateChange);

    public ToolApprovalAdmissionResult CheckAdmission(Guid requestId, ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            ExpireDueLocked(now);
            if (!_entries.TryGetValue(requestId, out var entry)) return Admission(requestId, context, false, ToolApprovalAdmissionReason.UnknownRequest);
            if (entry.Status != ToolApprovalStatus.Approved) return Admission(requestId, context, false, ToolApprovalAdmissionReason.NotApproved);
            if (entry.IsConsumed) return Admission(requestId, context, false, ToolApprovalAdmissionReason.ApprovalConsumed);
            if (entry.IsRevoked) return Admission(requestId, context, false, ToolApprovalAdmissionReason.ApprovalRevoked);
            if (entry.ExpirationObserved || now >= entry.ExpiresAt)
            {
                entry.ExpirationObserved = true;
                return Admission(requestId, context, false, ToolApprovalAdmissionReason.ApprovalExpired);
            }
            if (!registry.IsCurrent(context.Invocation)) return Admission(requestId, context, false, ToolApprovalAdmissionReason.StaleRegistration);
            if (entry.Invocation.ArgumentsFingerprint != context.Invocation.ArgumentsFingerprint) return Admission(requestId, context, false, ToolApprovalAdmissionReason.InvocationMismatch);
            if (entry.Registration != context.Invocation.Registration) return Admission(requestId, context, false, ToolApprovalAdmissionReason.RegistrationMismatch);
            if (entry.PolicyId != context.Policy.PolicyId) return Admission(requestId, context, false, ToolApprovalAdmissionReason.PolicyMismatch);
            if (entry.Scope != context.Scope) return Admission(requestId, context, false, ToolApprovalAdmissionReason.ScopeMismatch);
            var fresh = new ToolPermissionEvaluator().Evaluate(registry, context);
            if (!fresh.Matches(context.Invocation, context.Policy, context.Scope) || fresh.Outcome != ToolPermissionDecisionOutcome.ApprovalRequired)
                return Admission(requestId, context, false, ToolApprovalAdmissionReason.PermissionChanged);
            if (_timeProvider.GetUtcNow() >= entry.ExpiresAt)
            {
                entry.ExpirationObserved = true;
                return Admission(requestId, context, false, ToolApprovalAdmissionReason.ApprovalExpired);
            }
            return Admission(requestId, context, true, ToolApprovalAdmissionReason.Eligible);
        }
    }

    public ToolApprovalConsumptionResult TryConsume(Guid requestId, ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            return TryConsumeLocked(requestId, registry, context);
        }
    }

    internal ToolApprovalConsumptionResult TryConsumeForAdmission(ToolAdmissionGate gate, Guid requestId, ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(_admissionGate, gate) || !Monitor.IsEntered(gate.SyncRoot))
            throw new InvalidOperationException("Internal approval consumption requires ownership of the attached admission gate.");
        lock (_gate)
        {
            return TryConsumeLocked(requestId, registry, context);
        }
    }

    private ToolApprovalConsumptionResult TryConsumeLocked(Guid requestId, ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        var now = _timeProvider.GetUtcNow();
        ExpireDueLocked(now);
        MarkObservedExpiredLocked(now);
        if (!_entries.TryGetValue(requestId, out var entry)) return ConsumeFailure(ToolApprovalConsumptionReason.UnknownRequest);
        if (entry.Status != ToolApprovalStatus.Approved) return ConsumeFailure(ToolApprovalConsumptionReason.NotApproved);
        if (entry.IsConsumed) return ConsumeFailure(ToolApprovalConsumptionReason.ApprovalConsumed, entry);
        if (entry.IsRevoked) return ConsumeFailure(ToolApprovalConsumptionReason.ApprovalRevoked, entry);
        if (entry.ExpirationObserved || now >= entry.ExpiresAt)
        {
            entry.ExpirationObserved = true;
            return ConsumeFailure(ToolApprovalConsumptionReason.ApprovalExpired, entry);
        }
        if (entry.Invocation.ArgumentsFingerprint != context.Invocation.ArgumentsFingerprint) return ConsumeFailure(ToolApprovalConsumptionReason.InvocationMismatch, entry);
        if (entry.Registration != context.Invocation.Registration) return ConsumeFailure(ToolApprovalConsumptionReason.RegistrationMismatch, entry);
        if (entry.PolicyId != context.Policy.PolicyId) return ConsumeFailure(ToolApprovalConsumptionReason.PolicyMismatch, entry);
        if (entry.Scope != context.Scope) return ConsumeFailure(ToolApprovalConsumptionReason.ScopeMismatch, entry);
        if (!registry.IsCurrent(context.Invocation)) return ConsumeFailure(ToolApprovalConsumptionReason.StaleRegistration, entry);
        var fresh = new ToolPermissionEvaluator().Evaluate(registry, context);
        if (!fresh.Matches(context.Invocation, context.Policy, context.Scope) || fresh.Outcome != ToolPermissionDecisionOutcome.ApprovalRequired)
            return ConsumeFailure(ToolApprovalConsumptionReason.PermissionChanged, entry);
        var consumedAt = _timeProvider.GetUtcNow();
        if (consumedAt >= entry.ExpiresAt)
        {
            entry.ExpirationObserved = true;
            return ConsumeFailure(ToolApprovalConsumptionReason.ApprovalExpired, entry);
        }
        entry.IsConsumed = true;
        entry.ConsumedAt = consumedAt;
        return new ToolApprovalConsumptionResult(true, ToolApprovalConsumptionReason.Consumed, Snapshot(entry));
    }

    private ToolApprovalRequestSnapshot Resolve(Guid requestId, ToolApprovalStatus status, ToolApprovalResolutionReason reason)
    {
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            return ResolveLocked(GetPendingLocked(requestId), status, reason);
        }
    }

    private Entry GetPendingLocked(Guid requestId)
    {
        ExpireDueLocked(_timeProvider.GetUtcNow());
        if (!_entries.TryGetValue(requestId, out var entry)) throw new KeyNotFoundException("Approval request was not found.");
        if (entry.Status != ToolApprovalStatus.Pending) throw new InvalidOperationException("Approval request is already resolved.");
        return entry;
    }

    private Entry GetEntryLocked(Guid requestId)
    {
        var now = _timeProvider.GetUtcNow();
        ExpireDueLocked(now);
        MarkObservedExpiredLocked(now);
        if (!_entries.TryGetValue(requestId, out var entry)) throw new KeyNotFoundException("Approval request was not found.");
        return entry;
    }

    private ToolApprovalRequestSnapshot ResolveLocked(Entry entry, ToolApprovalStatus status, ToolApprovalResolutionReason reason)
    {
        if (entry.Status != ToolApprovalStatus.Pending) throw new InvalidOperationException("Approval request is already resolved.");
        var resolvedAt = _timeProvider.GetUtcNow();
        if (status == ToolApprovalStatus.Approved && resolvedAt >= entry.ExpiresAt)
        {
            status = ToolApprovalStatus.Expired;
            reason = ToolApprovalResolutionReason.ExpiredByClock;
        }
        entry.Status = status;
        entry.Resolution = new ToolApprovalResolution(Guid.NewGuid(), status, reason, resolvedAt);
        return Snapshot(entry);
    }

    private void ExpireDueLocked(DateTimeOffset now)
    {
        foreach (var entry in _entries.Values.Where(entry => entry.Status == ToolApprovalStatus.Pending && entry.ExpiresAt <= now).ToArray())
            ResolveLocked(entry, ToolApprovalStatus.Expired, ToolApprovalResolutionReason.ExpiredByClock);
    }

    private void MarkObservedExpiredLocked(DateTimeOffset now)
    {
        foreach (var entry in _entries.Values.Where(entry => entry.Status == ToolApprovalStatus.Approved && !entry.IsConsumed && !entry.IsRevoked && !entry.ExpirationObserved && entry.ExpiresAt <= now))
            entry.ExpirationObserved = true;
    }

    private static bool Matches(Entry entry, ToolPermissionEvaluationContext context) =>
        entry.Invocation.ArgumentsFingerprint == context.Invocation.ArgumentsFingerprint
        && entry.Registration == context.Invocation.Registration
        && entry.PolicyId == context.Policy.PolicyId
        && entry.Scope == context.Scope;

    private static ApprovalKey Key(Entry entry) => new(entry.Invocation.ArgumentsFingerprint, entry.Registration, entry.PolicyId, entry.Scope);

    private int RemoveTerminalLocked(int maximumToRemove)
    {
        if (maximumToRemove == 0) return 0;
        var now = _timeProvider.GetUtcNow();
        var terminal = _entries.Values
            .Where(entry => IsInactive(entry, now))
            .OrderBy(InactiveAt)
            .ThenBy(entry => entry.RequestId)
            .Take(maximumToRemove)
            .ToArray();
        foreach (var entry in terminal) _entries.Remove(entry.RequestId);
        return terminal.Length;
    }

    private static bool IsActive(Entry entry, DateTimeOffset now) =>
        entry.Status == ToolApprovalStatus.Pending
        || entry.Status == ToolApprovalStatus.Approved && !entry.IsRevoked && !entry.IsConsumed && !entry.ExpirationObserved && entry.ExpiresAt > now;

    private static bool IsInactive(Entry entry, DateTimeOffset now) =>
        entry.Status != ToolApprovalStatus.Pending
        && (entry.Status != ToolApprovalStatus.Approved || entry.IsRevoked || entry.IsConsumed || entry.ExpirationObserved || entry.ExpiresAt <= now);

    private static DateTimeOffset InactiveAt(Entry entry) =>
        entry.Status == ToolApprovalStatus.Approved
            ? entry.ExpiresAt
            : entry.Resolution?.ResolvedAt ?? entry.CreatedAt;

    private static ToolApprovalRequestSnapshot Snapshot(Entry entry) => new(entry.RequestId, entry.Invocation, entry.PermissionDecision, entry.Scope, entry.Preview, entry.CreatedAt, entry.ExpiresAt, entry.Status, entry.Resolution, entry.IsRevoked, entry.RevokedAt, entry.IsConsumed, entry.ConsumedAt);

    private static ToolApprovalConsumptionResult ConsumeFailure(ToolApprovalConsumptionReason reason, Entry? entry = null) =>
        new(false, reason, entry is null ? null : Snapshot(entry));

    private static ToolApprovalAdmissionResult Admission(Guid requestId, ToolPermissionEvaluationContext context, bool eligible, ToolApprovalAdmissionReason reason) =>
        new(requestId, eligible, reason, context.Policy.PolicyId, context.Invocation.ArgumentsFingerprint);

    private static void ValidatePreview(string preview)
    {
        if (string.IsNullOrWhiteSpace(preview) || preview.Length > ToolApprovalLimits.MaxPreviewCharacters)
            throw new ArgumentException($"Preview must be 1-{ToolApprovalLimits.MaxPreviewCharacters} characters.", nameof(preview));
    }
}
