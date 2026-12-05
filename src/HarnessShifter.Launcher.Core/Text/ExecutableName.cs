namespace HarnessShifter.Launcher.Core.Text;

/// <summary>
/// The launcher's own executable name as the user runs it: Windows binaries
/// carry the <c>.exe</c> extension, other platforms are bare. Hint strings
/// that tell the user to run a launcher command quote this name so the hint
/// is copy-pasteable on every platform.
/// </summary>
/// <remarks>
/// The base name is a typed literal - the brand contract pins the executable
/// name to <c>harness-shifter</c> - and only the extension varies by OS.
/// </remarks>
public static class ExecutableName
{
    public static string Value =>
        OperatingSystem.IsWindows() ? "harness-shifter.exe" : "harness-shifter";
}
