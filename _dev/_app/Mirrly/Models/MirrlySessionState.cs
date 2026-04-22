namespace Mirrly.Models;

public enum MirrlySessionState
{
    Unknown = 0,
    Starting = 1,
    Running = 2,
    Closing = 3,
    Closed = 4,
    Faulted = 5,
}
