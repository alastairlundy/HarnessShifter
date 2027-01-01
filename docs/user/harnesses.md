# Harnesses

HarnessShifter launches seven agent harnesses, none of which come bundled with it. Install whichever ones you want from the table below and the launcher will find them: CLI harnesses through a `PATH` lookup, GUI harnesses through that lookup plus your OS's conventional install locations.

| Harness Identifier | Harness Name | Binary | Protocols | Model | Install |
|-------|------|--------|-----------|-------|---------|
| `opencode` | OpenCode | `opencode` | chat, responses, anthropic | required | `npm install -g @opencode/cli` |
| `kilo` | Kilo | `kilo` | chat, responses, anthropic | required | `npm install -g @kilocode/cli` |
| `copilot` | GitHub Copilot CLI | `copilot` | chat, responses, anthropic | required | `npm install -g @github/copilot` |
| `pi` | Pi | `pi` | chat, responses, anthropic | optional | `npm install -g @earendil-works/pi-coding-agent` |
| `codex` | Codex CLI | `codex` | responses | required | `npm install -g @openai/codex` or `brew install codex` |
| `claude-code` | Claude Code | `claude` | anthropic | optional | `npm install -g @anthropic-ai/claude-code` |
| `opencode-desktop` | OpenCode Desktop | `OpenCode.exe` (Windows), `OpenCode.app` (macOS), `ai.opencode.desktop` (Linux) | chat, responses, anthropic | required | `brew install --cask opencode-desktop`, or download from https://opencode.ai/download |

"chat" is shorthand for `openai-chat` and "responses" for `openai-responses`. Kilo supplies its own default model when `--model` is omitted, so the launcher's "requires a model" warning for it is informational and the launch still proceeds. If you request a protocol that the harness doesn't support, the launcher exits with exit code 3 and prints the protocols that harness supports.

The Harness Identifier column holds the value you type, for example `harness-shifter launch copilot`. The Harness Name column is a display label used by the wizard and in error messages. The launcher does not accept the name as input. Most harnesses have the same identifier and name, so the difference shows up in the cases of Copilot ("GitHub Copilot CLI" but identifier `copilot`) and OpenCode Desktop (identifier `opencode-desktop`). Matching is case-insensitive, and `launch COPILOT` works too. Aliases are also accepted: `claude` for `claude-code`, `github-copilot-cli` and `copilot-cli` for `copilot`, and `codex-cli` for `codex`. The `--help` output lists harness identifiers only.

Pointing Claude Code at a non-first-party base URL makes Claude Code itself disable MCP (Model Context Protocol) tool search and Remote Control. The launcher only sets the base URL.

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

See [Launch](launch.md) for launch options and [Configuration](configuration.md#endpoint-conventions) for the endpoint shapes each protocol expects.