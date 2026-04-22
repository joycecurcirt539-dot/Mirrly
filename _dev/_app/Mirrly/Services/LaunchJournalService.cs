using Mirrly.Models;

namespace Mirrly.Services;

public sealed class LaunchJournalService
{
    public event EventHandler<LaunchOutcome>? Updated;

    public LaunchOutcome? LastOutcome { get; private set; }

    public void Record(LaunchOutcome outcome)
    {
        LastOutcome = outcome;
        Updated?.Invoke(this, outcome);
    }

    public void Clear()
    {
        LastOutcome = null;
    }
}
