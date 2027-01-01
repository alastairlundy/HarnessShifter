# Launch

```bash
harness-shifter launch [HARNESS] [options]
```

| Option | Effect |
|--------|--------|
| `--provider NAME` | Launch against a saved provider entry instead of the default one |
| `--endpoint URL --protocol PROTOCOL` | Override the endpoint and protocol of the selected entry |
| `--model MODEL`, `-m MODEL` | Override the model for this launch only |
| `--reasoning LEVEL`, `-r LEVEL` | Override the reasoning level for this launch (see [Reasoning levels](#reasoning-levels)) |
| `--persist config` | Keep the codex `config.toml` or junie model-profile edit instead of restoring the original on exit; for a GUI harness, also switches the launch to fire-and-forget mode |
| `--persist model` | Save this launch's model as the entry's default for later launches |
| `--persist reasoning` | Save a per-run `--reasoning` level as the global default for later launches |
| `--confirm-running` | Assert that launching while the harness's app is already running was confirmed, skipping the prompt (GUI harnesses; see [Launching a GUI harness](#launching-a-gui-harness)) |
| `-p PROMPT`, `--print PROMPT` | Run the harness non-interactively with a prompt instead of an interactive session; `-p` with no value reads the prompt from stdin (see [One-shot runs](#one-shot-runs)) |
| `--non-interactive` | Never prompt for an ambiguous model; refuse with the matching references instead |
| `--clean-env` | Environment Variable Scrub: remove ambient curated API-key environment variables from the launched harness process |

`--endpoint` and `--protocol` only make sense together; either one alone is a parse error. The URL must be within the accepted set: `https://` anywhere, `http://` only for localhost or an IP address, and no credentials in the URL. See [Endpoint conventions](configuration.md#endpoint-conventions) for the full rules. `--persist` accepts any combination of its three values in one token (`--persist config model reasoning`) or comma-separated (`--persist config,model,reasoning`). Bare and qualified `-m` references, the ambiguity picker and refusal, and the Environment Variable Scrub are covered in [Models and provider disambiguation](configuration.md#models-and-provider-disambiguation).

The pair takes precedence over the selected entry's stored endpoint and protocol for that launch. A per-model endpoint override stored against the model you name is ignored too; the flag pair is what the session uses. Without the pair, the effective model's stored endpoint override applies when its entry carries one (see [Provider models](configuration.md#provider-models)); otherwise the entry's own endpoint is used.

By default a CLI harness runs as an **interactive session**: the launcher hands it your terminal, so its interface draws on your screen and reads your keystrokes. That requires a terminal - launching one while stdin or stdout is redirected or piped refuses with exit code 13 instead of rendering into handles nobody can read. See [One-shot runs](#one-shot-runs) for the piped alternative.

## One-shot runs

`-p PROMPT` (or `--print PROMPT`) runs the harness in its own non-interactive mode instead: the prompt goes to the harness's one-shot spelling (`claude -p`, `opencode run`, `kilo run`, `codex exec`, `copilot -p`, `pi -p`, `junie --task=<prompt>`), and the run's output is printed when it finishes. No terminal is needed, so this is the form for scripts and CI:

```bash
harness-shifter launch claude-code -p "summarize the git history"
echo "fix the failing test" | harness-shifter launch claude-code -p
```

`-p` with no value reads the prompt from stdin. Two misuses exit with exit code 2: a harness with no one-shot mode the launcher knows how to drive (the GUI harness), and `-p` with no prompt available - none passed as an argument and none readable from stdin. Everything else about the launch - the provider, key, model, and `--persist` behaviour - is unchanged from an interactive session.

Captured one-shot output is capped per stream (`stdout` and `stderr` independently) at `maxCapturedOutputBytes`: 4 MiB by default, `0` to disable the cap, up to 1 GiB. When a stream is truncated, the launcher prints a notice on stderr. See [maxCapturedOutputBytes](configuration.md#maxcapturedoutputbytes).

## Check the version

```bash
harness-shifter --version
```

`harness-shifter --version` prints your build's version number, for example `0.1.0`, and exits with exit code 0. Quote it when you report a bug. The version never appears in the archive file names, and it has no connection to the settings `schemaVersion` that `config get schemaVersion` reports.

## The wizard

Run `harness-shifter` with no arguments, or `harness-shifter launch` with no harness identifier and no options, and you get the interactive wizard instead. The wizard prompts for the harness, provider, key, and model, in that order.

For the model step it fetches the endpoint's model list (it appends `/models` to your configured path, see [Endpoint conventions](configuration.md#endpoint-conventions)) to fill in your choices, and falls back to free text if that request fails. For a harness that can take a level interactively, it asks for a reasoning level after the model step. It offers the catalog effort values the launch validator would accept for that harness and model, plus any pinned level it would accept (`ultracode` for Claude Code on an Anthropic model, `max`/`ultra` for Codex on an OpenAI one), a `[manual]` entry for anything else, or free text when the catalog has none. The answer is per-run only and is still checked at launch. A value validation refuses is never offered. Nothing it collects gets saved.

Options without a harness are a parse error, not a silently ignored flag. An aborted wizard run exits with the same code the direct `launch` path returns for the equivalent condition: 0 when you cancel, 3 when no installed harness speaks the chosen protocol, 4 when nothing is installed, 8 for a default-provider pointer problem, 7 for a credential-store failure. Exit status alone cannot tell you which entry point you ran.

## Choosing a provider

`--provider NAME` picks a saved entry, and `--endpoint`, `--protocol`, and `--model` each override one field of that entry. Everything else, including the entry's saved key, comes from the entry itself. There is no per-launch key.

Without `--provider`, the launcher uses only the `defaultProvider` pointer. It never falls back to the first entry, and the two pointer failures are distinct refusals. Both exit with exit code 8:

- **DanglingDefaultProvider**. The default-provider pointer is set but names no saved entry.
- **AbsentDefaultProvider**. The pointer is empty while saved entries exist, with no first-entry fallback.

Run `config set defaultProvider <name>` to fix either one. A `--provider` name that matches no entry is the third exit-code-8 refusal; it prints `unknown provider name '<name>'` plus a similar-name suggestion when a saved name is close.

## What `--persist config` does

Most harnesses read their settings from environment variables and leave no trace on disk. Two write a configuration file: `codex` and `junie`.

`codex` reads its provider from `config.toml`, so HarnessShifter writes a `model_providers.harness-shifter` block there (`$CODEX_HOME/config.toml`, or `~/.codex/config.toml` by default) and passes the key through the environment variable that block names.

`junie` reads a custom model profile at `$JUNIE_HOME/models/harness-shifter.json` (`~/.junie/models/harness-shifter.json` by default). The launcher writes that profile with the resolved model and endpoint and starts `junie --model custom:harness-shifter --model-location <profile directory>`. When the launch has an API key, the profile contains the `${HARNESS_SHIFTER_API_KEY}` placeholder and the key reaches the child process only through `HARNESS_SHIFTER_API_KEY`. A keyed profile kept with `--persist config` still contains the placeholder, so set `HARNESS_SHIFTER_API_KEY` in the environment before starting standalone `junie` outside the launcher; the launcher supplies that variable only to the child process it starts. An existing profile is backed up and replaced, never treated as a conflict; see [Junie model profile](configuration.md#junie-model-profile).

By default, the launcher backs up an existing `config.toml` or Junie profile before writing, or records that the file did not exist, and restores the original bytes or deletes the new file as soon as the harness process exits. Your file comes back byte-identical, and a profile that did not exist disappears. Pass `--persist config` to skip the restore and keep the edit; the next launch backs up the kept file and overwrites it normally. If the launcher dies before it can restore, the next launch replays the backup before doing anything else, so a crash can't leave a half-written config behind. Crash recovery uses the environment of the recovering process, so recover a Junie profile written with a custom `JUNIE_HOME` by running recovery with the same resolved `JUNIE_HOME` and, for a relative value, the same working directory.

The Junie profile path is fixed. Two `junie` launches running at the same time share `harness-shifter.json` and can race on backup and restore, so the file one launch sees can be the profile another launch wrote or restored. Backup markers record the launcher process that wrote them, so another HarnessShifter command leaves a marker alone while that process is still running and replays it only after the process exits. Run `junie` launches one at a time, or give each concurrent launch its own `JUNIE_HOME`.

If your `config.toml` already contains a `model_providers.harness-shifter` block that you wrote yourself, the launcher makes no changes to it and exits with exit code 10 rather than adopt or overwrite it. Rename the block or point `CODEX_HOME` elsewhere.

An interactive `codex` launch also runs `codex app-server daemon stop` before the TUI starts. Codex's TUI is a client of a shared app-server daemon. When one is already running, started by any earlier codex session, it attaches to that daemon instead of starting its own. A daemon keeps the environment it was spawned with. The API key this launch passes to its child never reaches the daemon, so every request fails with `Missing environment variable: HARNESS_SHIFTER_API_KEY`. Stopping the shared daemon makes the TUI start a fresh one that inherits this launch's environment. A `-p`/`--print` launch skips the step, because `codex exec` runs inside its own process and never consults the daemon.

`--persist model` saves the model this launch used as the entry's default. Choosing `--provider` never promotes an entry to default. Only `config set defaultProvider` does that.

## Reasoning levels

`--reasoning LEVEL` (or `-r LEVEL`) sends a reasoning level to the harness for one launch. A level from the flag wins over the saved `defaultReasoningLevel`, which in turn wins over the harness's own default; with neither set, the harness picks its own level. `--persist reasoning` saves the per-run level as the global default (a launch with no `--reasoning` writes nothing), and `config set defaultReasoningLevel <level>` sets that same default directly (see [Typed keys](configuration.md#typed-keys)).

The launcher checks the level before starting the harness. It uses the effort values the [models.dev catalog](configuration.md#models-and-provider-disambiguation) lists for the resolved model. A level among them is accepted. The launcher handles three cases the catalog alone can't decide: an empty level is refused, `ultracode` is accepted for Claude Code only on models the catalog attributes to Anthropic, and Codex's `ultra` is accepted only on models the catalog attributes to OpenAI.

Codex `max` is two things: the harness's Max mode, an OpenAI-only client feature the launcher accepts for OpenAI-attributed models even when the catalog disagrees, and a model reasoning level some models list in their own effort values - a model that exposes `max` can use it on Codex whatever its attribution. Attribution follows the model, not the host. An OpenAI model listed under Azure OpenAI or Amazon Bedrock still counts when the catalog records an `openai/` canonical id for it, and an Anthropic model hosted elsewhere counts the same way with `anthropic/`.

When the catalog lists effort values but the level is not among them - including Codex `ultra` on a model that isn't attributed to OpenAI, or Claude Code `ultracode` on a model that isn't attributed to Anthropic - the launch is refused with exit code 3. When the catalog has no effort values for the model (an uncataloged model, a cold cache, or a failed fetch), the launcher prints a warning to stderr and launches anyway: what it cannot prove wrong is never treated as invalid. That includes Codex `max`. Without effort data nothing proves the model does not expose one, and without attribution nothing confirms the mode either. The two client features are the exceptions: Codex `ultra` and Claude Code `ultracode` are not effort values, so without catalog attribution the launcher still refuses them with exit code 3.

A level reaches the harness only where one has a launch-time mechanism: `--effort` for Claude Code and Junie, `-c model_reasoning_effort=<level>` for Codex, `--reasoning-effort` for Copilot CLI, and `--thinking` for Pi. Kilo and OpenCode accept one only on their one-shot runs (`--variant`); their interactive launches and the GUI harness have no launch-time knob. In those cases the launcher warns that the level is not applied and launches without it. The wizard's reasoning step uses the same rule, prompting only for harnesses that can take a level interactively.

## Launching a GUI harness

`opencode-desktop` is the first GUI harness. It launches like any other (`harness-shifter launch opencode-desktop`), with three differences.

**`--persist config` also selects the launch mode.** With it, the launcher applies the configuration, starts the app, and returns immediately with exit code 0 while the app keeps running. Without it, the launcher blocks until you quit the app, and everything it wrote is restored on exit - exactly as a CLI launch restores the codex edit. The restore guarantee is the same in both modes; only the timing differs.

**A running instance asks for confirmation.** If the app is already open, `launch` prints a `Proceed anyway? [y/N]` question, because configuration applied to an open application may be overwritten or ignored by the instance that is running. Declining stops the launch with exit code 4 and writes nothing. The same happens for a non-interactive launch, where stdin is piped and nothing can answer the question. Pass `--confirm-running` to assert the answer yourself and skip the prompt in every context, interactive or not:

```bash
harness-shifter launch opencode-desktop --persist config --confirm-running
```

Using `--confirm-running` with a CLI harness is a usage error (exit code 2): CLI harnesses have no running instance to confirm.

**Keys are never written in plaintext.** On Windows a saved API key is stored as DPAPI-encrypted ciphertext in `HarnessShifter-keys.json` in the config directory, bound to your Windows user account; on macOS it lives in the login keychain and on Linux in the Secret Service keyring. The launcher never writes key material to the settings file or to a harness configuration file. A saved API key is handed to the app as an environment variable on the child process, only when the harness declares support for it. A key-carrying provider pointed at a GUI harness that declares no environment support refuses with exit code 4, as does a provider or model override against a harness that declares no configuration support that could carry it. Keys still come only from saved provider entries; there is no per-launch key for GUI harnesses either.

## Update check

```bash
harness-shifter update check
```

The Update check compares this build's version against the latest published GitHub release and reports the result. It never downloads, installs, or applies anything. Upgrading stays your package manager's job, or your next manual download. The outcomes are:

- **Up to date**. Prints the current version and exits 0.
- **Newer release available**. Prints the latest version next to this build's and exits 11.
- **Check failed**. Prints the reason to stderr and exits 12: a network failure, an HTTP error from the releases endpoint, or a response it can't parse.

Checks are throttled to one network call per 10 minutes. The time of the last check that reached the network is stored next to your settings file, and a check inside that window makes no network call, prints how much cooldown time remains, and exits 0. Pass `--force` to bypass the window:

```bash
harness-shifter update check --force
```

Bare `harness-shifter update` runs nothing: it exits 2 (usage error) with a suggestion naming `update check`, rather than defaulting to a behavior.

## Migration note

This release renames the configuration layer from "backend" to "provider" (`provider` verbs, `--provider`, `defaultProvider`, `providers.<name>.*`). The old `backend` spellings no longer parse and there are no deprecated aliases. Saved entries from a previous build are converted to the new `providers` shape automatically on first launch (schemaVersion 4); no action is required from you. The rename itself changes no exit codes. Rolling back to a build that predates schemaVersion 4 requires restoring the settings file from before the upgrade. That build refuses a version 4 file and leaves it untouched. Restoring the older file loses settings edits made after it was copied. Restoring the settings file does not restore provider keys. The credential store holds each provider key under a reference based on the provider name. That reference still resolves to the current key after a restore. If a provider's endpoint or a model's endpoint override changed since the copy was made, the restored entry pairs the old endpoint with the new key. Check each restored provider's endpoint and each restored per-model endpoint override against its stored key before launching, and set the key again where an endpoint reverted.

See [Troubleshooting](troubleshooting.md) when a launch refuses, and the [exit code table](../../README.md#exit-codes) for the full contract.