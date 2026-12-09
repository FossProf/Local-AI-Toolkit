using LocalAI.Core.Profiles;

namespace LocalAI.Core.Persistence;

public interface IAiProfileStore
{
    Task<IReadOnlyList<AiProfile>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<AiProfile> GetProfileAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<AiProfile> GetDefaultProfileAsync(CancellationToken cancellationToken = default);
    Task<AiProfile> CreateProfileAsync(CreateAiProfileRequest request, CancellationToken cancellationToken = default);
    Task<AiProfile> DuplicateProfileAsync(Guid profileId, string name, CancellationToken cancellationToken = default);
    Task<string> ExportProfilesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, AiProfileImportOptions? options = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, CancellationToken cancellationToken);
    Task<AiProfile> UpdateProfileAsync(Guid profileId, long expectedRevision, UpdateAiProfileRequest request, CancellationToken cancellationToken = default);
    Task SetDefaultProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default);
}
