using HarnessShifter.Core.Launch;

namespace HarnessShifter.Core.Adapters.Abstractions;

public interface IHarnessAdapter
{
    HarnessMetadata Metadata { get; }

    Task<AvailabilityResult> IsAvailableAsync(CancellationToken cancellationToken = default);

    Task<LaunchPlan> PlanLaunchAsync(ResolvedLaunch request, CancellationToken cancellationToken = default);
}