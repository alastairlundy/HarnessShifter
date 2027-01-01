# Configuration

```bash
harness-shifter config show
harness-shifter config get <key>
harness-shifter config set <key> <value>
harness-shifter config clear <key> [provider]
harness-shifter config reset [--yes]
harness-shifter config path
```

`config show` prints the default provider: its endpoint, protocol, and default model, plus whether an API key is set. It never prints the key itself. It also prints `maxCapturedOutputBytes:` with the effective output capture cap, showing the 4 MiB default when the key is unset or a stored value falls outside the supported range. When no default is set, the command reports that and prints the command that fixes it.

`config path` prints the settings file's absolute path as a single line and exits 0. It reads and writes nothing, and never reports where the credential store lives.

## Typed keys

`config get` and `config set` work with a limited set of typed keys:

| Key | Access | Value |
|-----|--------|-------|
| `defaultProvider` | read/write | Name of the default provider entry. This is what `launch` resolves when no `--provider` is given |
| `defaultReasoningLevel` | read/write | Global reasoning level used when a launch gives no `--reasoning`; empty when unset |
| `maxCapturedOutputBytes` | read/write | Per-stream cap on captured print-mode output, in raw bytes; GUI launches are exempt. See [maxCapturedOutputBytes](#maxcapturedoutputbytes) |
| `schemaVersion` | read-only | Version of the settings-file schema, stamped by the loader |
| `providers` | read-only | Saved provider names, one per line. Never endpoints, protocols, or keys |
| `providers.<name>.endpoint` | read/write | Endpoint URL of a saved entry, within the [accepted set](#endpoint-conventions) |
| `providers.<name>.protocol` | read/write | `openai-chat`, `openai-responses`, or `anthropic` |
| `providers.<name>.defaultModel` | read/write | Per-entry default model |
| `providers.<name>.sessionHeader` | read/write | Header name for a session identifier; an empty value unsets it |

The settings file stores protocol names in lowercase. Protocol input is case insensitive on the CLI, in `config set`, in the wizard, and in hand-edited files; the launcher writes the canonical spelling back on the next save. Files written by earlier builds used numeric ordinals and still load.

Using any other key exits with code 2. That includes an unknown key, a key that matches no saved entry, and a write to a read-only key (`schemaVersion` or `providers`). Keys can't create or delete providers; the `provider add` and `provider remove` commands do that. No key can write secret material.

`config set defaultProvider <name>` is the only way to move the default pointer. The command checks the name against your saved entries, prints `Default provider set to '<name>'`, and succeeds without changing anything if the pointer already names that entry. An unknown name exits with code 8, as do both default-pointer refusals the command exists to fix: DanglingDefaultProvider (the default-provider pointer is set but names no saved entry) and AbsentDefaultProvider (the pointer is empty while saved entries exist, with no first-entry fallback).

`config set defaultReasoningLevel <level>` stores the level verbatim: it is global, takes no provider name, and is not checked against the catalog. The same default is written by `launch --reasoning <level> --persist reasoning`, which saves the level that launch used. A per-run `--reasoning` always wins over the saved default; see [Reasoning levels](launch.md#reasoning-levels).

When a resolved provider has `sessionHeader`, a launch starts the loopback session service if it is not already running and prints the service base URL and the header name on stderr. The service listens on the port in its own config file (`hshifter-sessionid-manager.json` in the HarnessShifter config directory). It starts detached, is reused while healthy, and is never stopped by the launcher; stop it yourself when you no longer need it. An empty header value unsets the setting and skips the service. No harness sends requests to the service in this pre-release. Per-request consultation is future work, and the launch does not send the header.

## maxCapturedOutputBytes

`config get maxCapturedOutputBytes` and `config set maxCapturedOutputBytes <bytes>` read and write the per-stream cap on harness output captured during a print-mode launch. The value is a plain non-negative integer in raw bytes, no larger than 1,073,741,824. Write it without a suffix, sign, separator, or whitespace. `4194304` is valid; `4 MiB`, `+4194304`, `1,048,576`, and `4194304 ` are not. A `config set` value outside that range exits with code 2 and changes nothing.

A value of `0` disables the cap, and capture is unbounded. When the key is unset or cleared, the launcher applies the default of 4 MiB (4,194,304 bytes) per stream. The cap applies to stdout and stderr independently, so each stream is limited to that many bytes. GUI harness launches are exempt; their captured output is never truncated.

At launch, the launcher reads the stored value before starting the harness. A hand-edited settings file can hold a number that deserializes yet falls outside the supported range, either negative or above the ceiling. The launcher ignores that value, prints a warning to stderr, applies the default, and continues the launch. A value of the wrong JSON type, such as a float, a quoted number, or one too large for a 64-bit integer, fails while the settings file loads. The launcher refuses the whole load with exit code 7, leaves the file untouched, and prints the parse failure on stderr.

## Clearing and resetting

`config clear` removes a saved default without deleting provider entries:

```bash
harness-shifter config clear defaultReasoningLevel
harness-shifter config clear maxCapturedOutputBytes
harness-shifter config clear defaultModel <provider>
harness-shifter config clear defaultModel
```

`defaultReasoningLevel` and `maxCapturedOutputBytes` are global and take no provider name. `defaultModel` takes an optional provider: with one it clears that provider's default model, and without one it clears every provider's default model. Clearing a default that is already empty succeeds without a write. An unknown key exits with code 2; an unknown provider name exits with code 8.

`config reset` wipes all saved providers, their default models, the `defaultProvider` pointer, `defaultReasoningLevel`, and `maxCapturedOutputBytes`, deleting the stored keys along with the entries. On an interactive terminal it asks `Reset all saved providers, defaults, and stored keys? This cannot be undone.`; declining leaves everything unchanged and exits 0. With no terminal to answer, the command exits with code 2 and points at `--yes`. `config reset --yes` skips the prompt and wipes without asking. A credential-store failure during the wipe is reported on stderr and exits with code 7; the saved configuration is still reset. If the settings file itself cannot be written, that failure is reported the same way and also exits 7, but the file is left as it was and the stored keys remain in place.

## Providers

The `provider` subcommands create and manage the saved entries that `launch` and `--provider` refer to:

```bash
harness-shifter provider add <name> --endpoint URL --protocol PROTOCOL [--key SECRET | --key-env VAR]
harness-shifter provider list
harness-shifter provider remove <name>
harness-shifter provider set-key <name> [--key SECRET | --key-env VAR]
harness-shifter provider clear-key <name>
```

`provider add` creates an entry, or replaces an existing one of the same name. The command requires both `--endpoint` and `--protocol`. [Endpoint conventions](#endpoint-conventions) covers the URL shape each protocol expects and the accepted URL set. A URL outside that set or an unknown protocol name exits with code 2. The command doesn't move the default pointer, so run `config set defaultProvider <name>` after your first `add`; the success message says the same thing.

Without `--key`, `provider add` shows a `Set an API key for '<name>'? [y/N]` prompt on an interactive terminal, or a `Replace` prompt when the entry already has a key, and hides what you type. Answering no, pressing Enter at the hidden prompt, or piping input through stdin all leave the entry keyless, which is valid. `--key` skips the prompt, which is convenient for scripts but puts the secret in your shell history. If talking to the credential store fails, the command exits with code 7 and writes nothing.

`--key-env VAR` reads the API key from the named environment variable in the launcher's own environment at invocation time and stores it through the credential store, so the secret never appears in your shell history; the settings file still keeps only the opaque `harness-shifter-key:` reference. It is mutually exclusive with `--key`: passing both flags, or naming a variable that is unset or empty, exits with code 2, writes nothing, and never falls back to the interactive prompt.

`provider list` marks the default entry with `*`. It prints a hint to add an entry when the settings file is empty, or a hint to run `set defaultProvider` when there are entries but no default.

`provider remove` deletes the entry and its stored key. The command exits with code 2 rather than remove the current default or the last remaining entry. Set a new default first.

`provider set-key` sets or replaces the saved API key for one provider. It touches only the credential store, never the entry's endpoint, protocol, or default model. The prompt rules are the same as for `provider add`, so `--key` skips the hidden prompt, and `--key-env VAR` reads the named variable at invocation with the same exit-2 failure classes (both flags together, or the variable unset or empty). If you decline the prompt, `set-key` reports success and writes nothing. A credential-store failure exits with code 7 and writes nothing.

`provider clear-key` removes the saved key and leaves everything else about the entry alone. Clearing a keyless provider succeeds and reports that there was nothing to clear. A credential-store failure exits with code 7 and writes nothing.

## Provider models

Model entries for a provider are managed through the `provider model` sub-verbs (models are deliberately not scriptable through `config set`):

```bash
harness-shifter provider model add <provider> <name> [--protocol PROTOCOL] [--endpoint URL]
harness-shifter provider model remove <provider> <name>
harness-shifter provider model list <provider>
```

`provider model add` appends a new entry to the catalog. `--protocol` is optional; when omitted the entry inherits the provider's default protocol. `--endpoint URL` is optional too. It stores an endpoint override for that one model, so a single provider entry can serve a gateway that exposes a different endpoint per model. The URL follows the same accepted set as `provider add` (see [Endpoint conventions](#endpoint-conventions)), and a URL outside it exits with code 2. Without the flag the entry inherits the provider's default endpoint, and the provider's API key stays the only credential: there is no per-model key.

A name that is already listed for the provider (case-insensitively) exits with code 2 rather than replacing the existing entry. Remove it first with `provider model remove` if you want to change it; there is no update verb, so changing a protocol or an endpoint means remove and re-add. `provider model remove` deletes the entry, and a model name that is not listed exits with code 2. `provider model list` prints each entry's name, its protocol (or `(provider default)`), and its endpoint (or `(provider default)`).

At launch, absent a complete `--endpoint <url> --protocol <protocol>` pair, the effective model's stored endpoint applies when its entry carries one, otherwise the provider's endpoint does. The lookup that applies the protocol override also applies the endpoint. Passing the pair replaces both for that launch and silently ignores the stored per-model endpoint.

A provider with an empty catalog launches any model on its default protocol (or the entry's own override once one is listed). A provider with a non-empty catalog is the opposite: launching with a model that is not in the list, whether passed with `--model` or stored as the entry's default model, is a user-rectifiable refusal that exits with code 3. Passing a complete `--endpoint <url> --protocol <protocol>` pair for the launch exempts it from that guard. A qualified `provider/model` reference matches the saved entry through the bare name it carries, so a reference the launcher recommends re-running with still resolves to that entry and its endpoint and protocol overrides.

For `remove`, `set-key`, and `clear-key`, a name that matches no saved entry exits with code 8.

## Models and provider disambiguation

A `-m`/`--model` value is either a bare name (`gpt-5`) or a qualified `provider/model` reference (`openai/gpt-5`). A reference whose first segment names a Harness-side provider is already in the harness's own model namespace and reaches the harness unchanged. A slash-bearing reference that names no provider but matches catalog model IDs is qualified like a bare name, because model IDs themselves contain slashes and several Harness-side providers can list the same one.

The launcher translates a bare name at the launch handoff, after it resolves the provider and its saved model but before the harness starts. That happens only for harnesses that resolve model references in their own multi-provider catalog (today `pi` only). Other harnesses take the model as resolved from the provider entry.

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

**Known harness quirks.** Pi resolves a bare name against its own models.dev-derived catalog, so a name that is unambiguous against your saved Provider can still be ambiguous harness-side, and the other way round. Older pi builds print `More than one matching provider is authenticated.` when only one provider matches; read that as "authentication could not settle the ambiguity", not as a count. Maintainer detail and the source trail are in [docs/agents/harness-model-quirks.md](../agents/harness-model-quirks.md).

## Endpoint conventions

The endpoint is the base URL the harness talks to, and the conventions differ by protocol.

An endpoint must be an absolute `https://` URL with a host name or IP address, or an `http://` URL whose host is `localhost`, a `.localhost` name, or an IP address literal (loopback or LAN). The launcher refuses credentials embedded in the authority (`https://user:pass@host/v1`) and caps the URL at 2048 characters. These rules apply at every entry point: `provider add`, `provider model add --endpoint`, `config set providers.<name>.endpoint`, `--endpoint`, the wizard's endpoint prompt and saved-provider picker, and a stored endpoint read at launch (including a per-model endpoint override). A URL outside the set exits with code 2 from a command or a launch. The wizard prints an error and prompts again instead of exiting. `config set providers.<name>.endpoint <url>` repairs a provider's stored endpoint, but it does not change a per-model endpoint override, which the launch still uses and refuses. Remove that model with `provider model remove` and add it again with a valid `--endpoint`, as the [Provider models](#provider-models) section describes. A complete `--endpoint`/`--protocol` pair overrides both for one launch.

- **OpenAI-style** (`openai-chat`, `openai-responses`; `codex`, `copilot`, `opencode`): include `/v1`, as in `https://api.example.com/v1`. These harnesses append request paths such as `/chat/completions` to the base themselves.
- **Anthropic** (`anthropic`): the base depends on the harness. `claude-code` appends `/v1/messages` to `ANTHROPIC_BASE_URL`, so give it a base without `/v1`, as in `https://api.example.com`. `opencode` and `copilot` append only `/messages`, so give them a base that already ends in `/v1`, as in `https://api.anthropic.com/v1`. Giving Claude Code a `/v1` base requests `.../v1/v1/messages`; giving OpenCode a base without it requests `.../messages`.
- **Junie** (`junie`): OpenAI-style bases include `/v1`; Junie receives `/chat/completions` for `openai-chat` and `/responses` for `openai-responses`. For `anthropic`, give either a base ending in `/v1` or a base without `/v1`; Junie receives `/v1/messages` either way. One trailing `/chat/completions`, `/responses`, or `/messages` segment on the base is removed before the protocol path is appended, so a base that already carries the wire path is not doubled.

The launcher never probes an endpoint. For Claude Code it removes a trailing `/v1/messages` or `/v1` from the base before setting `ANTHROPIC_BASE_URL`, because Claude Code appends `/v1/messages` itself. OpenCode and Copilot drop a trailing `/messages` instead, since their runtimes append that one segment.

A path that still ends in `/messages` after that normalisation cannot be inferred from the supplied URL; the launcher refuses it with exit 2 instead of letting a 404 be reported as an unrecognized model. Other mismatches still fail at request time with doubled or missing segments. The wizard's endpoint prompt prints the hint matching the protocol you pick, so this is guided at input time too.

For `opencode`, an opencode.ai service root (`https://opencode.ai/inference` or `https://opencode.ai/inference/go`) is expanded to `/openai/v1` for the OpenAI protocols and to `/anthropic/v1` for Anthropic. A launch with `--protocol anthropic --endpoint https://opencode.ai/inference/go` therefore requests `https://opencode.ai/inference/go/anthropic/v1/messages`.

For `copilot`, the protocol also selects `COPILOT_PROVIDER_WIRE_API`: `completions` for `openai-chat` and `responses` for `openai-responses`. Anthropic has no wire-API setting. Copilot's adapter drops a trailing `/chat/completions`, `/responses`, or `/messages` segment, because Copilot joins that path onto the base itself. It also expands an opencode.ai service root (`/inference` or `/inference/go`) to the API prefix for the chosen protocol (`/openai/v1` or `/anthropic`).

The wizard's model step appends `/models` to the configured path for its model-list request and keeps your path and query intact (`https://api.example.com/v1?key=...` fetches `/v1/models?key=...`); a base with no path fetches `/v1/models`.

### Junie model profile

`junie` is configured through a custom model profile at `$JUNIE_HOME/models/harness-shifter.json`, or `~/.junie/models/harness-shifter.json` when `JUNIE_HOME` is unset or blank. A relative `JUNIE_HOME` resolves against the launch working directory. The file name is reserved for the launcher. Each launch overwrites it with the resolved model ID, the composed endpoint, the protocol's `apiType`, and the model's effort values from the models.dev catalog when the catalog lists any. When the catalog has no effort data for the model and a reasoning level is requested, the profile lists the requested level so `--effort` can select it. The launcher starts Junie with `--model custom:harness-shifter --model-location <profile directory>`. The launcher leaves other files in the profile directory alone, including Junie Local profiles. It backs up an existing profile before writing and restores it on exit; [What `--persist config` does](launch.md#what---persist-config-does) covers `--persist config`, crash recovery, and the shared fixed path.

When the launch has an API key, the profile's `apiKey` field is the literal placeholder `${HARNESS_SHIFTER_API_KEY}` and the launcher sets `HARNESS_SHIFTER_API_KEY` on the spawned `junie` process only. No key material is written to the profile. A keyless launch omits the `apiKey` field and sets no key environment variable. A keyed profile kept with `--persist config` retains the placeholder, so set `HARNESS_SHIFTER_API_KEY` before starting `junie` outside the launcher. Removing the placeholder once Junie can read custom-endpoint credentials directly from the environment is tracked in [TODO.md](../../TODO.md).

## Where things are stored

| | |
|---|---|
| Windows | `%APPDATA%\HarnessShifter` |
| macOS | `~/Library/Application Support/HarnessShifter` |
| Linux | `$XDG_CONFIG_HOME/HarnessShifter`, else `~/.config/HarnessShifter` |
| models.dev catalog cache | `%LOCALAPPDATA%\HarnessShifter` (Windows), `~/Library/Caches/HarnessShifter` (macOS), `$XDG_CACHE_HOME/HarnessShifter` or `~/.cache/HarnessShifter` (Linux) |

`HarnessShifter-launcher.json` holds the entry list, the default pointer, the global `defaultReasoningLevel`, `maxCapturedOutputBytes`, `schemaVersion`, per-entry default models, each provider's model catalog (including per-model protocol and endpoint overrides), and each provider's optional `sessionHeader`. An API key shows up in the file only as an opaque reference like `harness-shifter-key:<name>`. The secret itself lives under that identifier in an OS credential store: on macOS the login keychain, on Linux the Secret Service keyring, and on Windows `HarnessShifter-keys.json` in this same directory, where it is stored as DPAPI-encrypted ciphertext bound to your Windows user account. The directory also holds `update-check.timestamp`, a `backups/` subdirectory for config-file backup markers, the session service's `hshifter-sessionid-manager.json` (and its evidence log if enabled), and briefly, during a legacy migration, `HarnessShifter-launcher.json.migrating`.

The models.dev catalog snapshot, `models-dev-catalog.json`, lives in the cache directory above rather than beside the settings file. It is reproducible data. The launcher refetches a snapshot older than one hour at launch, and deleting the file forces a fetch on the next launch. See [Models and provider disambiguation](#models-and-provider-disambiguation).

To delete saved keys, run `harness-shifter provider clear-key <name>` or `harness-shifter provider remove <name>`, or delete `HarnessShifter-keys.json` (Windows) / the `HarnessShifter` keyring items (macOS and Linux) directly. See [PRIVACY.md](../../PRIVACY.md) for the full removal steps.

The current schema version is 4, which added `maxCapturedOutputBytes`. When the loader opens a version-1 file, it migrates it automatically: plaintext keys move into the credential store and get rewritten as references. The migration is one-way, so older builds can't read a migrated file usefully. A version-3 file loads unchanged and is stamped version 4 on its next write. If a file's `schemaVersion` is missing, malformed, or newer than this build, the loader rejects the file, exits with exit code 9, and leaves it untouched.

See [Troubleshooting](troubleshooting.md) for pointer failures, schema errors, and credential-store failures, and the [exit code table](../../README.md#exit-codes) for the full contract.