# Changelog

All notable changes to HarnessShifter are documented in this file.

The format follows [Keep a Changelog 1.1.0](https://keepachangelog.com/en/1.1.0/) and version headings follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html) in release-tag form (`0.1.0`). The heading matches the git tag the publish workflow asserts against the project's pinned version. Nothing enforces this format automatically. Release notes are written by hand when the maintainer creates the draft release, and the same curation writes the matching entry below. The GitHub release page and this file therefore cannot drift apart. Generated changelogs are not used.

## [0.1.3]

### Added

- A Session Proxy engages when a provider has a `sessionHeader`. The launch sends the harness's API traffic through a local proxy on `127.0.0.1`, prints `Session proxy: {base URL} -> {real endpoint}` on stderr, and forwards each request to the configured endpoint. The proxy obtains a session identifier from the session service when the request carries none it recognises and adds it under the configured header name; an unreachable service never blocks a request. Launches reuse a matching proxy and never stop one. Providers without a `sessionHeader` launch as before.
- `session-proxy start --endpoint URL --protocol PROTOCOL --header NAME` runs a standalone proxy on a free loopback port and waits for it to exit. `session-proxy stop [targetEndpoint]` stops every running proxy or only the one whose real endpoint matches exactly, and exits 0 with a message when nothing matches. A manually started proxy has no idle window and does not start the session service.

### Changed

- Codex print launches use `codex exec --effort <level>` on Codex 0.180.0 and newer, chosen by probing `codex --version`; older versions keep the `-c model_reasoning_effort=<level>` override instead of failing on the unknown flag. Interactive launches retain `-c` because the interactive command has no `--effort` option.

## [0.1.2] - 2026-12-13

### Added

- One-shot non-interactive mode via `-p`/`--print` for harnesses that implement it (claude-code, opencode, kilo, copilot, codex, pi). A prompt comes from the flag value or stdin; GUI harnesses refuse.
- Reasoning levels pass through to the harness. `--reasoning LEVEL` (`-r LEVEL`) wins over the saved `defaultReasoningLevel`, which wins over the harness's own default. `--persist reasoning` saves the per-run level as the global default (a launch with no `--reasoning` writes nothing), and `config set defaultReasoningLevel <level>` writes the same default directly. The wizard asks for a level after the model step on harnesses that can take one interactively, offering only levels the launch validator would accept plus a manual entry. Each harness gets it through its own flag (`--effort` Claude Code, `-c model_reasoning_effort=<level>` Codex, `--reasoning-effort` Copilot CLI, `--thinking` Pi, `--variant` Kilo/OpenCode one-shot). A harness with no launch-time knob in the selected mode warns and launches without the level.
- Before spawning, when the harness has a launch-time mechanism, the launcher checks the level against the effort values models.dev lists for the resolved model. It accepts a listed level and refuses an empty level or one the catalog disproves with exit 3. If the catalog cannot decide (no effort values, a cold cache, or a failed fetch), it warns on stderr and launches anyway. Codex `ultra` and Claude Code `ultracode` are accepted only on models the catalog attributes to OpenAI and Anthropic, and are refused when attribution cannot be established. Codex `max` counts as the harness Max mode on OpenAI-attributed models, and as a model level on any model listing `max`. Attribution follows the model's canonical id, so an OpenAI model served through Azure or Bedrock still counts.
- The config command gains `clear`, `reset`, and `path`. `config clear` removes a saved default without touching provider entries: `defaultReasoningLevel` is global, while `defaultModel` takes an optional provider and without one clears every provider's default. Unknown keys exit 2 and unknown providers exit 8. `config reset` asks for confirmation on an interactive terminal, then wipes every saved provider, default, and stored key; with no terminal it exits 2 and points at `--yes`. A settings write or credential-store failure is reported on stderr and exits 7. `config path` prints the settings file's absolute path as one line and writes nothing.
- `provider add` and `provider set-key` accept `--key-env VAR` to read the API key from that variable in the launcher's own environment at invocation, so the secret never enters shell history; the settings file still stores only the opaque `harness-shifter-key:` reference. Passing both flags together, or naming a variable that is unset or empty, exits 2 and writes nothing.
- Saved models can carry their own endpoint. `provider model add <provider> <name> --endpoint URL` stores an override for that model, so one provider entry can serve different gateway endpoints per model. At launch the stored endpoint applies unless a complete `--endpoint`/`--protocol` pair is passed, which replaces both and ignores the override; the wizard follows the same precedence. `provider model list` now prints each entry's protocol and endpoint.
- The launcher disambiguates bare `-m`/`--model` names at the launch handoff. Using a local models.dev catalog snapshot, it sends the harness a qualified `provider/model` reference when exactly one harness-side provider matches. Several matches open a picker on a terminal; with no terminal, or with `--non-interactive`, the launch refuses with exit 14 and prints the references to re-run with. No match passes the name through with a warning, and an unavailable catalog does the same with a notice instead of failing the launch. A qualified reference also matches a saved entry through its bare name. Qualification runs only for harnesses that resolve model references in their own catalog, today `pi`.
- The launcher caches the disambiguation snapshot in the per-OS cache directory, refreshes it when it is older than an hour, and fetches it at most once per launch. A slash-bearing reference only passes through as provider-qualified when its first segment names a catalog provider. Otherwise the launcher counts matching providers exactly as it does for a bare name, because model IDs themselves contain slashes and several providers list the same one.
- `--clean-env` opts into the Environment Variable Scrub. The spawned harness process loses the ambient `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, and `ZAI_API_KEY` variables, which otherwise authenticate extra harness-side providers and widen model ambiguity. The launcher never scrubs its own environment, and the resolved provider's key still reaches the child, so the chosen provider stays authenticated.
- A provider entry can name a session header (`config set providers.<name>.sessionHeader <header>`; an empty value unsets it). At launch the launcher starts the loopback session service if needed, reuses it while healthy, and prints its base URL and the header name on stderr, warning and continuing without it if the stored header is invalid or the service cannot start. The service mints session identifiers for conversations and auxiliary requests and supports session listing, metadata, and deletion. It reads `hshifter-sessionid-manager.json` from the config directory, with its evidence log off by default. No harness sends the header yet.

### Changed

- Settings store protocols by name (`openai-chat`, `openai-responses`, `anthropic`) instead of enum ordinals. Protocol input is case insensitive across launch flags, config writes, the wizard, and hand-edited settings; canonical lowercase spelling is written back on save. Numeric values from earlier builds still load.
- **Breaking:** the project is renamed to HarnessShifter and the executable to `harness-shifter`. The per-OS config directory, settings file name, key-file name, OS credential-store identifiers, the Codex provider block id and its credential env var all changed with the brand. Installs upgrading from 0.1.1 must re-add their providers and API keys, and remove any orphaned pre-rename Codex provider block from `~/.codex/config.toml`; no automatic migration is shipped.
- The at-rest key reference prefix is now `harness-shifter-key:` instead of the pre-rename `hgkey:`. Old references stay readable, so saved keys keep working: loading settings rewrites them to the new spelling, and the Windows credential-store file migrates its entry keys on first use. A current-prefix entry wins if both spellings exist.
- Availability is now three states (found, absent, unknown) instead of yes/no. A probe that could not run (spawn failure, cancelled launch, missing `which`) used to collapse into "not installed" and could refuse an installed harness. A failed check now refuses with the harness, cause, and detection command, carries no install hint, and is annotated `(check failed)` in the wizard.
- Where a harness is reported as not installed, the message now carries the PATH caveat: the probe sees only this process's PATH, so a harness installed elsewhere is indistinguishable from one that was never installed.
- The wizard renders state on its choices: an uninstalled harness is red, protocol-incompatible harnesses and models carry an orange `incompatible: <protocols>` annotation, and incompatible models are marked rather than dropped. Codex and Claude Code now show as "Codex CLI" and "Claude Code" in the wizard and launcher messages; their command identifiers still work as input.
- Release binaries are now Native AOT. Every shipped archive and installer carries a single self-contained executable of about 10 MB per platform, where 0.1.1 shipped roughly 80 MB.
- The launcher and its supporting projects now target .NET 11 instead of .NET 10. The Native AOT release binaries are built against the new runtime.

### Fixed

- An interactive `codex` launch now stops codex's shared app-server daemon before the TUI starts, whose environment is frozen at spawn and never received the launch's API key (`Missing environment variable: HARNESS_SHIFTER_API_KEY`). The TUI now starts a fresh daemon inheriting the launch environment; `-p`/`--print` launches were unaffected.
- Interactive TUI launches no longer paint into a hidden console on Windows: the child shares the launcher's console window, so TUIs render visibly instead of leaving a bare caret. Shell execution stays off, so launch environment variables (base URLs and keys) still reach the child.
- An interactive terminal launch now refuses with exit 13 when stdin or stdout is redirected or piped, instead of handing the child handles nobody can read. Pass `-p`/`--print "<prompt>"` for a one-shot non-interactive run.
- The `/responses` path segment is stripped only for harnesses that append it themselves, so an endpoint that already ends in `/responses` is not doubled for the OpenAI Chat Completions and Anthropic paths.
- Windows-only spawn failures are gone. Any process the launcher started (a harness, or the `where`/`which` availability probe) could intermittently fail with `Win32Exception: Access is denied`, surfacing as an exit-7 `Launch failed:` error, a wrong install-hint refusal, or a stale-daemon `Missing environment variable: HARNESS_SHIFTER_API_KEY` on interactive `codex` launches. The cause was CliInvoke pinning children to CPUs 0-15 from its start hook; CliInvoke 3.2.0 treats a setter failure during the exit transition as benign, so the dependency is bumped to it. The bump also clears the intermittent Windows CI flake from the same cause.
- The wizard's protocol gates no longer abort or loop when a stored model carries its own protocol: a stored model's protocol outranks the provider default, the harness-step gate yields when a stored model can supply the protocol, and the wizard re-verifies the protocol after the model step. It used to abort with exit 3 despite a compatible installed harness, and retries could bounce between the gates forever.
- The wizard escapes the endpoint and model name before drawing its session line, so a bracket-bearing value such as an IPv6 literal no longer crashes the prompt.
- Claude Code launches no longer refuse a gateway model the saved list does not contain. The launcher waives the unlisted-model guard for claude-code. With a model set, the launch disables Claude Code's assumed one-million-token context-window enforcement, so the harness compacts only after the API rejects the conversation.
- Kilo launches register the chosen model in the session's inline config and pass Kilo's `provider_id/model_id` reference on `--model`, mapping Chat Completions to Kilo's `openai-compatible` provider id. Without this, Kilo rejected the model (`Model not found`) or targeted the Responses-API provider.
- OpenCode launches pass `--standalone` in both one-shot and interactive mode, so the inline config content carrying the endpoint, key, and model applies to the session.
- Claude Code launches no longer send a duplicated `/v1/messages` path. The adapter strips a trailing `/v1/messages` or `/v1` from the base before setting `ANTHROPIC_BASE_URL`, and refuses a base still ending in `/messages` after that removal with exit 2. Both steps are static URL inspection; nothing is probed.
- OpenCode Chat Completions launches no longer go out through opencode's Responses API. The inline session config uses opencode's V2 `providers`/`package` shape and pins the runtime package per protocol (`openai-compatible` for chat, `openai/responses` for Responses, `anthropic` for Messages). Both OpenAI protocols previously registered the built-in `openai` provider, sending chat-configured requests to `{baseURL}/responses` (HTTP 404 on chat-only gateways).
- OpenCode launches against an opencode.ai service root no longer request missing paths. The launcher expands `https://opencode.ai/inference[/go]` to `/openai/v1` for the OpenAI protocols and `/anthropic/v1` for Anthropic, dropping a trailing `/messages` that OpenCode's Anthropic runtime appends itself. The Anthropic endpoint-shape guard applies the same normalisation, so a legitimate `/v1` base is no longer refused as a Claude Code duplicate.
- The codex config block the launcher writes for a custom endpoint now sets `requires_openai_auth = false`, and codex no longer demands OpenAI authentication against a gateway. `codex exec` one-shot launches also pass `--skip-git-repo-check`, so they run outside a git repository.

[0.1.3]: https://github.com/alastairlundy/harness-shifter/compare/0.1.2...HEAD
[0.1.2]: https://github.com/alastairlundy/harness-shifter/compare/0.1.1...HEAD

## [0.1.1] - 2026-11-20

### Added

- The Windows MSI installer now adds its install directory to PATH for both scopes: the machine PATH on per-machine installs, the invoking user's PATH on per-user installs. The existing PATH is extended, never replaced, and uninstalling removes the entry. Already-open terminals need to be restarted to pick up the change.
- The wizard asks for the protocol before the endpoint URL when adding a fresh provider, so the endpoint prompt can match its hint to the protocol: OpenAI-style bases keep `/v1`, Anthropic-style bases omit it because Claude Code appends `/v1/messages` itself.
- A new "Endpoint conventions" section in the README documents the per-protocol `/v1` placement, the pass-through-unchanged policy, and the model-list request shape.

### Fixed

- The wizard no longer crashes with `Could not find color or style add` once any provider is configured: provider names read from settings and the literal `[add new provider]` choice are escaped before Spectre renders them as markup.
- Model-list requests keep the configured endpoint's base path and query. A base such as `https://host/my-gateway?x=1` now fetches `https://host/my-gateway/models?x=1` instead of discarding the prefix; a trailing `/models` segment is never doubled, a bare origin still fetches `/v1/models`, and a scheme-relative `//` path can no longer swap the host.
- The launch path's trailing-slash trim now touches only the URL's path portion, so a query ending in `/` survives intact.
- The wizard endpoint step and the saved-provider picker validate typed and stored base URLs as absolute http(s) URLs, refusing with a proper message instead of throwing `UriFormatException`.
- Release archives keep the documented `harness-shifter-<rid>.<ext>` names instead of carrying a `HarnessShifter.<version>.` segment.

[0.1.1]: https://github.com/alastairlundy/harness-shifter/releases/tag/0.1.1

## [0.1.0] - 2026-11-20

### Added

- Initial public release of the `harness-shifter` launcher.

[0.1.0]: https://github.com/alastairlundy/harness-shifter/releases/tag/0.1.0
