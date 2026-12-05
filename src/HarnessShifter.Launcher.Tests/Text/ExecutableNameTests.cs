using HarnessShifter.Launcher.Core.Text;

namespace HarnessShifter.Launcher.Tests.Text;

public class ExecutableNameTests
{
    [Test]
    public async Task Value_carries_the_exe_extension_only_on_windows()
    {
        string expected = OperatingSystem.IsWindows()
            ? "harness-shifter.exe"
            : "harness-shifter";

        await Assert.That(ExecutableName.Value).IsEqualTo(expected);
    }
}
