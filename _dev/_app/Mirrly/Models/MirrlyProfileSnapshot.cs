namespace Mirrly.Models;

public sealed class MirrlyProfileSnapshot
{
    public string ProfileId { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string MergeDescription { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string> EffectiveSettings { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}
