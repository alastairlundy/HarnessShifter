using HarnessShifter.Cli.Commands;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.Cli.Tests.Sessions;

/// <summary>
/// The launcher's pin and the service contract's pin live in different
/// projects. Drift would make every health probe refuse a current host, so
/// this test asserts they stay equal.
/// </summary>
public class ServiceVersionConsistencyTests
{
    [Test]
    public async Task Launcher_and_session_service_contract_share_one_version()
    {
        Version launcher = typeof(LaunchCommand).Assembly.GetName().Version!;
        Version contract = typeof(SessionServiceVersion).Assembly.GetName().Version!;

        await Assert.That(launcher.ToString(3)).IsEqualTo(contract.ToString(3));
    }
}
