using Mirrly.Models;

namespace Mirrly.Services;

public interface IProfileResolver
{
    Task<MirrlyProfileSnapshot> GetProfileSnapshotAsync(
        string profileId,
        CancellationToken cancellationToken = default);

    string GetMergeDescription(string profileId);

    Task SaveEffectiveProfileAsync(
        string profileId,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default);
}
