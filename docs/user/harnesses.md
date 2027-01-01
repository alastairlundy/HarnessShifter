# Harnesses

HarnessShifter launches eight agent harnesses, none of which come bundled with it. Install whichever ones you want from the table below and the launcher will find them: CLI harnesses through a `PATH` lookup, GUI harnesses through that lookup plus your OS's conventional install locations.

| Harness Identifier | Harness Name | Binary | Protocols | Model | Install |
|-------|------|--------|-----------|-------|---------|
| `opencode` | OpenCode CLI | `opencode` | chat, responses, anthropic | required | `npm install -g @opencode/cli` |
| `kilo` | Kilo CLI | `kilo` | chat, responses, anthropic | required | `npm install -g @kilocode/cli` |
| `copilot` | GitHub Copilot CLI | `copilot` | chat, responses, anthropic | required | `npm install -g @github/copilot` |
| `pi` | Pi | `pi` | chat, responses, anthropic | optional | `npm install -g @earendil-works/pi-coding-agent` |
| `codex` | Codex CLI | `codex` | responses | required | `npm install -g @openai/codex` |
| `claude-code` | Claude Code (CLI) | `claude` | anthropic | optional | `npm install -g @anthropic-ai/claude-code` |
| `junie` | JetBrains Junie CLI | `junie` | chat, responses, anthropic | required | `curl -fsSL https://junie.jetbrains.com/install.sh \| bash` (macOS/Linux), or `powershell -NoProfile -Command "iex (irm 'https://junie.jetbrains.com/install.ps1')"` (Windows) |
| `opencode-desktop` | OpenCode Desktop (GUI app) | `OpenCode.exe` (Windows), `OpenCode.app` (macOS), `ai.opencode.desktop` (Linux) | chat, responses, anthropic | required | `brew install --cask opencode-desktop`, or download from https://opencode.ai/download |

"chat" is shorthand for `openai-chat` and "responses" for `openai-responses`. Kilo supplies its own default model when `--model` is omitted, so the launcher's "requires a model" warning for it is informational and the launch still proceeds. Junie instead refuses a launch with no model, because it writes the resolved model into its custom model profile; the refusal exits with code 6. If you request a protocol that the harness doesn't support, the launcher exits with exit code 3 and prints the protocols that harness supports.

The Harness Identifier column holds the value you type, for example `harness-shifter launch copilot`. The Harness Name column is a display label used by the wizard and in error messages. The launcher does not accept the name as input. Most harnesses have the same identifier and name, so the difference shows up in two cases: Copilot's name is "GitHub Copilot CLI" but its identifier is `copilot`, and OpenCode Desktop's identifier is `opencode-desktop`. Matching is case-insensitive, so `launch COPILOT` works too. Aliases are also accepted: `claude` for `claude-code`, `github-copilot-cli` for `copilot`, and `junie-cli` for `junie`. The `--help` output lists harness identifiers only.

Detection for CLI harnesses is a simple `PATH` lookup, which means a harness that's installed but not on your `PATH` looks missing. Check with the binary's own name:

```bash
opencode --version
copilot --version
junie --version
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
| `junie` | a custom model profile at `$JUNIE_HOME/models/harness-shifter.json` (default `~/.junie/models/harness-shifter.json`), selected with `junie --model custom:harness-shifter --model-location <profile directory>`. With a saved key, the profile holds the `${HARNESS_SHIFTER_API_KEY}` placeholder (never the key itself) and the launcher sets `HARNESS_SHIFTER_API_KEY` on the child process only; a keyless launch omits `apiKey`. The launcher backs up an existing profile and restores it on exit unless `--persist config` keeps the edit. The profile path is fixed, so simultaneous `junie` launches share one file and can race on backup and restore. Backup markers record the owning launcher process; recovery skips a marker while its owner is running and replays it after the process exits. Junie Local is not managed |
| `opencode-desktop` | `OPENAI_*` or `ANTHROPIC_*` env vars plus `OPENCODE_CONFIG_CONTENT`, an inline session config the app's sidecar server reads. The launcher never writes the app's own config file |

See [Launch](launch.md) for launch options and [Configuration](configuration.md#endpoint-conventions) for the endpoint shapes each protocol expects.