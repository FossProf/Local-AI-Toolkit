using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Headless;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.SampleHost;

public sealed class SyntheticInspectionProject : INotifyPropertyChanged
{
    private readonly object _stateGate = new();
    private string _observations;
    private long _observationRevision;

    public SyntheticInspectionProject(Guid id, string name, string marker, string observations)
    {
        Id = id;
        Name = name;
        Marker = marker;
        _observations = observations;
    }

    public Guid Id { get; }
    public string Name { get; }
    public string Marker { get; }
    public string ConversationTitle => $"S12 Demo — {Name}";
    public string Observations
    {
        get { lock (_stateGate) return _observations; }
        set
        {
            lock (_stateGate)
            {
                if (_observations == value) return;
                _observations = value;
                _observationRevision++;
                PendingReview = null;
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Observations)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ObservationRevision)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PendingReview)));
        }
    }

    public long ObservationRevision { get { lock (_stateGate) return _observationRevision; } }
    internal object StateGate => _stateGate;
    internal (string Observations, long Revision) CaptureObservationSnapshot()
    {
        lock (_stateGate) return (_observations, _observationRevision);
    }
    public Guid? ConversationId { get; set; }
    public InspectionReviewProposal? PendingReview { get; set; }
    public InspectionReview? AcceptedReview { get; set; }
    public Guid? AcceptedReviewExecutionId { get; set; }
    public long? AcceptedReviewSourceRevision { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record InspectionReview
{
    public string? ReinforcementDesignation { get; init; }
    public decimal? Spacing { get; init; }
    public string? Unit { get; init; }
    public bool? OnCenter { get; init; }
    public IReadOnlyList<string> Deficiencies { get; init; } = [];
    public IReadOnlyList<string> MissingInformation { get; init; } = [];
}

public sealed record InspectionReviewProposal
{
    public required Guid ProjectId { get; init; }
    public required long SourceObservationRevision { get; init; }
    public required string SourceObservations { get; init; }
    public required Guid ExecutionId { get; init; }
    public required InspectionReview Review { get; init; }
}

public sealed record InspectionReviewPublicationStatus
{
    public required HeadlessExecutionOutcome InferenceOutcome { get; init; }
    public required StructuredValidationOutcome ValidationOutcome { get; init; }
    public required bool DeserializationSucceeded { get; init; }
    public required bool Published { get; init; }
    public required string Message { get; init; }
}

public sealed class SyntheticInspectionWorkflow
{
    private static readonly Guid ProjectAId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000012");
    private static readonly Guid ProjectBId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000013");
    private static readonly Guid InspectionProfileId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000011");
    private static readonly Guid ProjectContextId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000014");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private const string ReviewSchema = """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,
         "properties":{"reinforcementDesignation":{"type":["string","null"]},"spacing":{"type":["number","null"]},"unit":{"type":["string","null"]},"onCenter":{"type":["boolean","null"]},"deficiencies":{"type":"array","items":{"type":"string"}},"missingInformation":{"type":"array","items":{"type":"string"}}},
         "required":["reinforcementDesignation","spacing","unit","onCenter","deficiencies","missingInformation"]}
        """;

    private readonly IStreamingChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly OperationCoordinator _coordinator;
    private readonly ProfileResolutionDefaults _defaults;
    private readonly HeadlessAiService _headless;
    private readonly string _identityPath;
    private readonly object _reviewGate = new();
    private CancellationTokenSource? _reviewCts;

    public SyntheticInspectionWorkflow(
        IStreamingChatProvider provider,
        SqliteConversationStore store,
        OperationCoordinator coordinator,
        ProfileResolutionDefaults defaults,
        string? identityPath = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _defaults = defaults ?? throw new ArgumentNullException(nameof(defaults));
        _headless = new HeadlessAiService(provider);
        _identityPath = identityPath ?? Path.Combine(Path.GetDirectoryName(_store.DatabasePath)!, "samplehost.identity.json");
        Projects = new ObservableCollection<SyntheticInspectionProject>
        {
            new(ProjectAId, "Project A", "PROJECT_A", "Vertical reinforcement consisted of #5 bars spaced at 12 inches on center. One missing dowel was identified."),
            new(ProjectBId, "Project B", "PROJECT_B", "Synthetic reinforcement used #4 bars spaced at 18 inches on center. A lap detail is missing from the observation set.")
        };
    }

    public ObservableCollection<SyntheticInspectionProject> Projects { get; }
    public AiProfile? InspectionProfile { get; private set; }
    public StructuredAiResult? LastReviewResult { get; private set; }
    public InspectionReviewPublicationStatus? LastReviewPublication { get; private set; }
    public bool IsReviewing { get; private set; }
    public static Guid ContextId => ProjectContextId;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var identity = await LoadIdentityAsync(cancellationToken).ConfigureAwait(false);
        ValidateIdentity(identity);
        var profiles = await _store.ListProfilesAsync(cancellationToken).ConfigureAwait(false);
        InspectionProfile = identity.ProfileId is Guid profileId
            ? profiles.FirstOrDefault(profile => profile.Id == profileId)
            : null;
        InspectionProfile ??= profiles.FirstOrDefault(profile => profile.Id == InspectionProfileId)
            ?? profiles.FirstOrDefault(profile => string.Equals(profile.Name, "Synthetic Inspection Review", StringComparison.Ordinal));
        if (InspectionProfile is null)
        {
            InspectionProfile = await _store.CreateProfileAsync(new CreateAiProfileRequest
            {
                Name = "Synthetic Inspection Review",
                Description = "SampleHost-only structured review profile.",
                SystemInstruction = "Extract only explicitly supplied observations. Use null for unavailable facts. Do not make compliance or engineering accuracy claims.",
                Model = _defaults.Model,
                Options = _defaults.Options
            }, cancellationToken).ConfigureAwait(false);
        }

        identity.ProfileId = InspectionProfile.Id;
        foreach (var project in Projects)
        {
            var mappingKey = project.Id.ToString("D");
            var mappedId = identity.ProjectConversationIds.TryGetValue(mappingKey, out var id) ? id : (Guid?)null;
            if (mappedId is Guid candidate && await ConversationMatchesProfileAsync(candidate, InspectionProfile.Id, cancellationToken).ConfigureAwait(false))
            {
                project.ConversationId = candidate;
            }
            else
            {
                var conversation = await LocalAI.Core.Conversation.ChatConversation.CreateFromProfileAsync(
                    _provider, _store, _store, InspectionProfile.Id, title: project.ConversationTitle,
                    providerDefaults: _defaults, cancellationToken: cancellationToken).ConfigureAwait(false);
                project.ConversationId = conversation.ConversationId;
                conversation.Dispose();
            }

            identity.ProjectConversationIds[mappingKey] = project.ConversationId!.Value;
        }

        await SaveIdentityAsync(identity, cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<HostContextItem> ContextFor(SyntheticInspectionProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var snapshot = project.CaptureObservationSnapshot();
        return ContextFor(project, snapshot.Observations, snapshot.Revision);
    }

    private IReadOnlyList<HostContextItem> ContextFor(SyntheticInspectionProject project, string observations, long revision)
    {
        var accepted = project.AcceptedReview is not null && project.AcceptedReviewSourceRevision == revision
            ? JsonSerializer.Serialize(project.AcceptedReview, JsonOptions)
            : "none for the current observation revision";
        return
        [
            new HostContextItem
            {
                Id = ProjectContextId,
                Source = "SampleHost synthetic project (untrusted reference data)",
                Content = $"Project identity: {project.Id:D}\nProject name: {project.Name}\nProject marker: {project.Marker}\nCurrent source observations (revision {revision}): {observations}\nAccepted review for current revision: {accepted}",
                Scope = HostContextScope.Conversation
            }
        ];
    }

    public void ValidateProjectContext(SyntheticInspectionProject project)
    {
        _ = new HostContextSnapshot(ContextFor(project), new ContextBudget());
    }

    public void EnsureConversationIdentity(SyntheticInspectionProject project, Guid? conversationId)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.ConversationId is not Guid expected || conversationId != expected)
            throw new InvalidOperationException("The active conversation does not belong to the selected project.");
    }

    public async Task<StructuredAiResult> ReviewAsync(SyntheticInspectionProject project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (InspectionProfile is null) throw new InvalidOperationException("The inspection profile is not initialized.");
        using var lease = await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
        var executionId = Guid.NewGuid();
        long sourceRevision;
        string sourceObservations;
        lock (project.StateGate)
        {
            sourceRevision = project.ObservationRevision;
            sourceObservations = project.Observations;
        }
        var reviewCts = CancellationTokenSource.CreateLinkedTokenSource(lease.Token, cancellationToken);
        lock (_reviewGate)
        {
            _reviewCts = reviewCts;
            IsReviewing = true;
            LastReviewResult = null;
            LastReviewPublication = null;
            lock (project.StateGate) project.PendingReview = null;
        }

        try
        {
            var request = new StructuredAiRequest
            {
                Input = $"Review synthetic project {project.Id:D}. Extract only facts explicitly supplied. Current observations (revision {sourceRevision}):\n{sourceObservations}",
                SchemaJson = ReviewSchema,
                Profile = InspectionProfile,
                Defaults = _defaults,
                Context = ContextFor(project, sourceObservations, sourceRevision)
            };
            var result = await _headless.ExecuteStructuredAsync(request, reviewCts.Token).ConfigureAwait(false);
            LastReviewResult = result;
            InspectionReviewProposal? proposal = null;
            var deserializationSucceeded = false;
            string publicationMessage;
            if (!result.IsStructuredSuccess)
            {
                publicationMessage = "Inference or structured validation did not produce application data.";
            }
            else if (reviewCts.IsCancellationRequested)
            {
                publicationMessage = "Review cancellation was requested before publication.";
            }
            else if (project.ObservationRevision != sourceRevision)
            {
                publicationMessage = "Source observations changed before review publication.";
            }
            else
            {
                try
                {
                    proposal = new InspectionReviewProposal
                    {
                        ProjectId = project.Id,
                        SourceObservationRevision = sourceRevision,
                        SourceObservations = sourceObservations,
                        ExecutionId = executionId,
                        Review = result.Deserialize<InspectionReview>()
                    };
                    deserializationSucceeded = true;
                    publicationMessage = "Validated review was published for the captured source revision.";
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                {
                    publicationMessage = $"Structured output could not be deserialized as an inspection review: {ex.Message}";
                }
            }

            lock (_reviewGate)
            {
                var stillCurrent = ReferenceEquals(_reviewCts, reviewCts);
                lock (project.StateGate)
                {
                    var canPublish = stillCurrent && proposal is not null && !reviewCts.IsCancellationRequested
                        && project.ObservationRevision == sourceRevision;
                    project.PendingReview = canPublish ? proposal : null;
                    LastReviewPublication = new InspectionReviewPublicationStatus
                    {
                        InferenceOutcome = result.InferenceOutcome,
                        ValidationOutcome = result.ValidationOutcome,
                        DeserializationSucceeded = deserializationSucceeded,
                        Published = canPublish,
                        Message = canPublish ? publicationMessage : (stillCurrent ? publicationMessage : "Review was superseded before publication.")
                    };
                }
            }

            return result;
        }
        finally
        {
            lock (_reviewGate)
            {
                if (ReferenceEquals(_reviewCts, reviewCts)) _reviewCts = null;
                IsReviewing = false;
            }
            lock (_reviewCancellationGate) reviewCts.Dispose();
        }
    }

    private readonly object _reviewCancellationGate = new();

    public void CancelReview()
    {
        CancellationTokenSource? reviewCts;
        lock (_reviewGate) reviewCts = _reviewCts;
        if (reviewCts is null) return;
        lock (_reviewCancellationGate)
        {
            if (ReferenceEquals(_reviewCts, reviewCts)) reviewCts.Cancel();
        }
    }

    public void Accept(SyntheticInspectionProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        using var lease = _coordinator.EnterAsync().GetAwaiter().GetResult();
        lock (project.StateGate)
        {
            var proposal = project.PendingReview ?? throw new InvalidOperationException("There is no validated review to accept.");
            if (proposal.ProjectId != project.Id || proposal.SourceObservationRevision != project.ObservationRevision || proposal.SourceObservations != project.Observations)
            {
                throw new InvalidOperationException("The review is stale because the project observations changed; run a new review.");
            }

            project.AcceptedReview = proposal.Review;
            project.AcceptedReviewExecutionId = proposal.ExecutionId;
            project.AcceptedReviewSourceRevision = proposal.SourceObservationRevision;
            project.PendingReview = null;
        }
    }

    public void Reject(SyntheticInspectionProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        using var lease = _coordinator.EnterAsync().GetAwaiter().GetResult();
        lock (project.StateGate) project.PendingReview = null;
    }

    private void ValidateIdentity(SampleHostIdentityDocument identity)
    {
        if (identity.ProjectConversationIds is null)
            throw new InvalidDataException("SampleHost identity document has no project mapping object.");

        var knownProjects = Projects.Select(project => project.Id.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seenConversations = new HashSet<Guid>();
        foreach (var mapping in identity.ProjectConversationIds)
        {
            if (!knownProjects.Contains(mapping.Key) || !Guid.TryParse(mapping.Key, out var projectId) || projectId == Guid.Empty)
                throw new InvalidDataException($"SampleHost identity contains an unknown or malformed project identity '{mapping.Key}'.");
            if (mapping.Value == Guid.Empty || !seenConversations.Add(mapping.Value))
                throw new InvalidDataException("SampleHost identity contains a missing or duplicate conversation identity.");
        }
    }

    private async Task<bool> ConversationMatchesProfileAsync(Guid conversationId, Guid profileId, CancellationToken cancellationToken)
    {
        try
        {
            var record = await _store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
            return record.ProfileId == profileId;
        }
        catch (ConversationStoreException)
        {
            return false;
        }
    }

    private async Task<SampleHostIdentityDocument> LoadIdentityAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_identityPath)) return new SampleHostIdentityDocument();
        try
        {
            await using var stream = File.OpenRead(_identityPath);
            return await JsonSerializer.DeserializeAsync<SampleHostIdentityDocument>(stream, cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("SampleHost identity document is null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("SampleHost identity document is malformed.", ex);
        }
    }

    private async Task SaveIdentityAsync(SampleHostIdentityDocument identity, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_identityPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = _identityPath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(identity, JsonOptions), cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, _identityPath, overwrite: true);
    }

    private sealed class SampleHostIdentityDocument
    {
        [JsonPropertyName("profileId")]
        public Guid? ProfileId { get; set; }
        [JsonPropertyName("projectConversationIds")]
        public Dictionary<string, Guid> ProjectConversationIds { get; set; } = [];
    }
}
