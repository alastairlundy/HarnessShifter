# Out of scope: standing refusals

Proposed, considered, and deliberately rejected behaviors for the `harness-shifter` launcher. Do not re-propose any of these without a new decision; each was a considered rejection, not an oversight. (The dated decisions behind them are preserved in git history; this file preserves the refusals, not the process.)

## Credentials

- **Per-launch API-key overrides** (`--key` on `launch`, a per-launch key env var, env-var passthrough). Keys come only from the resolved provider entry's credential-store record. Rejected: argv/shell-history and process-listing secret exposure, masked config mistakes, and an undocumented contract surface. To use a different key, save it on a provider entry via the top-level `provider add` and `provider set-key` verbs.
- **Dummy/placeholder API keys.** When no key is saved the launcher omits the credential rather than inventing a placeholder; injection happens only when a key was saved.

## Settings

- **Settings-tracked persistence** (remembering which writes to keep in the settings file instead of marking the backups). Persistence uses backup markers that self-heal skips for `--persist config` writes; settings-tracked state was rejected for atomicity, locality, and settings-independence.
- **Hand-edited settings files as a supported workflow.** Provider entries are managed by the top-level `provider add|list|remove` verbs and the credential verbs `provider set-key|clear-key`, which route keys into the platform credential store instead of plaintext JSON; a hand edit that dangles the `defaultProvider` pointer is an error pointing at `config set defaultProvider`.
- **Auto-promotion or first-entry fallback when the default pointer dangles.** Launches read the default pointer strictly: no inference, no silent fallback.

## Launch

- **Endpoint probing is unimplemented, not refused (November 2026).** Probing is no longer a standing refusal; nothing probes an endpoint today, so guidance comes from the wizard's per-protocol endpoint hint and static URL inspection. Claude Code's adapter removes a duplicated trailing `/v1/messages` or `/v1` before spawn, and the flow refuses an Anthropic base whose path still ends in `/messages`; neither reads the network. Implementing a probe is a separate explicit design decision: where it runs, whether it warns or auto-configures, and its effect on the exit-code contract must all be decided first. The declared-protocol requirement and the `--endpoint`/`--protocol` pairing rule remain in force until then.
- **Launcher-owned environment mutation** for harness configuration (snapshotting/restoring the launcher process's own environment). Harness env-var configuration applies to the spawned process only; nothing in the launcher process is ever mutated, so there is nothing to restore.

## Adapters

- **Derived or adoptable Codex provider ids.** The launcher writes exactly `[model_providers.harness-shifter]`. Per-provider derived ids accumulate launcher blocks in user config and complicate restore; "adopting" (overwriting) a user-authored provider block is the lasting damage the launcher exists to avoid. A pre-existing block with the reserved id refuses the launch before any write.
- **Junie Local management.** The launcher does not install, start, stop, or probe the Junie Local engine, manage Junie Local profiles, special-case its local server port or local model IDs, or handle local models. It reads, writes, backs up, and restores only the reserved `harness-shifter.json` custom model profile. A user-configured Provider whose endpoint points at a local OpenAI-compatible server remains an ordinary Provider endpoint, and manual model switching inside Junie stays Junie's own behavior.

## CLI surface

- **Short flags are accepted on a case-by-case basis.** There is no blanket refusal: `-m` (model), `-p` (print), and `-r` (reasoning) ship.
- **A second `--version` option on the root command.** `RootCommand` ships a standard `--version`; its built-in symbol wins the token, so a duplicate option silently never runs. The built-in option's action is re-pointed at the Launcher assembly instead, so the flag reports this build's identity whichever host parsed the command.
- **Additional `--persist` value types** beyond `config`, `model`, and `reasoning`. The family is deliberately closed rather than left open; any future expansion is a new decision, not a silent enum extension.
- **Provider-selection persistence.** A `--provider` launch persists nothing about its selection; changing the default provider is `config set defaultProvider`'s job, keeping one verb per settings mutation.
- **A `provider switch` verb.** The default pointer has exactly one write path, `config set defaultProvider <name>` (name validation, confirmation output, exit 8 on an unresolvable name). `provider switch` duplicated that mutation and was removed before the first release. Re-adding a second pointer-write path is a new decision.

## Wizard

- **A settings-writing wizard.** The wizard never writes settings; it bootstraps a working launch for the current invocation only. Defaults are saved exclusively through `config` verbs or explicit `--persist` flags on non-interactive launches.

## Testing

- **xUnit/NUnit.** Tests are TUnit (native Microsoft Testing.Platform), chosen deliberately over an xUnit v3 recommendation for its runner features.
- **Real-harness integration tests in the main gate.** Fakes-only by design to avoid networked-agent flakiness; the integration matrix stays a separate deferred suite until adapter contract drift justifies it.

## Packaging

- **NuGet/dotnet-tool distribution.** A standing refusal. `.nupkg` output and NuGet publishing are explicitly disabled in `dotnet-releaser.toml`. Releases ship per-OS `harness-shifter-<rid>` archives (zip on Windows, tar.gz elsewhere) plus `.deb` and `.rpm` packages for the Linux RIDs.
- **Package signing.** `.deb`/`.rpm` ship unsigned. Signing is refused, not deferred, so no GPG or other signing key material exists in the pipeline and installers warn about the missing signature. Reintroducing signing is a new decision that must also state its key-management and secrets posture.
- **Third-party repository writes: WinGet manifest PRs are the one exception.** The release process may create or update manifest pull requests (PRs) to `microsoft/winget-pkgs`, and that is the only third-party repository write permitted anywhere in the pipeline. Installer binaries stay hosted on this repository's releases; every other third-party repository write stays refused. (The OpenSSF Scorecard workflow publishes scan results to the OpenSSF API and uploads SARIF to code scanning. It writes no repository content and creates no third-party repository activity.)
- **Homebrew and Scoop channels.** Explicitly disabled in `dotnet-releaser.toml`, including Homebrew's auto-tap-repository creation. No release step may create or write to any GitHub repository other than this one; the WinGet manifest PR carve-out above is the sole exception. macOS users install from tar.gz and Windows users from the MSI or zip. Adding any package-manager channel later is a new decision that must state its repository-ownership and permission model.
- **Coveralls / code-coverage upload.** Not configured. The pipeline includes no coverage reporting service, and the CI gate runs no coverage tooling.
- **A separately published adapters package.** Adapters stay inside the Core project until community-authored harnesses arrive; the descriptor-based adapter option remains open for that future.
