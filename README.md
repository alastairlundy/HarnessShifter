# HarnessShifter

<div align="center">

[![CI](https://img.shields.io/github/actions/workflow/status/alastairlundy/HarnessShifter/ci.yml?branch=main&label=CI&style=flat-square)](https://github.com/alastairlundy/HarnessShifter/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MPL--2.0-blue.svg?style=flat-square)](https://www.mozilla.org/en-US/MPL/2.0/)
[![Latest release](https://img.shields.io/github/v/release/alastairlundy/HarnessShifter?style=flat-square)](https://github.com/alastairlundy/HarnessShifter/releases)
[![Downloads (latest release)](https://img.shields.io/github/downloads/alastairlundy/HarnessShifter/total?style=flat-square)](https://github.com/alastairlundy/HarnessShifter/releases)

</div>

HarnessShifter is a command-line launcher for agent harnesses. Point it at an OpenAI- or Anthropic-compatible endpoint, name the harness to run, and it starts that harness against your endpoint. Credentials live outside the settings file: in your OS credential store on macOS and Linux, and in a DPAPI-encrypted file on Windows. See [PRIVACY.md](PRIVACY.md) for the project's privacy policy.

## Quick start

1. Install `harness-shifter` from [GitHub Releases](https://github.com/alastairlundy/HarnessShifter/releases). See [Install](docs/user/install.md) for installers, archives, and the warnings unsigned binaries trigger.
2. Install one of the [supported harnesses](docs/user/harnesses.md). HarnessShifter does not bundle them.
3. Save a provider and make it the default:

   ```bash
   harness-shifter provider add my-provider --endpoint https://api.example.com/v1 --protocol openai-chat
   harness-shifter config set defaultProvider my-provider
   ```

4. Launch a harness:

   ```bash
   harness-shifter launch opencode
   ```

Running `harness-shifter` with no arguments opens the interactive wizard instead.

## Documentation

- [Install](docs/user/install.md): Windows installers, archives, Linux packages, CPU requirements, and unsigned-binary warnings.
- [Harnesses](docs/user/harnesses.md): supported harnesses, identifiers, detection, and per-harness configuration.
- [Launch](docs/user/launch.md): launch options, one-shot runs, the wizard, reasoning levels, GUI harnesses, and update checks.
- [Configuration](docs/user/configuration.md): config and provider verbs, typed keys, models, endpoints, and where files are stored.
- [Session Proxy](docs/user/session-proxy.md): running a proxy without the launcher, the `start` and `stop` verbs, and where the proxy keeps its state.
- [Troubleshooting](docs/user/troubleshooting.md): what to check for each failure you can see.

Agent-facing design notes live in [docs/agents](docs/agents), including the standing refusals in [out-of-scope.md](docs/agents/out-of-scope.md).

## Exit codes

| Code | Name | Meaning |
|------|------|---------|
| 0 | Ok | Command succeeded. For `launch`, the harness process itself exited 0. For a detached GUI launch (`--persist config`), the app was handed off successfully and there is no exit status to wait for |
| 2 | UsageError | Invalid arguments, an incomplete `--endpoint`/`--protocol` pair or invalid override values, a launch with nothing configured (empty settings and no complete override pair), a `remove` that would break the default pointer or empty the entry list, `--confirm-running` against a CLI harness, which has no running instance to confirm (ConfirmUnsupportedForHarness), or `-p`/`--print` against a harness with no non-interactive mode or with no prompt to run (PrintUnsupportedForHarness, PrintPromptMissing), or an Anthropic base URL that already ends in `/v1` or `/messages` (AnthropicEndpointShape, which the harness would append itself) |
| 3 | UnknownAgent | Unrecognized harness identifier, a protocol the chosen harness doesn't support, a launch whose effective model is not listed in a provider's non-empty catalog (UnlistedModel), or a reasoning level proven wrong for the harness and model (InvalidReasoningLevel: empty, outside the catalog's effort values, or Codex `ultra` on a model not attributed to OpenAI). A near miss prompts a suggestion of the correct identifier or entry name |
| 4 | HarnessUnavailable | The harness is known but not installed or not detectable on `PATH` (for a GUI harness: not found on `PATH` or in the OS's conventional install locations), or a GUI launch stopped because an already-running instance was not confirmed (RunningInstanceUnconfirmed), or because the harness's declared configuration support cannot carry the launch's key or overrides (GuiProviderUnsupported) |
| 5 | EndpointUnreachable | **Reserved.** Declared but never returned; nothing currently probes an endpoint's reachability |
| 6 | RequiredModelMissing | **Reserved.** Declared but never returned; the launcher prints a warning when a harness requires a model but has none, then launches it anyway |
| 7 | ConfigRestoreFailure | Credential-store failure (absent key or store error), a settings file that cannot be written during `config reset`, or an unexpected fault inside the launch flow, including a config restore that fails. Messages from the unexpected path start with `Launch failed:` |
| 8 | UnknownProviderName | `--provider` matched no entry (unknown provider name), the default-provider pointer is set but names no saved entry (DanglingDefaultProvider), or the pointer is empty while saved entries exist (AbsentDefaultProvider, no first-entry fallback) |
| 9 | UnsupportedSettingsSchema | `schemaVersion` is missing, malformed, or newer than this build. Nothing is written |
| 10 | ConfigConflict | A user-authored `model_providers.harness-shifter` block already exists in the codex config |
| 11 | UpdateAvailable | `update check` found a newer release and reports both versions; it downloads, installs, and applies nothing |
| 12 | CheckFailed | `update check` could not complete: a network failure, an HTTP error from the releases endpoint, or a response it cannot parse |
| 13 | TerminalRequired | An interactive CLI launch with no terminal on stdin or stdout (piped or redirected): the harness would render into handles nobody can read. Run from a real terminal, or pass `-p`/`--print` for a one-shot run |
| 14 | AmbiguousModel | A bare model name matched several Harness-side providers in the models.dev catalog on a non-interactive launch (`--non-interactive`, or no terminal on stdin and stdout). The message lists the qualified references and points at [Models and provider disambiguation](docs/user/configuration.md#models-and-provider-disambiguation) |

Exit codes 5 and 6 are reserved and won't appear in this release. The enum keeps them so that a future build can claim those numbers without renumbering anything documented here. New exit codes are appended only. On a launch, the harness process's own exit status is passed through unchanged, so a number the harness itself returns can coincide with any code above.

The three GUI refusals are producers of the existing numbers above, not new codes: RunningInstanceUnconfirmed and GuiProviderUnsupported exit 4 like every other unavailable-harness stop, and ConfirmUnsupportedForHarness exits 2 like every other usage error. Scripts that need to tell those stops apart should read the stderr message, which names the reason. The exit code alone cannot.

## Privacy

See [PRIVACY.md](PRIVACY.md) for the full privacy policy: what the program stores locally, what it sends to GitHub and to the endpoint you configure, and how to exercise your rights or delete your data.

## License

[Mozilla Public License 2.0](https://www.mozilla.org/en-US/MPL/2.0/).