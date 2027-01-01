using HarnessShifter.Core;
using HarnessShifter.Core.Adapters;
using HarnessShifter.Core.Adapters.Abstractions;
using HarnessShifter.Core.Adapters.Helpers;

namespace HarnessShifter.Cli.Tests.Adapters;

public class ShippedAdapterContractTests
{
    // Mirrors the adapter registry inline at Program.cs (the same eight
    // parameterless constructions, in the same order). Program.cs has no
    // shared factory, so a ninth adapter added there will not fail this
    // test automatically - keep both lists in sync.
    private static IHarnessAdapter[] ShippedAdapters() =>
    [
        new OpenCodeAdapter(),
        new OpenCodeDesktopAdapter(),
        new KiloAdapter(),
        new CopilotCliAdapter(),
        new PiAdapter(),
        new CodexAdapter(),
        new ClaudeCodeAdapter(),
        new JunieAdapter()
    ];

    [Test]
    public async Task Shipped_adapters_declare_expected_model_requirements()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();

        Dictionary<string, bool> expected = new(StringComparer.Ordinal)
        {
            ["OpenCode"] = true,
            ["OpenCode Desktop"] = true,
            ["Kilo"] = true,
            ["GitHub Copilot CLI"] = true,
            ["Pi"] = false,
            ["Codex CLI"] = true,
            ["Claude Code"] = false,
            ["JetBrains Junie CLI"] = true
        };

        string[] names = [.. shipped.Select(adapter => adapter.Metadata.Name)];

        await Assert.That(names.Length).IsEqualTo(expected.Count);
        foreach (string name in expected.Keys)
        {
            await Assert.That(names.Contains(name)).IsTrue();
        }

        // RequiresModel is a non-nullable bool, so "no declaration" is
        // compile-time unrepresentable; this pins the per-harness values so
        // an adapter flip fails the gate.
        foreach (IHarnessAdapter adapter in shipped)
        {
            await Assert.That(adapter.Metadata.RequiresModel)
                .IsEqualTo(expected[adapter.Metadata.Name]);
        }
    }

    [Test]
    public async Task Shipped_adapters_declare_expected_non_interactive_support()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();

        // The -p/--print capability map: the seven harnesses whose one-shot
        // spelling is researched and implemented (claude -p, opencode run,
        // kilo run, codex exec, copilot -p, pi -p, junie --task), and the one
        // that has none - the GUI app has no CLI one-shot mode, so it must
        // refuse rather than guess at argv.
        Dictionary<string, bool> expected = new(StringComparer.Ordinal)
        {
            ["OpenCode"] = true,
            ["OpenCode Desktop"] = false,
            ["Kilo"] = true,
            ["GitHub Copilot CLI"] = true,
            ["Pi"] = true,
            ["Codex CLI"] = true,
            ["Claude Code"] = true,
            ["JetBrains Junie CLI"] = true
        };

        foreach (IHarnessAdapter adapter in shipped)
        {
            await Assert.That(adapter is INonInteractiveLaunchAdapter)
                .IsEqualTo(expected[adapter.Metadata.Name]);
        }
    }

    [Test]
    public async Task Shipped_adapters_declare_unique_command_names()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();

        // A duplicate command name would make `launch <token>` resolve to
        // whichever adapter happens to be first in Program.cs's list, which is
        // a silent wrong-harness launch rather than a visible failure.
        string[] commandNames = [.. shipped.Select(a => a.Metadata.CommandName)];

        await Assert.That(commandNames.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            .IsEqualTo(commandNames.Length);
    }

    [Test]
    public async Task Shipped_adapters_resolve_their_own_command_names()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();

        // The property the help text depends on: every token the launcher
        // advertises must actually resolve. This is the check that would have
        // caught the original defect, where help advertised "copilot" and
        // lookup only matched "GitHub Copilot CLI".
        foreach (IHarnessAdapter adapter in shipped)
        {
            Result<IHarnessAdapter> resolved = HarnessLookup.TryResolve(shipped, adapter.Metadata.CommandName);
            await Assert.That(resolved.Success).IsTrue();
            await Assert.That(resolved.Value).IsSameReferenceAs(adapter);
        }
    }

    [Test]
    public async Task Copilot_resolves_its_command_name_but_not_its_display_name()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();

        // Compare against the instance inside `shipped`, not a fresh
        // construction: TryResolve hands back the registered adapter, so
        // reference identity is the thing under test.
        CopilotCliAdapter copilot = shipped.OfType<CopilotCliAdapter>().Single();

        // Display name is a label, not a token. `launch "GitHub Copilot CLI"`
        // failing is the intended contract, not an oversight.
        await Assert.That(HarnessLookup.TryResolve(shipped, "copilot").Value).IsSameReferenceAs(copilot);
        await Assert.That(HarnessLookup.TryResolve(shipped, "COPILOT").Value).IsSameReferenceAs(copilot);
        await Assert.That(HarnessLookup.TryResolve(shipped, "github-copilot-cli").Value)
            .IsSameReferenceAs(copilot);
        await Assert.That(HarnessLookup.TryResolve(shipped, "GitHub Copilot CLI").Success).IsFalse();
    }

    [Test]
    public async Task Junie_resolves_its_command_name_and_alias_but_not_its_display_name()
    {
        IHarnessAdapter[] shipped = ShippedAdapters();
        JunieAdapter junie = shipped.OfType<JunieAdapter>().Single();

        await Assert.That(HarnessLookup.TryResolve(shipped, "junie").Value).IsSameReferenceAs(junie);
        await Assert.That(HarnessLookup.TryResolve(shipped, "JUNIE").Value).IsSameReferenceAs(junie);
        await Assert.That(HarnessLookup.TryResolve(shipped, "junie-cli").Value).IsSameReferenceAs(junie);
        await Assert.That(HarnessLookup.TryResolve(shipped, "JetBrains Junie CLI").Success).IsFalse();
    }
}