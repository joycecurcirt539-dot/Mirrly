namespace Mirrly.Models;

public enum MirrlySessionBackendKind
{
    LegacyExternalProcess = 0,
    NativeHeadlessEngine = 1,
    Unavailable = 2,
}
