using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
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
    private string _observations;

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
        get => _observations;
        set
        {
            if (_observations == value) return;
            _observations = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Observations)));
        }
    }

    public Guid? ConversationId { get; set; }
    public InspectionReview? PendingReview { get; set; }
    public InspectionReview? AcceptedReview { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record InspectionReview
{
    public string? ReinforcementDesignation { get; init; }
    public double? Spacing { get; init; }
    public string? Unit { get; init; }
    public bool? OnCenter { get; init; }
    public IReadOnlyList<string> Deficiencies { get; init; } = [];
    public IReadOnlyList<string> MissingInformation { get; init; } = [];
}

public sealed class SyntheticInspectionWorkflow
{
    private static readonly Guid ProjectAId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000012");
    private static readonly Guid ProjectBId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000013");
    private static readonly Guid InspectionProfileId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000011");
    private static readonly Guid ProjectContextId = Guid.Parse("5d0de2c2-07f2-4f41-a5f0-000000000014");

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

    public SyntheticInspectionWorkflow(
        IStreamingChatProvider provider,
        SqliteConversationStore store,
        OperationCoordinator coordinator,
        ProfileResolutionDefaults defaults)
    {
        _provider = provider;
        _store = store;
        _coordinator = coordinator;
        _defaults = defaults;
        _headless = new HeadlessAiService(provider);
        Projects = new ObservableCollection<SyntheticInspectionProject>
        {
            new(ProjectAId, "Project A", "PROJECT_A", "Vertical reinforcement consisted of #5 bars spaced at 12 inches on center. One missing dowel was identified."),
            new(ProjectBId, "Project B", "PROJECT_B", "Synthetic reinforcement used #4 bars spaced at 18 inches on center. A lap detail is missing from the observation set.")
        };
    }

    public ObservableCollection<SyntheticInspectionProject> Projects { get; }
    public AiProfile? InspectionProfile { get; private set; }
    public StructuredAiResult? LastReviewResult { get; private set; }
    public bool IsReviewing { get; private set; }
    public static Guid ContextId => ProjectContextId;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var profiles = await _store.ListProfilesAsync(cancellationToken).ConfigureAwait(false);
        InspectionProfile = profiles.FirstOrDefault(profile => profile.Id == InspectionProfileId)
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

        foreach (var project in Projects)
        {
            var summaries = await _store.ListConversationsAsync(cancellationToken).ConfigureAwait(false);
            project.ConversationId = summaries.FirstOrDefault(summary => summary.Title == project.ConversationTitle)?.Id;
            if (project.ConversationId is null)
            {
                var conversation = await LocalAI.Core.Conversation.ChatConversation.CreateFromProfileAsync(
                    _provider, _store, _store, InspectionProfile.Id, title: project.ConversationTitle,
                    providerDefaults: _defaults, cancellationToken: cancellationToken).ConfigureAwait(false);
                project.ConversationId = conversation.ConversationId;
                conversation.Dispose();
            }
        }
    }

    public IReadOnlyList<HostContextItem> ContextFor(SyntheticInspectionProject project) =>
    [
        new HostContextItem
        {
            Id = ProjectContextId,
            Source = "SampleHost synthetic project",
            Content = $"Active project: {project.Name}; project marker: {project.Marker}",
            Scope = HostContextScope.Conversation
        }
    ];

    public async Task<StructuredAiResult> ReviewAsync(SyntheticInspectionProject project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (InspectionProfile is null) throw new InvalidOperationException("The inspection profile is not initialized.");
        using var lease = await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
        IsReviewing = true;
        try
        {
            var request = new StructuredAiRequest
            {
                Input = $"Review these synthetic observations for {project.Name}. Extract only facts explicitly supplied. Observations:\n{project.Observations}",
                SchemaJson = ReviewSchema,
                Profile = InspectionProfile,
                Defaults = _defaults,
                Context = ContextFor(project)
            };
            var result = await _headless.ExecuteStructuredAsync(request, lease.Token).ConfigureAwait(false);
            LastReviewResult = result;
            project.PendingReview = result.IsStructuredSuccess ? result.Deserialize<InspectionReview>() : null;
            return result;
        }
        finally { IsReviewing = false; }
    }

    public void Accept(SyntheticInspectionProject project)
    {
        if (project.PendingReview is null) throw new InvalidOperationException("There is no validated review to accept.");
        project.AcceptedReview = project.PendingReview;
        project.PendingReview = null;
    }

    public void Reject(SyntheticInspectionProject project) => project.PendingReview = null;
}
