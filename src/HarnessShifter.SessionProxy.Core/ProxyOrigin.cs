namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Who started a proxy. Launcher-spawned proxies carry an idle window;
/// manually started proxies run until they are stopped.
/// </summary>
public enum ProxyOrigin
{
    Launcher,
    Manual,
}
