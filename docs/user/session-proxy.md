# Using the Session Proxy without the launcher

A Session Proxy is a small server that sits between a harness and your configured endpoint. The launcher starts one when a provider has a `sessionHeader`, as described in [Configuration](configuration.md#typed-keys). You can also start one yourself with the `session-proxy` verbs, for example when you drive a harness directly instead of through `launch`. The verb is the supported surface; running the `hshifter-session-proxy` binary by hand is not a documented workflow.

```bash
harness-shifter session-proxy start --endpoint URL --protocol PROTOCOL --header NAME
harness-shifter session-proxy stop [targetEndpoint]
```

## Starting a proxy

All three options are required. `--endpoint` is an absolute HTTP or HTTPS URL without credentials, a query, or a fragment, and names the real endpoint the proxy forwards to. `--protocol` is one of `openai-chat`, `openai-responses`, or `anthropic`; casing does not matter and the proxy records the lowercase name from the shared protocol vocabulary. `--header` is the session header name, an RFC 9110 token made of letters, digits, and the characters `` !#$%&'*+-.^_`|~ ``. A missing option, a malformed URL, an unknown protocol, or a bad header name exits with code 2 and a message that names the problem.

On success the command prints `Session proxy: {base URL} -> {real endpoint}` on stderr, where `{base URL}` is the proxy's loopback address on the free port it bound and `{real endpoint}` is the endpoint you passed. It then waits for the proxy to exit. Cancelling the command leaves the proxy running; use [stop](#stopping-proxies) to shut it down. The proxy binds to `127.0.0.1` only and never listens on a network interface.

## How the proxy behaves

A proxy started this way has manual origin. The 24-hour idle window that applies to launcher-started proxies does not apply here, so it keeps running until you stop it. In every other respect it behaves the same way as a launcher-started proxy.

For each request the proxy consults the session service when the request carries none of the session identifiers it recognises, and adds the identifier it gets back under the configured header name. When the service is unreachable, returns a malformed reply, or answers with an unexpected status, the proxy forwards the request without that header. It never fails a request because the service is unavailable. A manually started proxy never starts the session service itself, so consultation fails open while the service is absent.

The proxy reads the full request body before forwarding it, carries the harness's headers through to the configured endpoint, and drops hop-by-hop headers and the incoming content length. Credentials the harness sends, such as `Authorization` or `x-api-key`, reach the configured endpoint and no other destination. Response bodies stream back without buffering, and upstream errors pass through unchanged. The proxy sets no response timeout and makes no retries. For the privacy posture, see [PRIVACY.md](../../PRIVACY.md).

## Stopping proxies

`session-proxy stop` with no argument stops every running proxy in the lifecycle registry. With a `targetEndpoint` argument it stops only the proxy whose real endpoint matches that text exactly. That argument is the endpoint you passed to `start`, not the proxy's `http://127.0.0.1:<port>/` address from the `Session proxy:` line.

Every stop reads the registry, probes its entries, and drops dead ones before acting. Each process it stops is reported as `Stopped N session proxy process.` or `Stopped N session proxy processes.`. When nothing matches, the command prints `No running session proxy to stop.` to stderr and exits 0. See [Troubleshooting](troubleshooting.md) if a stop leaves a stale entry behind.

## Where the proxy keeps its state

All proxy state lives in the per-OS HarnessShifter config directory, the same one that holds the settings file (see [Where things are stored](configuration.md#where-things-are-stored)).

- `hshifter-session-proxy-registry.json` is the lifecycle registry, a JSON array with each proxy's process id, loopback port, real endpoint, protocol, header name, origin, and start time. Every launcher reuse probe, `start`, and `stop` health-probes entries and removes dead ones. No background sweeper runs. The file holds no credentials.
- `hshifter-session-proxy.log` is the diagnostic log. It records start, the first degradation of each failure kind, and stop as plain timestamped lines. It is on by default and holds no secret material.
- `hshifter-session-proxy.json` is the proxy's own settings file. Set `diagnosticLog` to `false` there to turn the diagnostic log off. It holds no other settings.
- Consultation uses the port and classify path from `hshifter-sessionid-manager.json` in the same directory. The proxy reads that file but never starts the service it describes.
