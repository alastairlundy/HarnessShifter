# Privacy policy

**Version 1.2. Effective 1 January 2027.**

The law of England and Wales applies to this policy. The maintainers are based in the United Kingdom, and UK GDPR and the Data Protection Act 2018 apply to us.

This policy covers the `harness-shifter` program: the launcher distributed from this repository's releases, the MSI installers, and WinGet. It also covers the contact channels listed in [Contact](#contact). It does not cover the harnesses we support (which may have their own privacy policies), the operator of any endpoint you configure, or the GitHub Releases and WinGet distribution services themselves. Your use of GitHub Releases and WinGet is subject to their respective privacy policies.

In this policy, "we", "us", and "our" mean the maintainers of HarnessShifter (Alastair Lundy).

## Data the program stores and sends

HarnessShifter has no telemetry, no analytics, no crash reporting, and no usage statistics. No request from it goes to a service the maintainers operate, and the maintainers receive no data from it. The program stores information locally on your device; the maintainers never receive that information and never store it. We retain no data about you from the program itself; we do retain the emails you send to the contact address described under [Contact data](#contact-data).

The table below lists everything the program stores or sends.

| What | Where the information is stored/sent | Information Stored/Sent | Nature of the information | Retention | Notes |
|---|---|---|---|---|---|
| Settings file contents | `HarnessShifter-launcher.json` in the per-OS config dir: `%APPDATA%\HarnessShifter` on Windows, `~/Library/Application Support/HarnessShifter` on macOS, `$XDG_CONFIG_HOME/HarnessShifter` else `~/.config/HarnessShifter` on Linux. | Provider names, endpoints, protocols, per-entry default models, each provider's model catalog (model names and optional per-model protocol and endpoint overrides), each provider's optional `sessionHeader` name, `schemaVersion`, the `defaultProvider` pointer, `defaultReasoningLevel`, `maxCapturedOutputBytes`, and each saved API key as an opaque reference such as `harness-shifter-key:<name>`. | Not personally identifiable on its own; it can become identifiable if combined with an identifier | Until you delete it | |
| Saved API keys | Your OS credential store: on macOS, generic-password items in the login keychain under the service `HarnessShifter`; on Linux, the Secret Service keyring via `secret-tool`; on Windows, `HarnessShifter-keys.json` in the config directory and a `HarnessShifter-keys.json.<GUID>.tmp` rewrite file beside it. | API keys, as DPAPI-encrypted ciphertext bound to your Windows user account on Windows. The rewrite file holds the same encrypted key dictionary. Never in the settings file as plaintext. | Personally identifiable | Until you delete it with `provider remove`, `provider clear-key`, `config reset`, or manually (see [How long we retain it](#how-long-we-retain-it)) | The Windows file is named so you can find and delete it. The rewrite file is removed after a normal write failure, but a crash can leave it behind |
| Wizard session API key | Retained in memory for one interactive wizard invocation, then passed to the harness process as an environment variable on the child process. | The API key you type into the interactive wizard. Never written to the settings file or the credential store. | A credential you supplied; not retained by the program | Discarded when that invocation ends | Only applies if you type an API key into the interactive wizard. The wizard can also use a saved key, or skip the prompt when an ambient `OPENAI_API_KEY` or `ANTHROPIC_API_KEY` is set. A session key is never written to settings or the credential store, and `--persist config` keeps harness configuration only, never a key. Keys given to `provider add --key`, `provider add --key-env`, `provider set-key --key`, or `provider set-key --key-env` are saved to the credential store instead |
| Update check timestamp | `update-check.timestamp`, next to the settings file. | The time of the last update check that reached the network, used for the 10-minute throttle. | Not personally identifiable on its own | Until the next check that reaches the network overwrites it | |
| Config edits and their backups | Files the program changes: your `config.toml` (`$CODEX_HOME/config.toml`, else `~/.codex/config.toml`) for Codex, and `HarnessShifter-launcher.json` during a settings migration. Backup markers live in the `backups/` subdirectory of the config directory. | For Codex, a `model_providers.harness-shifter` block plus top-level `model_provider` and `model` entries. For a migration, the swept settings shape. Each marker is a JSON record with the target's absolute path, the original bytes in base64, and a persistence flag; its filename is derived from the target path. | May contain personally identifiable information. When the target file existed, the marker holds its bytes unchanged, including any API keys and other provider configuration you wrote yourself. When it did not exist, the marker holds no bytes and restoring removes the file | The marker is deleted when the operation ends, either restored or discarded under `--persist config`, or committed after a migration. A leftover is replayed and deleted the next time settings are loaded, not only at launch | Applies to Codex launches (OpenAI's Codex CLI) and to settings migrations, including plaintext-key sweeps. The Codex block contains the endpoint and model, not the key |
| Migration temp file | `HarnessShifter-launcher.json.migrating`, next to the settings file, created while a settings file is rewritten by a migration. | The settings file contents in their migrated, swept shape. | Holds the migrated settings shape; never a plaintext key | Deleted when the rewrite completes. A failed write leaves the old file intact and can leave the temp file behind | Applies to older-format files and to current-schema files that still hold plaintext keys or legacy `hgkey:` references |
| Model list request | The endpoint you configured, in one `GET` request by the interactive wizard's model step. The launcher derives that request's URL from the endpoint you configured by appending `/models` to its path, preserving the endpoint's path and query (an endpoint with no path still fetches `/v1/models`). | Your IP address and, when a key is saved, the API key. | Your IP address is personally identifiable. When a key is available, the request also carries it as a credential | Retained by the operator of that endpoint, not by the program or the maintainers. That operator's privacy policy governs it | The request is shaped by the protocol you configured: `Authorization: Bearer <key>` for OpenAI-protocol endpoints and `x-api-key: <key>` for Anthropic-protocol ones. The request happens whether or not a key is saved; with no key, the authentication header is omitted but your IP address still reaches the endpoint. No `User-Agent` header is sent on this request |
| models.dev catalog request | One HTTPS GET to `https://models.dev/catalog.json`, the models.dev API used by HarnessShifter's Model/provider disambiguation and reasoning-level checks. It fires only when a launch or wizard step needs catalog data (bare model-name disambiguation, reasoning-level validation, or the wizard's reasoning-level options) and the cached snapshot is missing or older than one hour. | Your IP address. No API key, credential, or `User-Agent` header is sent by HarnessShifter. | Your IP address is personally identifiable | Retained by models.dev's operator, not by the program or the maintainers. That operator's privacy policy governs it | The response, `models-dev-catalog.json`, is cached locally in the per-OS cache directory (`%LOCALAPPDATA%\HarnessShifter` on Windows, `~/Library/Caches/HarnessShifter` on macOS, `$XDG_CACHE_HOME/HarnessShifter` or `~/.cache/HarnessShifter` on Linux) and refetched at most once per launch, bounded at 10 seconds. A failed fetch never fails the launch |
| Update check request | One HTTPS GET to `https://api.github.com/repos/alastairlundy/HarnessShifter/releases/latest`. | Your IP address and the `User-Agent` and `Accept` headers. | Your IP address is personally identifiable | Retained by GitHub, not by the program or the maintainers. [GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-privacy-statement) governs it; we don't control how long GitHub keeps its logs | GitHub sees your IP address, a `User-Agent` header reading `HarnessShifter/<version>`, and an `Accept` header reading `application/vnd.github+json` |
| Session service configuration and evidence log | `hshifter-sessionid-manager.json` in the per-OS config dir, and an optional evidence log (default `hshifter-sessionid-manager.ndjson` in the same directory). The loopback service (`hshifter-sessionid-manager`) is started detached only when a resolved provider has a `sessionHeader`, and is left running until you stop it. | Service settings (port, endpoint path, thresholds) and, only when `loggingEnabled` is turned on in that file, session decision metadata (timestamps, request kind, session identifiers, counts, and a one-way history hash) plus tree events. Message content is never written. Evidence logging is off by default. | Session identifiers and metadata; not message content | Until you delete the files | The service listens on loopback only and makes no outbound requests. No harness sends requests to it in this release |

A settings file can hold API keys in plaintext from an older build or in a current-schema file. The loader sweeps those keys the first time it loads settings, not only at launch. The API key moves into the credential store and the file is rewritten with the reference. Legacy `hgkey:` references move to the current prefix on the same path. The backup taken during that migration holds the swept shape, never the plaintext key.

### Contact data

We retain the emails you send to `harness-shifter@alastair.mozmail.com`: your email address, the message content, and anything else you choose to include. For that email data the controller is the maintainers of HarnessShifter (Alastair Lundy); our contact details are in [Contact](#contact). This is the only information we retain about you, and you can exercise your rights over it (see [Your rights](#your-rights)).

GitHub holds the Discussions you open in this repository. GitHub is the controller for them, and its privacy policy governs the account identifier, the message content, and the public visibility of a Discussion. We do not determine how GitHub stores or retains them. To exercise rights over Discussion data, contact GitHub; see [Your rights](#your-rights).

| What | Where it is held | Who is the controller | Retention |
|---|---|---|---|
| GitHub Discussions you open | By GitHub, in the repository's Discussions. Discussions are public | GitHub | Determined by GitHub under its privacy policy; we do not set a retention period for Discussions |
| Emails you send to `harness-shifter@alastair.mozmail.com` | The project's email inbox | The maintainers of HarnessShifter (Alastair Lundy) | As long as is reasonably necessary for record keeping and spam prevention |

Please don't post personal information in a Discussion.

## Where data goes

The program makes three kinds of outbound request: one update check, one model-list fetch in the wizard's model step, and a fetch of the public models.dev catalog for model disambiguation and reasoning-level checks. Everything else it does is local. The loopback session service only listens on loopback. The harnesses we support make their own requests once the program starts them; their handling of your data is outside this policy.

### The update check

`harness-shifter update check` sends one HTTPS GET to `https://api.github.com/repos/alastairlundy/HarnessShifter/releases/latest`. GitHub sees your IP address, the `User-Agent` header, which reads `HarnessShifter/<version>`, and the `Accept` header, which reads `application/vnd.github+json`. Checks are throttled to one network call per 10 minutes; `--force` skips the wait. The command compares versions and prints the result. It downloads, installs, and applies nothing.

The check runs only when you run the command. The program never checks automatically. If you don't want this request to happen, don't run `harness-shifter update check`. We receive nothing from it.

### The model list fetch

The interactive wizard's model step makes one `GET` request to the endpoint you configured so it can offer you model choices. It derives that request's URL from your configured endpoint by appending `/models` to its path, preserving the endpoint's path and query; an endpoint with no path still fetches `/v1/models`. The request is shaped by the protocol you configured: OpenAI-protocol endpoints use `Authorization: Bearer <key>`, and Anthropic-protocol endpoints use `x-api-key: <key>`. The wizard makes only one request, with the header style matching that protocol, so a key is never sent under a header style the endpoint does not expect. The launcher sends the request whether or not a key is available. With no saved key it omits the authentication header, but your IP address still reaches the endpoint. It carries no `User-Agent` header and goes only to the endpoint you configured. If it fails, the wizard reports the failure and falls back to free-text model entry. The operator of that endpoint is the controller for what it receives; their privacy policy governs it.

### The models.dev catalog fetch

When a launch or wizard step needs the models.dev catalog and the local snapshot is missing or older than one hour, the launcher makes one HTTPS `GET` request to `https://models.dev/catalog.json`. A step needs it for bare model-name disambiguation (a harness that resolves model references in its own catalog, today `pi`), for reasoning-level validation on a harness with a launch-time knob, or for the wizard's reasoning-level options. The request carries your IP address, and no API key, credential, or `User-Agent` header. At most one fetch happens per launch, bounded at 10 seconds; a failed fetch warns and the launch proceeds without catalog data. The response is cached in `models-dev-catalog.json` in the per-OS cache directory. The models.dev operator is the controller for what it receives; their privacy policy governs it. We receive nothing from it.

### Handoff to the harness

The program never talks to a model endpoint during a launch. It starts the harness you named. The harness then sends its own requests to the endpoint you configured, carrying the API key from a provider entry, from the wizard for that session, or from an ambient `OPENAI_API_KEY` or `ANTHROPIC_API_KEY` the wizard found. The program passes that key to the harness process as an environment variable on the child process. The child inherits other variables from your shell by default. `--clean-env` removes `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, and `ZAI_API_KEY` from the child, leaving the launch's own key in place. For the `codex` harness (OpenAI's Codex CLI) it also writes a `model_providers.harness-shifter` block to your `config.toml` that points at that environment variable.

### International transfers

Three kinds of transfer can leave the UK. The update check sends your IP address to GitHub in the United States. The models.dev catalog fetch sends your IP address to the operator of models.dev, which may be in any country. The model-list fetch and your harness's requests go to the operator of the endpoint you configured, which may be in any country. These requests originate on your device. GitHub, models.dev's operator, or your endpoint operator receives them directly. We are not the exporter. We do not transfer, receive, or retain any of that data. Each recipient is the controller for what it receives and determines its own transfer safeguards and retention period.

For transfers from the UK, the applicable safeguards include the UK Extension to the EU–U.S. Data Privacy Framework (the UK–US data bridge) where the US recipient is certified under it, or the International Data Transfer Agreement (IDTA) or the International Data Transfer Addendum to the EU Commission's Standard Contractual Clauses (SCCs) where they apply. See [GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-privacy-statement) for GitHub's own transfer terms, the [ICO's international transfers guidance](https://ico.org.uk/for-organisations/uk-gdpr-guidance-and-resources/international-transfers/) for the IDTA and Addendum and how to obtain a copy of the safeguards, the [ICO's data bridge guidance](https://ico.org.uk/for-organisations/uk-gdpr-guidance-and-resources/international-transfers/adequacy-regulations/how-does-the-uk-extension-to-the-eu-us-data-privacy-framework-work/) for the UK Extension, and the [Data Privacy Framework list](https://www.dataprivacyframework.gov/Program-Overview) for certification status. We do not control those recipients' retention periods. Check your endpoint operator's policy before configuring it.

## How long we retain it

We retain no information about you from the program itself. Data the program stores or modifies on your device stays there until you delete it. We cannot delete it, only you can, using the steps below. The launcher does not persist a key used for one launch, and `--persist config` keeps only harness configuration, such as the Codex `config.toml` edit, never a key. When you save a key with `provider add --key`, `provider add --key-env`, `provider set-key --key`, or `provider set-key --key-env`, that value goes into the credential store under an opaque reference. `--key-env` reads the named variable from the launcher process when you run the command. The only information we retain is the email data described above, with the retention period in that table.

To remove provider information from the program, clear keys first, then remove entries, then delete the files:

- `provider clear-key <name>` deletes only the API key. It needs a matching saved entry, so run it before you remove the entry or delete the settings file.
- `provider remove <name>` deletes an entry and its stored API key. It refuses to remove the current default or the last remaining entry; set a new default first.
- `config clear defaultReasoningLevel` removes the saved default level. `config clear defaultModel [provider]` removes a saved default model, or all of them when you omit the provider.
- `config reset [--yes]` deletes every saved entry and every stored key, and clears `defaultProvider`, `defaultReasoningLevel`, and `maxCapturedOutputBytes`. On an interactive terminal it asks for confirmation first; `--yes` bypasses that prompt.
- Deleting `HarnessShifter-launcher.json` clears the entries, the `defaultProvider` pointer, `defaultReasoningLevel`, and `maxCapturedOutputBytes`, but it does not delete credential-store entries. Those become orphaned, with no command left to remove them once the file is gone, unless you cleared the keys first or ran `config reset` while the file still existed.

To purge credential-store entries manually:

- **Windows:** delete `HarnessShifter-keys.json` from `%APPDATA%\HarnessShifter`. It holds every saved key as DPAPI-encrypted ciphertext. Delete any `HarnessShifter-keys.json.<GUID>.tmp` rewrite files in the same directory as well.
- **macOS:** remove the `HarnessShifter` generic-password items in Keychain Access.
- **Linux:** remove the Secret Service items with `secret-tool` (for example `secret-tool clear key <provider-name>`) or a keyring manager such as Seahorse.

Uninstalling the program removes the program files only. The settings file, `HarnessShifter-launcher.json.lock`, `HarnessShifter-keys.json` and its `.lock` and `.tmp` files on Windows (or the keyring entries on macOS and Linux), `update-check.timestamp`, the session service's `hshifter-sessionid-manager.json` and its optional `hshifter-sessionid-manager.ndjson` evidence log, and any credential-store entries remain. The program creates `backups/` at startup even when no backup exists. The models.dev cache holds `models-dev-catalog.json` in `%LOCALAPPDATA%\HarnessShifter` on Windows, `~/Library/Caches/HarnessShifter` on macOS, and `$XDG_CACHE_HOME/HarnessShifter` or `~/.cache/HarnessShifter` on Linux. A failed migration can leave `HarnessShifter-launcher.json.migrating` behind. Delete these files if you want them gone.

## Security

We retain only the emails you send us, and we take reasonable steps to secure the accounts that hold them. GitHub requires two-factor authentication (2FA) on developer accounts, and we take reasonable steps to secure the relevant accounts. We delete email once it is no longer needed for the record keeping and spam prevention purposes described above.

## Our legal basis

UK GDPR and the Data Protection Act 2018 apply to us. We don't rely on consent for the program, and we don't ask you to consent to this policy. The program runs locally on your device, and because we neither receive nor retain the data it stores there, we are not a controller for that local data. You can stop using the program at any time; you don't need to uninstall it.

The processing described in this policy falls into these categories:

| Activity | Who is the controller | Legal basis |
|---|---|---|
| Storing settings and keys locally on your device | The maintainers are not a controller; the data stays on your device | No basis is needed from us; we don't process it |
| `harness-shifter update check` sending your IP address and headers to GitHub | GitHub | The check runs only when you run the command. We neither receive nor retain anything from it. GitHub's own basis and privacy policy govern what it does |
| The wizard's model-list fetch and the harness's requests to your endpoint | The operator of the endpoint you configured | Your agreement with that operator, and their privacy policy. We receive nothing from it |
| The models.dev catalog fetch to `https://models.dev/catalog.json` | The operator of models.dev | The request happens only when a launch or wizard step needs catalog data. We neither receive nor retain anything from it; models.dev's own privacy policy governs what it does |
| Emails you send to `harness-shifter@alastair.mozmail.com` | The maintainers of HarnessShifter (Alastair Lundy) | **Legitimate interests**: responding to your enquiry, record keeping, and spam prevention |
| GitHub Discussions you open | GitHub | GitHub's own legal basis and privacy policy govern it; we are not the controller |

If a future release adds an automatic update check, we will state the legal basis and your right to object before it ships.

## Your rights

Because we retain no information about you from the program itself, there is nothing for us to access, correct, delete, or export in relation to your use of it. For information the program stores or modifies on your device, we cannot delete it; only you can (see [How long we retain it](#how-long-we-retain-it)). You can stop using the program at any time.

For the emails you send us, we are the controller and you can exercise these rights:

- Your right of access: you have the right to a copy of the data we retain about you
- Your right to rectification: you have the right to ask us to correct inaccurate data
- Your right to erasure: you have the right to ask us to delete the data we retain on you
- Your right to restriction of processing: you have the right to ask us to limit how we use your personal information
- Your right to data portability: you have the right to receive the data you gave us in a portable format
- Your right to object to processing: you have the right to object to our processing based on legitimate interests
- Your right to withdraw consent: where we rely on consent, you can withdraw it at any time
- Your right to lodge a complaint: you have the right to complain to the Information Commissioner's Office (ICO), the UK supervisory authority, at https://ico.org.uk/make-a-complaint/

To exercise any of these rights, email us at harness-shifter@alastair.mozmail.com.

For Discussions you open in this repository, GitHub is the controller. To exercise rights over that data, use GitHub's own process and see [GitHub's privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-privacy-statement).

For the data an AI inference service holds about you, contact the operator of the endpoint you configured to ask about exercising your rights under data protection law or their privacy policy. Examples of such rights may include:

- Your right of access: you have the right to a copy of the data it stores about you
- Your right to erasure: you have the right to ask the AI inference provider to delete the data it holds on you
- Your right to object to processing: you have the right to object to the processing of your data
- Your right to restriction of processing: you have the right to ask the provider to limit how they can use your personal information
- Your right to withdraw consent: you have the right to withdraw your consent to the use of the AI inference service at any time

The laws that apply to a provider depend on where it is established and whether it offers services to people in the UK or EU or monitors them. Where you live is not the only factor. For details on how to exercise your rights with your AI provider, view that provider's privacy policy.

To the extent that a harness has a Privacy Policy or is governed by one, you can ask the relevant controller about exercising your rights.

## Children

The program does not target or aim to attract individuals under the age of 18. We don't knowingly collect personal data from children through the contact channels. Many AI inference services are not available to people under 16; check the terms of any service you configure.

## Changes to this policy

Changes land in this repository and ship with a release. This is Version 1.2, effective 1 January 2027; the version and effective date above change when the policy does.

## Contact

This policy also covers the contact channels below. If you have questions about our privacy policy, please open a discussion at https://github.com/alastairlundy/HarnessShifter/discussions. GitHub is the controller for a Discussion and its privacy policy governs it, including how long a Discussion is kept. Discussions are public, so please don't post personal information. For the email channel, we are the controller; see [Contact data](#contact-data).

For privacy enquiries, to exercise your rights over the data we retain, or for any other issues you would like to contact the maintainers about, please email harness-shifter@alastair.mozmail.com. These are our contact details for the purposes of UK GDPR. We keep email for as long as is reasonably necessary for record keeping and spam prevention. Reports of Code of Conduct violations are handled through a separate channel; see CODE_OF_CONDUCT.md.
