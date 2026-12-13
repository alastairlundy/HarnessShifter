# HarnessShifter

<div align="center">

[![CI](https://img.shields.io/github/actions/workflow/status/alastairlundy/HarnessShifter/ci.yml?branch=main&label=CI&style=flat-square)](https://github.com/alastairlundy/HarnessShifter/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-MPL--2.0-blue.svg?style=flat-square)](https://www.mozilla.org/en-US/MPL/2.0/)
[![Latest release](https://img.shields.io/github/v/release/alastairlundy/HarnessShifter?style=flat-square)](https://github.com/alastairlundy/HarnessShifter/releases)
[![Downloads (latest release)](https://img.shields.io/github/downloads/alastairlundy/HarnessShifter/total?style=flat-square)](https://github.com/alastairlundy/HarnessShifter/releases)

</div>

HarnessShifter is a command-line launcher for agent harnesses. Point it at an OpenAI- or Anthropic-compatible endpoint, name the harness to run, and it starts that harness against your endpoint. Credentials live outside the settings file: in your OS credential store on macOS and Linux, and in a DPAPI-encrypted file on Windows. See [PRIVACY.md](PRIVACY.md) for the project's privacy policy.

## Install

### MSI installer (Windows)

| Architecture | Installer |
|--------------|-----------|
| Windows x64 | `harness-shifter-win-x64.msi` |
| Windows ARM64 | `harness-shifter-win-arm64.msi` |

Download the one for your architecture from [GitHub Releases](https://github.com/alastairlundy/HarnessShifter/releases) and run it. It defaults to per-machine: Program Files, with a UAC prompt. To install for the current user's account instead, pass the per-user switch:

```bash
msiexec /i harness-shifter-win-x64.msi ALLUSERS=2 MSIINSTALLPERUSER=1
```

The switch combines with the silent flags too. Put `/quiet /norestart` before it. The interactive installer offers the same per-user or per-machine choice as a scope step. Either mode registers an Add/Remove Programs entry, so uninstalling is the standard Windows uninstall path, and either mode adds the install directory to PATH - the machine PATH for per-machine installs, your user PATH for per-user installs - so `harness-shifter` is callable from a newly opened terminal. Uninstalling removes that entry. The MSI ships unsigned like everything else here, so SmartScreen warns about it exactly as described below.

### CPU requirements (x64)

The x64 binaries are built on .NET 11, whose runtime requires an `x86-64-v2`-capable CPU. That baseline moves past the old SSE2 floor to also guarantee `CX16`, `POPCNT`, `SSE3`, `SSSE3`, `SSE4.1`, and `SSE4.2`. Every x64 chip Intel and AMD still support qualifies; the last chips that don't went out of support around 2013. This applies to the Windows MSI and every x64 archive alike, and ARM64 builds carry no new requirement.

On a CPU or VM without that baseline, `harness-shifter` won't start and prints `The current CPU is missing one or more of the baseline instruction sets.` If your hardware can't run it, use the last release built on .NET 10 instead.

### Archives

Download the archive for your platform from [GitHub Releases](https://github.com/alastairlundy/HarnessShifter/releases):

| Platform | Archive |
|----------|---------|
| Linux x64 | `harness-shifter-linux-x64.tar.gz` |
| Linux ARM64 | `harness-shifter-linux-arm64.tar.gz` |
| Windows x64 | `harness-shifter-win-x64.zip` |
| Windows ARM64 | `harness-shifter-win-arm64.zip` |
| macOS x64 | `harness-shifter-osx-x64.tar.gz` |
| macOS ARM64 | `harness-shifter-osx-arm64.tar.gz` |

Unpack it wherever you like and put the directory on your `PATH`. The binaries are self-contained, so you don't need to install .NET.

Linux also has native packages for both architectures:

| Distro | Package |
|--------|---------|
| Debian / Ubuntu | `harness-shifter-linux-x64.deb`, `harness-shifter-linux-arm64.deb` |
| Fedora / RHEL | `harness-shifter-linux-x64.rpm`, `harness-shifter-linux-arm64.rpm` |

These `.deb` and `.rpm` packages are unsigned. The build pipeline doesn't carry a GPG key, so there's nothing to import and no repository to add. Install the file you downloaded directly, with `dpkg -i harness-shifter-linux-x64.deb` or `rpm -i harness-shifter-linux-x64.rpm` (`dnf install ./<package>` also works). Your package manager will warn about the missing signature; that's expected, and it's why you should only download from the GitHub Releases page above. The plain archives install the same result on every platform and skip that warning entirely.

macOS and Windows have their own checks, though. The build pipeline carries no Apple Developer ID and no Authenticode certificate, so nothing is signed or notarized.

On macOS, Gatekeeper blocks the first launch of a binary that a browser downloaded and shows a "cannot verify" dialog instead. Open System Settings > Privacy & Security, find the blocked launch of `harness-shifter`, and click Open Anyway. After that, the binary launches normally. Downloading with `curl`, or unpacking in a terminal, skips the check, since only browsers mark files for quarantine.

On Windows, SmartScreen shows "Windows protected your PC" on first launch. Click More info, then Run anyway.

Neither prompt means anything is wrong with the binary. It is the same missing signature as above, and both systems ask again for each new release, since every build produces a new binary.

## Harnesses

HarnessShifter launches seven agent harnesses, none of which come bundled with it. Install whichever ones you want from the table below and the launcher will find them: CLI harnesses through a `PATH` lookup, GUI harnesses through that lookup plus your OS's conventional install locations.

| Harness Identifier | Harness Name | Binary | Protocols | Model | Install |
|-------|------|--------|-----------|-------|---------|
| `opencode` | OpenCode CLI | `opencode` | chat, responses, anthropic | required | `npm install -g @opencode/cli` |
| `kilo` | Kilo CLI | `kilo` | chat, responses, anthropic | required | `npm install -g @kilocode/cli` |
| `copilot` | GitHub Copilot CLI | `copilot` | chat, responses, anthropic | required | `npm install -g @github/copilot` |
| `pi` | Pi | `pi` | chat, responses, anthropic | optional | `npm install -g @earendil-works/pi-coding-agent` |
| `codex` | Codex CLI | `codex` | responses | required | `npm install -g @openai/codex` |
| `claude-code` | Claude Code (CLI) | `claude` | anthropic | optional | `npm install -g @anthropic-ai/claude-code` |
| `opencode-desktop` | OpenCode Desktop (GUI app) | `OpenCode.exe` (Windows), `OpenCode.app` (macOS), `ai.opencode.desktop` (Linux) | chat, responses, anthropic | required | `brew install --cask opencode-desktop`, or download from https://opencode.ai/download |

"chat" is shorthand for `openai-chat` and "responses" for `openai-responses`. Kilo supplies its own default model when `--model` is omitted, so the launcher's "requires a model" warning for it is informational and the launch still proceeds. If you request a protocol that the harness doesn't support, the launcher exits with exit code 3 and prints the protocols that harness supports.

The **Harness Identifier** column holds what you actually type: `harness-shifter launch copilot`. The **Harness Name** column is only a display label, used by the wizard and quoted in error messages; the launcher does not accept it as input. This distinction is easy to miss because the identifier and the name match for most harnesses. It causes confusion in two cases. Copilot's name is "GitHub Copilot CLI" but its identifier is `copilot`. OpenCode Desktop's identifier is `opencode-desktop`. Matching is case-insensitive, so `launch COPILOT` works too. Aliases are also accepted: `claude` for `claude-code` and `github-copilot-cli` for `copilot`. The `--help` output lists harness identifiers only.

Detection for CLI harnesses is a simple `PATH` lookup, which means a harness that's installed but not on your `PATH` looks missing. Check with the binary's own name:

```bash
opencode --version
copilot --version
```

GUI harnesses are located differently: the launcher asks your operating system where the app is, checking your `PATH` first and then the conventional install locations for your platform (`Program Files` on Windows, `/Applications` on macOS, `/usr/bin` on Linux). A GUI app installed anywhere else, such as a portable install, looks missing.

If you name a harness that isn't found, `launch` exits with exit code 4 and prints the install command for that harness. In the wizard, undetectable harnesses are labeled `not installed`, and the same hint is printed if you pick one anyway.

HarnessShifter never edits your shell profile or its own environment. Every setting in the table below is passed only to the process it starts:

| Harness Identifier | How it's configured |
|-------|---------------------|
| `opencode` | `OPENAI_*` or `ANTHROPIC_*` env vars plus `OPENCODE_CONFIG_CONTENT`, an inline session config that pins the provider runtime (Chat Completions, Responses, or Anthropic) and registers the endpoint and model. The launcher never writes opencode's own config file |
| `kilo`, `pi` | `OPENAI_*` or `ANTHROPIC_*` env vars |
| `copilot` | `COPILOT_PROVIDER_BASE_URL`, `COPILOT_PROVIDER_API_KEY`, `COPILOT_PROVIDER_TYPE`, and `COPILOT_PROVIDER_WIRE_API` for the OpenAI protocols |
| `claude-code` | `ANTHROPIC_BASE_URL`, `ANTHROPIC_AUTH_TOKEN`, `ANTHROPIC_MODEL` |
| `codex` | a `model_providers.harness-shifter` block written to `config.toml`, plus the `OPENAI_BASE_URL` process variable |
| `opencode-desktop` | `OPENAI_*` or `ANTHROPIC_*` env vars plus `OPENCODE_CONFIG_CONTENT`, an inline session config the app's sidecar server reads. The launcher never writes the app's own config file |

## Usage

```bash
harness-shifter launch [HARNESS] [options]
```

| Option | Effect |
|--------|--------|
| `--provider NAME` | Launch against a saved provider entry instead of the default one |
| `--endpoint URL --protocol PROTOCOL` | Override the endpoint and protocol of the selected entry |
| `--model MODEL`, `-m MODEL` | Override the model for this launch only |
| `--reasoning LEVEL`, `-r LEVEL` | Override the reasoning level for this launch (see [Reasoning levels](#reasoning-levels)) |
| `--persist config` | Keep the codex `config.toml` edit instead of restoring the original on exit; for a GUI harness, also switches the launch to fire-and-forget mode |
| `--persist model` | Save this launch's model as the entry's default for later launches |
| `--persist reasoning` | Save a per-run `--reasoning` level as the global default for later launches |
| `--confirm-running` | Assert that launching while the harness's app is already running was confirmed, skipping the prompt (GUI harnesses; see [Launching a GUI harness](#launching-a-gui-harness)) |
| `-p PROMPT`, `--print PROMPT` | Run the harness non-interactively with a prompt instead of an interactive session; `-p` with no value reads the prompt from stdin (see [One-shot runs](#one-shot-runs)) |
| `--non-interactive` | Never prompt for an ambiguous model; refuse with the matching references instead |
| `--clean-env` | Environment Variable Scrub: remove ambient curated API-key environment variables from the launched harness process |

`--endpoint` and `--protocol` only make sense together; either one alone is a parse error. `--persist` accepts any combination of its three values in one token (`--persist config model reasoning`) or comma-separated (`--persist config,model,reasoning`). Bare and qualified `-m` references, the ambiguity picker and refusal, and the Environment Variable Scrub are covered in [Models and provider disambiguation](#models-and-provider-disambiguation).

The pair wins wholesale. When you pass it, the selected entry's stored endpoint and protocol are replaced for that launch, and a per-model endpoint override stored against the model you name is silently ignored - the flag pair is what the session uses. Without the pair, the effective model's stored endpoint override applies when its entry carries one (see [Provider models](#provider-models)); otherwise the entry's own endpoint is used.

By default a CLI harness runs as an **interactive session**: the launcher hands it your terminal, so its interface draws on your screen and reads your keystrokes. That requires a terminal - launching one while stdin or stdout is redirected or piped refuses with exit code 13 instead of rendering into handles nobody can read. See [One-shot runs](#one-shot-runs) for the piped alternative.

### One-shot runs

`-p PROMPT` (or `--print PROMPT`) runs the harness in its own non-interactive mode instead: the prompt goes to the harness's one-shot spelling (`claude -p`, `opencode run`, `kilo run`, `codex exec`, `copilot -p`, `pi -p`), and the run's output is printed when it finishes. No terminal is needed, so this is the form for scripts and CI:

```bash
harness-shifter launch claude-code -p "summarize the git history"
echo "fix the failing test" | harness-shifter launch claude-code -p
```

`-p` with no value reads the prompt from stdin. Two misuses exit with exit code 2: a harness with no one-shot mode the launcher knows how to drive (the GUI harness), and `-p` with no prompt available - none passed as an argument and none readable from stdin. Everything else about the launch - the provider, key, model, and `--persist` behaviour - is unchanged from an interactive session.

```bash
harness-shifter --version
```

`harness-shifter --version` prints your build's version number, for example `0.1.0`, and exits with exit code 0. Quote it when you report a bug. The version never appears in the archive file names, and it has no connection to the settings `schemaVersion` that `config get schemaVersion` reports.

Run `harness-shifter` with no arguments, or `harness-shifter launch` with no harness identifier and no options, and you get the interactive wizard instead. The wizard prompts for the harness, provider, key, and model, in that order. For the model step it fetches the endpoint's model list (it appends `/models` to your configured path, see [Endpoint conventions](#endpoint-conventions)) to fill in your choices, and falls back to free text if that request fails. For a harness that can take a level interactively, it asks for a reasoning level after the model step, offering the catalog effort values the launch validator would accept for that harness and model, plus any pinned level it would accept (`ultracode` for Claude Code on an Anthropic model, `max`/`ultra` for Codex on an OpenAI one), a `[manual]` entry for anything else, or free text when the catalog has none; the answer is per-run only and is still checked at launch. A value validation refuses is never offered. Nothing it collects gets saved. Options without a harness are a parse error, not a silently ignored flag. An aborted wizard run exits with the same code the direct `launch` path returns for the equivalent condition: 0 when you cancel, 3 when no installed harness speaks the chosen protocol, 4 when nothing is installed, 8 for a default-provider pointer problem, 7 for a credential-store failure. Exit status alone cannot tell you which entry point you ran.

### Choosing a provider

`--provider NAME` picks a saved entry, and `--endpoint`, `--protocol`, and `--model` each override one field of that entry. Everything else, including the entry's saved key, comes from the entry itself. There is no per-launch key.

Without `--provider`, the launcher uses only the `defaultProvider` pointer. It never falls back to the first entry, and the two pointer failures are distinct refusals. Both exit with exit code 8:

- **DanglingDefaultProvider**. The default-provider pointer is set but names no saved entry.
- **AbsentDefaultProvider**. The pointer is empty while saved entries exist, with no first-entry fallback.

Run `config set defaultProvider <name>` to fix either one. A `--provider` name that matches no entry is the third exit-code-8 refusal; it prints `unknown provider name '<name>'` plus a similar-name suggestion when a saved name is close.

### What `--persist config` actually does

Most harnesses read their settings from environment variables and leave no trace on disk. `codex` is the exception. It reads its provider from `config.toml`, so HarnessShifter writes a `model_providers.harness-shifter` block there (`$CODEX_HOME/config.toml`, or `~/.codex/config.toml` by default) and passes the key through the environment variable that block names.

By default, the launcher backs up your `config.toml` before writing and restores the original as soon as the `codex` process exits, so your file comes back byte-identical. Pass `--persist config` to skip the restore and keep the edited file. If the launcher dies before it can restore, the next launch replays the backup before doing anything else, so a crash can't leave a half-written config behind.

If your `config.toml` already contains a `model_providers.harness-shifter` block that you wrote yourself, the launcher makes no changes to it and exits with exit code 10 rather than adopt or overwrite it. Rename the block or point `CODEX_HOME` elsewhere.

An interactive `codex` launch also runs `codex app-server daemon stop` before the TUI starts. Codex's TUI is a client of a shared app-server daemon. When one is already running - started by any earlier codex session - it attaches to that instead of starting its own, and a daemon keeps the environment it was spawned with. The API key this launch passes to its child never reaches the daemon, so every request fails with `Missing environment variable: HARNESS_SHIFTER_API_KEY`. Stopping the shared daemon makes the TUI start a fresh one that inherits this launch's environment. A `-p`/`--print` launch skips the step, because `codex exec` runs inside its own process and never consults the daemon.

`--persist model` saves the model this launch used as the entry's default. Note that choosing `--provider` never promotes an entry to default. Only `config set defaultProvider` does that.

### Reasoning levels

`--reasoning LEVEL` (or `-r LEVEL`) sends a reasoning level to the harness for one launch. A level from the flag wins over the saved `defaultReasoningLevel`, which in turn wins over the harness's own default; with neither set, the harness picks its own level. `--persist reasoning` saves the per-run level as the global default (a launch with no `--reasoning` writes nothing), and `config set defaultReasoningLevel <level>` sets that same default directly (see [Typed keys](#typed-keys)).

The launcher checks the level before starting the harness, using the effort values the [models.dev catalog](#models-and-provider-disambiguation) lists for the resolved model. A level among them is accepted. Three cases the catalog alone can't decide are handled explicitly: an empty level is refused, `ultracode` is accepted for Claude Code only on models the catalog attributes to Anthropic, and Codex's `ultra` is accepted only on models the catalog attributes to OpenAI. Codex `max` is two things: the harness's Max mode, an OpenAI-only client feature the launcher accepts for OpenAI-attributed models even when the catalog disagrees, and a model reasoning level some models list in their own effort values - a model that exposes `max` can use it on Codex whatever its attribution. Attribution follows the model, not the host. An OpenAI model listed under Azure OpenAI or Amazon Bedrock still counts when the catalog records an `openai/` canonical id for it, and an Anthropic model hosted elsewhere counts the same way with `anthropic/`. When the catalog lists effort values but the level is not among them - including Codex `ultra` on a model that isn't attributed to OpenAI, or Claude Code `ultracode` on a model that isn't attributed to Anthropic - the launch is refused with exit code 3. When the catalog has no effort values for the model (an uncataloged model, a cold cache, or a failed fetch), the launcher prints a warning to stderr and launches anyway: what it cannot prove wrong is never treated as invalid. That includes Codex `max`. Without effort data nothing proves the model does not expose one, and without attribution nothing confirms the mode either. The two client features are the exceptions: Codex `ultra` and Claude Code `ultracode` are not effort values, so without catalog attribution the launcher still refuses them with exit code 3.

A level reaches the harness only where one has a launch-time mechanism: `--effort` for Claude Code, `-c model_reasoning_effort=<level>` for Codex, `--reasoning-effort` for Copilot CLI, and `--thinking` for Pi. Kilo and OpenCode accept one only on their one-shot runs (`--variant`); their interactive launches and the GUI harness have no launch-time knob. In those cases the launcher warns that the level is not applied and launches without it. The wizard's reasoning step uses the same rule, prompting only for harnesses that can take a level interactively.

### Launching a GUI harness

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

This release renames the configuration layer from "backend" to "provider" (`provider` verbs, `--provider`, `defaultProvider`, `providers.<name>.*`). The old `backend` spellings no longer parse and there are no deprecated aliases. Saved entries from a previous build are converted to the new `providers` shape automatically on first launch (schemaVersion 3); no action is required from you. The rename itself changes no exit codes.

## Configuration

```bash
harness-shifter config show
harness-shifter config get <key>
harness-shifter config set <key> <value>
harness-shifter config clear <key> [provider]
harness-shifter config reset [--yes]
harness-shifter config path
```

`config show` prints the default provider: its endpoint, protocol, and default model, plus whether an API key is set. It never prints the key itself. When no default is set, the command reports that and prints the command that fixes it.

`config path` prints the settings file's absolute path as a single line and exits 0. It reads and writes nothing, and never reports where the credential store lives.

### Typed keys

`config get` and `config set` work with a limited set of typed keys:

| Key | Access | Value |
|-----|--------|-------|
| `defaultProvider` | read/write | Name of the default provider entry. This is what `launch` resolves when no `--provider` is given |
| `defaultReasoningLevel` | read/write | Global reasoning level used when a launch gives no `--reasoning`; empty when unset |
| `schemaVersion` | read-only | Version of the settings-file schema, stamped by the loader |
| `providers` | read-only | Saved provider names, one per line. Never endpoints, protocols, or keys |
| `providers.<name>.endpoint` | read/write | Absolute URL of a saved entry |
| `providers.<name>.protocol` | read/write | `openai-chat`, `openai-responses`, or `anthropic` |
| `providers.<name>.defaultModel` | read/write | Per-entry default model |
| `providers.<name>.sessionHeader` | read/write | Header name for a session identifier; an empty value unsets it |

The settings file stores protocol names in lowercase. Protocol input is case insensitive on the CLI, in `config set`, in the wizard, and in hand-edited files; the launcher writes the canonical spelling back on the next save. Files written by earlier builds used numeric ordinals and still load.

Using any other key exits with code 2. That includes an unknown key, a key that matches no saved entry, and a write to a read-only key (`schemaVersion` or `providers`). Keys can't create or delete providers; the `provider add` and `provider remove` commands do that. No key can write secret material.

`config set defaultProvider <name>` is the only way to move the default pointer. The command checks the name against your saved entries, prints `Default provider set to '<name>'`, and succeeds without changing anything if the pointer already names that entry. An unknown name exits with code 8, as do both default-pointer refusals the command exists to fix: DanglingDefaultProvider (the default-provider pointer is set but names no saved entry) and AbsentDefaultProvider (the pointer is empty while saved entries exist, with no first-entry fallback).

`config set defaultReasoningLevel <level>` stores the level verbatim: it is global, takes no provider name, and is not checked against the catalog. The same default is written by `launch --reasoning <level> --persist reasoning`, which saves the level that launch used. A per-run `--reasoning` always wins over the saved default; see [Reasoning levels](#reasoning-levels).

When a resolved provider has `sessionHeader`, a launch starts the loopback session service if it is not already running and prints the service base URL and the header name on stderr. The service listens on the port in its own config file (`hshifter-sessionid-manager.json` in the HarnessShifter config directory). It starts detached, is reused while healthy, and is never stopped by the launcher; stop it yourself when you no longer need it. An empty header value unsets the setting and skips the service. No harness sends requests to the service in this pre-release. Per-request consultation is future work, and the launch does not send the header.

### Clearing and resetting

`config clear` removes a saved default without deleting provider entries:

```bash
harness-shifter config clear defaultReasoningLevel
harness-shifter config clear defaultModel <provider>
harness-shifter config clear defaultModel
```

`defaultReasoningLevel` is global and takes no provider name. `defaultModel` takes an optional provider: with one it clears that provider's default model, and without one it clears every provider's default model. Clearing a default that is already empty succeeds without a write. An unknown key exits with code 2; an unknown provider name exits with code 8.

`config reset` wipes all saved providers, their default models, the `defaultProvider` pointer, and `defaultReasoningLevel`, deleting the stored keys along with the entries. On an interactive terminal it asks `Reset all saved providers, defaults, and stored keys? This cannot be undone.`; declining leaves everything unchanged and exits 0. With no terminal to answer, the command exits with code 2 and points at `--yes`. `config reset --yes` skips the prompt and wipes without asking. A credential-store failure during the wipe is reported on stderr and exits with code 7; the saved configuration is still reset. If the settings file itself cannot be written, that failure is reported the same way and also exits 7, but the file is left as it was and may still reference credentials the wipe deleted.

### Providers

The `provider` subcommands create and manage the saved entries that `launch` and `--provider` refer to:

```bash
harness-shifter provider add <name> --endpoint URL --protocol PROTOCOL [--key SECRET | --key-env VAR]
harness-shifter provider list
harness-shifter provider remove <name>
harness-shifter provider set-key <name> [--key SECRET | --key-env VAR]
harness-shifter provider clear-key <name>
```

`provider add` creates an entry, or replaces an existing one of the same name. Both `--endpoint` and `--protocol` are required; the URL shape each protocol expects is covered in [Endpoint conventions](#endpoint-conventions). A malformed URL or an unknown protocol name exits with code 2. The command doesn't move the default pointer, so run `config set defaultProvider <name>` after your first `add`; the success message says the same thing.

Without `--key`, `provider add` shows a `Set an API key for '<name>'? [y/N]` prompt on an interactive terminal, or a `Replace` prompt when the entry already has a key, and hides what you type. Answering no, pressing Enter at the hidden prompt, or piping input through stdin all leave the entry keyless, which is perfectly valid. `--key` skips the prompt, which is convenient for scripts but puts the secret in your shell history. If talking to the credential store fails, the command exits with code 7 and writes nothing.

`--key-env VAR` reads the API key from the named environment variable in the launcher's own environment at invocation time and stores it through the credential store, so the secret never appears in your shell history; the settings file still keeps only the opaque `harness-shifter-key:` reference. It is mutually exclusive with `--key`: passing both flags, or naming a variable that is unset or empty, exits with code 2, writes nothing, and never falls back to the interactive prompt.

`provider list` marks the default entry with `*`. It prints a hint to add an entry when the settings file is empty, or a hint to run `set defaultProvider` when there are entries but no default.

`provider remove` deletes the entry and its stored key. The command exits with code 2 rather than remove the current default or the last remaining entry. Set a new default first.

`provider set-key` sets or replaces the saved API key for one provider. It touches only the credential store, never the entry's endpoint, protocol, or default model. The prompt rules are the same as for `provider add`, so `--key` skips the hidden prompt, and `--key-env VAR` reads the named variable at invocation with the same exit-2 failure classes (both flags together, or the variable unset or empty). If you decline the prompt, `set-key` reports success and writes nothing. A credential-store failure exits with code 7 and writes nothing.

`provider clear-key` removes the saved key and leaves everything else about the entry alone. Clearing a keyless provider succeeds and reports that there was nothing to clear. A credential-store failure exits with code 7 and writes nothing.

### Provider models

Model entries for a provider are managed through the `provider model` sub-verbs (models are deliberately not scriptable through `config set`):

```bash
harness-shifter provider model add <provider> <name> [--protocol PROTOCOL] [--endpoint URL]
harness-shifter provider model remove <provider> <name>
harness-shifter provider model list <provider>
```

`provider model add` appends a new entry to the catalog. `--protocol` is optional; when omitted the entry inherits the provider's default protocol. `--endpoint URL` is optional too: it stores an endpoint override for that one model, so a single provider entry can serve a gateway that exposes a different endpoint per model. The URL must be absolute - the same rule `provider add` applies - and a malformed URL exits with code 2. Without the flag the entry inherits the provider's default endpoint, and the provider's API key stays the only credential: there is no per-model key. A name that is already listed for the provider (case-insensitively) exits with code 2 rather than replacing the existing entry; remove it first with `provider model remove` if you want to change it - there is no update verb, so changing a protocol or an endpoint means remove and re-add. `provider model remove` deletes the entry; a model name that is not listed exits with code 2. `provider model list` prints each entry's name, its protocol (or `(provider default)`), and its endpoint (or `(provider default)`).

At launch, absent a complete `--endpoint <url> --protocol <protocol>` pair, the effective model's stored endpoint applies when its entry carries one, otherwise the provider's endpoint does - the same lookup that applies the protocol override applies the endpoint. Passing the pair replaces both for that launch and silently ignores the stored per-model endpoint.

A provider with an empty catalog launches any model on its default protocol (or the entry's own override once one is listed). A provider with a non-empty catalog is the opposite: launching with a model that is not in the list, whether passed with `--model` or stored as the entry's default model, is a user-rectifiable refusal that exits with code 3. Passing a complete `--endpoint <url> --protocol <protocol>` pair for the launch exempts it from that guard. A qualified `provider/model` reference matches the saved entry through the bare name it carries, so a reference the launcher recommends re-running with still resolves to that entry and its endpoint and protocol overrides.

For `remove`, `set-key`, and `clear-key`, a name that matches no saved entry exits with code 8.

### Models and provider disambiguation

A `-m`/`--model` value is either a bare name (`gpt-5`) or a qualified `provider/model` reference (`openai/gpt-5`). A reference whose first segment names a Harness-side provider is already in the harness's own namespace and reaches the harness unchanged. A slash-bearing reference that names no provider but matches catalog model IDs is qualified like a bare name, because model IDs themselves contain slashes and several Harness-side providers can list the same one. The launcher translates a bare name at the launch handoff, after it resolves the provider and its saved model but before the harness starts. That happens only for harnesses that resolve model references in their own multi-provider catalog (today `pi` only). Other harnesses take the model as resolved from the provider entry.

A Harness-side provider is a provider identity a harness uses in its own model catalog to resolve model references, distinct from a Provider, which is a saved launcher entry. HarnessShifter looks up the bare name in its local copy of the models.dev catalog:

- Exactly one match: the launcher sends the qualified reference to the harness. This also applies to a model drawn from the saved provider's list or stored as its default.
- Several matches across Harness-side providers: with a terminal on stdin and stdout you get a picker of the qualified references. With no terminal, or with `--non-interactive`, the launch refuses with exit code 14 and prints the references you can re-run with plus a link to this section. `--non-interactive` forces the refusal even when a terminal is attached.
- No match: the bare name passes through with a warning. The catalog is the limitation, not the spelling. Local models do not appear in the models.dev catalog.

This models.dev catalog is the launcher's own view of harness-side names, not a Provider's saved model catalog. The exit-3 unlisted-model guard still applies to the saved list. If the local catalog is cold or the fetch fails, the launch prints `Model/provider disambiguation degraded: the models.dev catalog is unavailable, so bare model names pass through unqualified.` and proceeds without qualification. The launcher refetches a snapshot older than one hour. It fetches at most once per launch, and a failed refetch keeps the old snapshot.

Harnesses inherit your shell's environment unless you opt out. Ambient API keys can make extra Harness-side providers count as authenticated, which widens model ambiguity. `--clean-env` opts in to the Environment Variable Scrub: removal of credential-bearing environment variables from the spawned harness process environment at the caller's request. The launcher's own environment is never scrubbed, and absent the request the child inherits everything. The scrub removes these three names from the child's inherited environment. A value the launch itself supplies - the resolved provider's key - is kept, so the chosen provider stays authenticated:

- `OPENAI_API_KEY`
- `ANTHROPIC_API_KEY`
- `ZAI_API_KEY`

The maintainers set the list in a release rather than inferring it from variable names. Other environment variables pass through unchanged.

**Known harness quirks.** Pi resolves a bare name against its own models.dev-derived catalog, so a name that is unambiguous against your saved Provider can still be ambiguous harness-side, and the other way round. Older pi builds print `More than one matching provider is authenticated.` when only one provider matches; read that as "authentication could not settle the ambiguity", not as a count. Maintainer detail and the source trail are in [docs/agents/harness-model-quirks.md](docs/agents/harness-model-quirks.md).

### Endpoint conventions

The endpoint is the base URL the harness talks to, and the conventions differ by protocol:

- **OpenAI-style** (`openai-chat`, `openai-responses`; `codex`, `copilot`, `opencode`): include `/v1`, as in `https://api.example.com/v1`. These harnesses append request paths such as `/chat/completions` to the base themselves.
- **Anthropic** (`anthropic`): the base depends on the harness. `claude-code` appends `/v1/messages` to `ANTHROPIC_BASE_URL`, so give it a base without `/v1`, as in `https://api.example.com`. `opencode` and `copilot` append only `/messages`, so give them a base that already ends in `/v1`, as in `https://api.anthropic.com/v1`. Giving Claude Code a `/v1` base requests `.../v1/v1/messages`; giving OpenCode a base without it requests `.../messages`.

The launcher never probes an endpoint. For Claude Code it removes a trailing `/v1/messages` or `/v1` from the base before setting `ANTHROPIC_BASE_URL`, because Claude Code appends `/v1/messages` itself. OpenCode and Copilot drop a trailing `/messages` instead, since their runtimes append that one segment. A path that still ends in `/messages` after that normalisation cannot be inferred from the supplied URL; the launcher refuses it with exit 2 instead of letting a 404 be reported as an unrecognized model. Other mismatches still fail at request time with doubled or missing segments. The wizard's endpoint prompt prints the hint matching the protocol you pick, so this is guided at input time too.

For `opencode`, an opencode.ai service root (`https://opencode.ai/inference` or `https://opencode.ai/inference/go`) is expanded to `/openai/v1` for the OpenAI protocols and to `/anthropic/v1` for Anthropic. A launch with `--protocol anthropic --endpoint https://opencode.ai/inference/go` therefore requests `https://opencode.ai/inference/go/anthropic/v1/messages`.

For `copilot`, the protocol also selects `COPILOT_PROVIDER_WIRE_API`: `completions` for `openai-chat` and `responses` for `openai-responses`. Anthropic has no wire-API setting. Copilot's adapter drops a trailing `/chat/completions`, `/responses`, or `/messages` segment, because Copilot joins that path onto the base itself. It also expands an opencode.ai service root (`/inference` or `/inference/go`) to the API prefix for the chosen protocol (`/openai/v1` or `/anthropic`).


The wizard's model step appends `/models` to the configured path for its model-list request and keeps your path and query intact (`https://api.example.com/v1?key=...` fetches `/v1/models?key=...`); a base with no path fetches `/v1/models`.

## Where things are stored

| | |
|---|---|
| Windows | `%APPDATA%\HarnessShifter` |
| macOS | `~/Library/Application Support/HarnessShifter` |
| Linux | `$XDG_CONFIG_HOME/HarnessShifter`, else `~/.config/HarnessShifter` |
| models.dev catalog cache | `%LOCALAPPDATA%\HarnessShifter` (Windows), `~/Library/Caches/HarnessShifter` (macOS), `$XDG_CACHE_HOME/HarnessShifter` or `~/.cache/HarnessShifter` (Linux) |

`HarnessShifter-launcher.json` holds the entry list, the default pointer, the global `defaultReasoningLevel`, `schemaVersion`, per-entry default models, and each provider's model catalog. An API key shows up in the file only as an opaque reference like `harness-shifter-key:<name>`. The secret itself lives under that identifier in an OS credential store: on macOS the login keychain, on Linux the Secret Service keyring, and on Windows `HarnessShifter-keys.json` in this same directory, where it is stored as DPAPI-encrypted ciphertext bound to your Windows user account. The directory also holds `update-check.timestamp`, a `backups/` subdirectory for config-file backup markers, and briefly, during a legacy migration, `HarnessShifter-launcher.json.migrating`.

The models.dev catalog snapshot, `models-dev-catalog.json`, lives in the cache directory above rather than beside the settings file. It is reproducible data. The launcher refetches a snapshot older than one hour at launch, and deleting the file forces a fetch on the next launch. See [Models and provider disambiguation](#models-and-provider-disambiguation).

To delete saved keys, run `harness-shifter provider clear-key <name>` or `harness-shifter provider remove <name>`, or delete `HarnessShifter-keys.json` (Windows) / the `HarnessShifter` keyring items (macOS and Linux) directly. See [PRIVACY.md](PRIVACY.md) for the full removal steps.

When the loader opens a version-1 file, it migrates it automatically: plaintext keys move into the credential store and get rewritten as references. The migration is one-way, so older builds can't read a migrated file usefully. If a file's `schemaVersion` is missing, malformed, or newer than this build, the loader rejects the file, exits with exit code 9, and leaves it untouched.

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
| 14 | AmbiguousModel | A bare model name matched several Harness-side providers in the models.dev catalog on a non-interactive launch (`--non-interactive`, or no terminal on stdin and stdout). The message lists the qualified references and points at [Models and provider disambiguation](#models-and-provider-disambiguation) |

Exit codes 5 and 6 are reserved and won't appear in this release. The enum keeps them so that a future build can claim those numbers without renumbering anything documented here. New exit codes are appended only. On a launch, the harness process's own exit status is passed through unchanged, so a number the harness itself returns can coincide with any code above.

The three GUI refusals are producers of the existing numbers above, not new codes: RunningInstanceUnconfirmed and GuiProviderUnsupported exit 4 like every other unavailable-harness stop, and ConfirmUnsupportedForHarness exits 2 like every other usage error. Scripts that need to tell those stops apart should read the stderr message, which names the reason. The exit code alone cannot.

## Privacy

See [PRIVACY.md](PRIVACY.md) for the full privacy policy: what the program stores locally, what it sends to GitHub and to the endpoint you configure, and how to exercise your rights or delete your data.

## License

[Mozilla Public License 2.0](https://www.mozilla.org/en-US/MPL/2.0/).
