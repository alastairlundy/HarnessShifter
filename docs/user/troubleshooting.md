# Troubleshooting

Start with the [exit code table](../../README.md#exit-codes). Several refusals share a code with other failures, so read the stderr message as well. The sections below group the common failures by what you see.

## `launch` says the harness is missing, but I installed it

CLI harnesses are found through a `PATH` lookup. Run the harness binary by its own name, for example `opencode --version` or `copilot --version`, from the same shell you use to launch. A harness installed outside `PATH` looks absent and `launch` exits 4 with the install hint.

GUI harnesses are checked on `PATH` first, then in conventional install locations: `Program Files` on Windows, `/Applications` on macOS, and `/usr/bin` on Linux. A portable install in another folder looks missing. See [Harnesses](harnesses.md) for the full list and each harness's binary name.

## A launch exits 3

The stderr message names the reason. Check these in order:

- The harness identifier is one of the values in [Harnesses](harnesses.md). A near miss gets a suggestion for the correct identifier. Display names are not accepted as input.
- The harness supports the protocol you passed. Each harness's supported protocols are listed in the harness table.
- The model is listed when the provider has a non-empty model catalog. A complete `--endpoint URL --protocol PROTOCOL` pair bypasses that guard for one launch. See [Provider models](configuration.md#provider-models).
- The reasoning level is accepted for that harness and model. Codex `ultra` needs an OpenAI-attributed model and Claude Code `ultracode` needs an Anthropic-attributed one. Levels the catalog cannot decide either way get a warning and launch anyway. See [Reasoning levels](launch.md#reasoning-levels).

## A launch exits 4

The harness is known but was not found, or a GUI launch was stopped. For a GUI app that is already open, `launch` asks `Proceed anyway? [y/N]`; declining writes nothing and exits 4. A piped stdin gets the same result, since nobody can answer the prompt. Pass `--confirm-running` to assert the answer yourself. The same code also covers a provider whose key or overrides cannot be carried by the harness's declared configuration support.

`--confirm-running` against a CLI harness is a usage error (exit 2), since CLI harnesses have no running instance to confirm.

## An interactive launch exits 13

Interactive CLI launches need a real terminal on stdin and stdout. A piped or redirected stream would give the harness handles nobody can read, so the launch refuses. Run it from a terminal, or use `-p`/`--print` for a one-shot run. See [One-shot runs](launch.md#one-shot-runs).

## Codex requests fail with `Missing environment variable: HARNESS_SHIFTER_API_KEY`

Codex's TUI attaches to a shared app-server daemon that keeps the environment it was spawned with. An interactive launch stops that daemon before the TUI starts, so the fresh daemon inherits this launch's key. If requests still fail, use a `-p`/`--print` launch: `codex exec` runs in its own process and never consults the daemon. The key comes from the saved provider entry; there is no per-launch key. See [What `--persist config` does](launch.md#what---persist-config-does).

## A Junie launch exits 6

`junie` needs a model because the launcher writes it into the custom model profile. A launch with no `--model` and no provider default model refuses with exit code 6 and the message `Refusing to launch junie: no model was specified. Pass --model <model>, or set a provider default model before launching Junie.` Pass `--model` or set the provider's default model. Other harnesses that require a model still print a warning and launch anyway. See [Junie model profile](configuration.md#junie-model-profile).

## Junie's profile shows an API-key placeholder

The launcher writes `${HARNESS_SHIFTER_API_KEY}` into `$JUNIE_HOME/models/harness-shifter.json` when the launch has a key, and passes the real key to the `junie` process through the `HARNESS_SHIFTER_API_KEY` environment variable. The literal key is never written into the profile. A keyless launch omits the `apiKey` field entirely. If Junie reports a missing key or authentication failure, check that the provider has a saved key (`config show`, `provider list`) and that the `junie` child process receives `HARNESS_SHIFTER_API_KEY`; `--clean-env` keeps it because the launch supplies it. See [Junie model profile](configuration.md#junie-model-profile).

## A launch exits 8

The launcher reads the `defaultProvider` pointer strictly and never falls back to the first saved entry. Run `config show` and `provider list` to see the pointer and the saved names, then fix it with `config set defaultProvider <name>`. The same code covers an unknown `--provider` name. See [Choosing a provider](launch.md#choosing-a-provider).

## A launch exits 10

Your `~/.codex/config.toml` already contains a `model_providers.harness-shifter` block. The launcher leaves user-authored blocks alone and refuses the launch rather than overwrite one. Rename the block or point `CODEX_HOME` elsewhere. A block left behind by the 0.1.2 rename is orphaned rather than colliding; delete it manually.

## A launch exits 14

A bare model name matched several Harness-side providers in the models.dev catalog, and the launch had no terminal for the picker or ran with `--non-interactive`. Re-run with one of the qualified `provider/model` references printed in the message. Pi has its own catalog and can be ambiguous even when your saved Provider is not; see [Known harness quirks](configuration.md#models-and-provider-disambiguation).

## A launch exits 7

A credential-store call failed, the settings file could not be written, or the launch flow hit an unexpected fault. Messages from the unexpected path start with `Launch failed:`. Check stderr before treating it as a config restore bug. A restore failure is the case that code was named for, but it is not the only producer.

## A launch exits 2

Common causes are an incomplete `--endpoint`/`--protocol` pair, a URL outside the accepted set (an `http://` endpoint whose host is not localhost or an IP address, credentials embedded in the URL, an over-long URL, or a non-http(s) scheme) or an unknown protocol, an Anthropic base URL that already ends in `/v1` or `/messages`, `-p` against a harness with no one-shot mode or with no prompt, `--confirm-running` against a CLI harness, and an unknown or read-only `config` key. Pass the pair together. The launcher also refuses a stored or per-model endpoint outside the set at launch. [Endpoint conventions](configuration.md#endpoint-conventions) covers endpoint shapes and the accepted set.

## A launch exits 9

The settings file's `schemaVersion` is missing, malformed, or newer than this build. The loader leaves the file untouched. Use a build that understands the file, or restore an older settings file.

## The wizard stops before the harness starts

The wizard uses the same exit statuses as a direct launch: 0 when you cancel, 3 when no installed harness speaks the chosen protocol, 4 when nothing is installed, 8 for a default-provider pointer problem, and 7 for a credential-store failure. Exit status alone does not tell you which entry point ran. See [The wizard](launch.md#the-wizard).

## The installer or first launch is blocked

Nothing ships signed. Windows SmartScreen shows "Windows protected your PC" on first launch; click More info, then Run anyway. macOS Gatekeeper shows a "cannot verify" dialog for browser-downloaded binaries; open System Settings > Privacy & Security and click Open Anyway for `harness-shifter`. Debian and RPM packages warn about the missing signature. All of this is expected, and every new release repeats the prompts. Download from this project's GitHub Releases page. See [Install](install.md).

## The x64 binary prints a CPU instruction-set error

The x64 builds need an `x86-64-v2`-capable CPU. On older hardware or a VM without that baseline, `harness-shifter` will not start. Use the last release built on .NET 10, or an ARM64 build on ARM64 hardware. See [CPU requirements](install.md#cpu-requirements-x64).

## `update check` exits 12

The check could not reach the releases endpoint, got an HTTP error, or received a response it could not parse. Checks are throttled to one network call per 10 minutes; a check inside the cooldown prints the remaining time and exits 0. Pass `--force` to bypass the window. See [Update check](launch.md#update-check).

## A provider has no key, or a key operation fails

A keyless provider is valid. `provider add` leaves the entry keyless if you decline the hidden prompt, press Enter at it, or pipe input to stdin. Save a key later with `provider set-key`. `--key` puts the secret in your shell history; `--key-env VAR` reads it from a named variable at invocation instead. Credential-store failures exit 7 and write nothing. See [Providers](configuration.md#providers).

## The session service is still running

A provider with `sessionHeader` starts the `hshifter-sessionid-manager` loopback service if none is running. The launcher reuses it while healthy, leaves it running, and never stops it. Stop it yourself when you no longer need it. The port is set in `hshifter-sessionid-manager.json` in the HarnessShifter config directory. No harness sends requests to the service in this pre-release. See [Typed keys](configuration.md#typed-keys).