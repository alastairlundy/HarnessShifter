# Glossary

## Configuration action

A step the launcher performs to make a harness use a chosen provider: passing CLI flags or writing a harness config file. Harness environment variables are not configuration actions; they apply only to the spawned process and never mutate the launcher's own environment.

## Configuration surface

A mechanism a harness can be handed launcher configuration through: environment variables, command-line flags, or configuration files. The launcher only uses the ones a harness declares, and picks no surface of its own.

## Default endpoint

The user-saved provider that `launch` uses when no per-launch endpoint override is given.

## Adapter

The per-harness component that knows how to detect, configure, and start one harness.

## Harness

An agent tool the launcher can configure and start, which may be a CLI or a GUI app, such as OpenCode, Kilo, GitHub Copilot CLI, or Pi.

## Launch flow

The ordered pipeline the launcher runs to resolve a provider and keys, write or restore harness configuration, and start the harness, behind one deep module's interface.

## Launch outcome

The closed set of terminal results a launch flow can produce: a refusal (user-rectifiable, no harness run), or a completed run carrying the harness's exit status when the launcher waited on the harness and a handoff fact when it returned without waiting.

## Restore guarantee

The invariant that every harness configuration change a launch makes is undone on every exit path, except where the user deliberately persisted it.

## Launch request

The declarative decisions a caller submits to a launch flow: which Harness, which Provider, which model, which reasoning level, how to persist.

## Model catalog

The set of models a Provider declares as available.

## Provider

An API identity that owns a default endpoint, one API key reference, and a set of models, where each model may use its own wire protocol and endpoint override.

## Model entry

One named model in a provider's catalog. An entry may override the provider's default wire protocol, its endpoint, or both; absent overrides inherit the provider defaults.

## Update check

An on-demand CLI verb that queries GitHub Releases for a newer HarnessShifter version and reports the result without downloading, installing, or applying anything.

## Environment Variable Scrub

Removal of credential-bearing environment variables from the spawned harness process environment at the caller's request. The launcher's own environment is never scrubbed, and absent the request the child inherits everything.

## Harness-side provider

A provider identity a harness uses in its own model catalog to resolve model references. Distinct from a Provider, which is a saved launcher entry.

## Reasoning level

The level the caller specifies on `launch`; the adapter passes it to the harness, and the harness sets reasoning effort or thinking on the model through its own mechanism (a flag, a config override, or a model-selector variant). The harness's own word for the concept stays adapter-local.

## Codex harness reasoning mode

A reasoning mode the Codex harness defines itself, rather than an effort value a model lists; `max` and `ultra` are the examples. Both are supported only on models the models.dev catalog attributes to OpenAI, so a model the catalog attributes elsewhere can use neither as a mode. `max` collides with a model reasoning effort of the same name, because a model's own effort values may include a `max` that is not the harness mode. The validator reads a Codex `max` as the mode only on an OpenAI-attributed model and as the model's own effort value everywhere else. `ultra` is always the mode, and the validator refuses it without OpenAI attribution.
## OpenCode Go

The OpenCode-operated model service whose client contract requires a stable per-conversation session identifier for routing and prompt-cache optimization.

## Session Proxy

A local reverse proxy that a harness's API traffic passes through. It forwards each request to the configured endpoint unchanged and supplies the Session identifier the request carries, obtaining that identifier from the Session ID manager service. HarnessShifter provides this proxy; the Session ID manager service remains the identifier authority.

## Lifecycle registry

The JSON file `hshifter-session-proxy-registry.json` in the per-OS HarnessShifter config directory. It lists the Session Proxy processes currently running, with their process ids, loopback ports, real endpoints, protocols, session header names, origins, and start times. Launch reuse checks, `session-proxy start`, and `session-proxy stop` health-probe its entries and remove dead ones. It holds no credentials and has no background sweeper.

## Session identifier

The stable per-conversation identifier a coding-agent client supplies, or a third-party proxy mints on its behalf, that OpenCode Go uses for routing and cache reuse. A harness-provided identifier takes precedence where one exists; otherwise the Session Proxy obtains one from the Session ID manager service.

## Conversation

A sequence of related requests exchanged with an AI inference API that forms one ongoing exchange. Every request in a conversation carries the same Session identifier, and each new conversation carries a different one.

## Session

The grouping behind a Session identifier: the Conversation whose requests all share that identifier.

## Auxiliary request

A request that belongs to no Conversation — a short one-shot such as title generation — carrying a minted Session identifier that joins no Session.

## Unwind

Changing a prior message in an existing Conversation and resending from that point, when the matching history is still retained and the resend arrives within the configured unwind window. The Session is kept and its Session identifier is unchanged. When either condition is not met, the resend starts a new Session with a new identifier.
_Avoid_: edit, rollback, rewind

## Fork

A user action that moves an existing Conversation to a new Session, so the conversation continues under a newly minted Session identifier.
_Avoid_: branch, split, clone
