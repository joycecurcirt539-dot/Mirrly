using Mirrly.Models;

namespace Mirrly.Services;

public sealed class ScrcpyIniProfileResolver : IProfileResolver
{
    private readonly ScrcpyWorkspaceService _workspaceService;

    public ScrcpyIniProfileResolver(ScrcpyWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService;
    }

    public async Task<MirrlyProfileSnapshot> GetProfileSnapshotAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        var normalizedProfileId = NormalizeProfileId(profileId);
        var rawSections = await _workspaceService.ReadIniAsync(cancellationToken);
        var effectiveSettings = _workspaceService.GetEffectiveSectionSettings(normalizedProfileId, rawSections);

        return new MirrlyProfileSnapshot
        {
            ProfileId = normalizedProfileId,
            DisplayName = BuildDisplayName(normalizedProfileId),
            MergeDescription = _workspaceService.GetSectionMergeDescription(normalizedProfileId),
            EffectiveSettings = new Dictionary<string, string>(effectiveSettings, StringComparer.OrdinalIgnoreCase),
        };
    }

    public string GetMergeDescription(string profileId) =>
        _workspaceService.GetSectionMergeDescription(NormalizeProfileId(profileId));

    public Task SaveEffectiveProfileAsync(
        string profileId,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SaveEffectiveSectionAsync(NormalizeProfileId(profileId), values, cancellationToken);

    private static string NormalizeProfileId(string? profileId) =>
        MirrlyProfileCatalog.Normalize(profileId);

    private static string BuildDisplayName(string profileId) =>
        MirrlyProfileCatalog.GetSettingsDisplayName(profileId);
}
