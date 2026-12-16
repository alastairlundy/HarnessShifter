namespace HarnessShifter.SessionProxy.Core;

/// <summary>Failure kinds the diagnostic log records once each per proxy lifetime.</summary>
public enum ProxyDiagnosticKind
{
    ClassifyUnreachable,
    ClassifyMalformedReply,
    ClassifyUnexpectedStatus,
    RegistryWriteFailed,
}
