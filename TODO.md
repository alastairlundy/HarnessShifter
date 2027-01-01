# TODO: HarnessShifter

Deferred decisions and future work. Standing "we deliberately don't do this" refusals live in `docs/agents/out-of-scope.md`.

## Adapters (future versions)

- [ ] OpenClaw adapter
- [ ] Hermes adapter
- [ ] Cline adapter
- [ ] Investigate viability of Claude Desktop app support
- [ ] Investigate viability of Codex Desktop app support

Deferred out of the v1 scope; the pattern to follow is any shipped adapter (`Core/Adapters/*Adapter.cs`).

### Candidate harnesses to evaluate

Harnesses worth considering for future support, not yet committed work:

- [ ] Google Antigravity CLI
- [ ] Google Antigravity (Desktop App)
- [ ] Goose CLI
- [ ] Goose (Desktop App)
- [ ] Droid CLI
- [ ] Cline CLI (already tracked above)
- [ ] Grok Build CLI
- [ ] OpenHands
- [ ] DeepAgents
- [ ] DeepSeek Harness
- [ ] Claude Desktop

## Harness follow-ups

- [ ] Remove the Junie custom-model profile `apiKey` placeholder (`${HARNESS_SHIFTER_API_KEY}`) once Junie can read custom-endpoint credentials directly from the environment without a profile placeholder.

## Install discovery

- [ ] Portable install locations (AppImage, an unzipped archive, a folder outside the conventional roots).

## Testing

- [ ] Real-harness integration test matrix (agent-optional integration suite): fakes-only until adapter contract drift or release-quality concerns justify it
