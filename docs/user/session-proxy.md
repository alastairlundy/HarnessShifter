# Using the Session Proxy without the launcher

The launcher starts a Session Proxy when a provider has a `sessionHeader` (see [Configuration](configuration.md#typed-keys)). You can also run one yourself with `session-proxy start`, for example when you drive a harness directly instead of through `launch`. Running the `hshifter-session-proxy` binary by hand is not a documented workflow.

```bash
harness-shifter session-proxy start --endpoint URL --protocol PROTOCOL --header NAME
harness-shifter session-proxy stop [targetEndpoint]
```

## Starting a proxy

All three options are required. `--endpoint` is an absolute HTTP or HTTPS URL without credentials, a query, or a fragment. `--protocol` is `openai-chat`, `openai-responses`, or `anthropic`, case insensitive. `--header` is the session header name, an RFC 9110 token made of letters, digits, and `` !#$%&'*+-.^_`|~ ``. A missing option or a bad value exits 2.

On success the command prints `Session proxy: {base URL} -> {real endpoint}` on stderr and waits for the proxy to exit. The proxy binds `127.0.0.1` only. Cancelling the command leaves it running; use `stop`.

## How the proxy behaves

A manually started proxy has manual origin, so it has no 24-hour idle window and runs until you stop it. Otherwise it matches a launcher-started proxy: it consults the session service when a request carries no identifier it recognises, adds the identifier under the configured header, and forwards the request without that header when the service is unavailable. It never starts the session service itself.

It reads each request body before forwarding it and passes the harness's headers, including credentials, to the configured endpoint, dropping hop-by-hop headers. Responses stream back without buffering and upstream errors pass through. There are no retries and no response timeout. See [PRIVACY.md](../../PRIVACY.md).

## Stopping proxies

`session-proxy stop` stops every running proxy. With `targetEndpoint` it stops only the proxy whose real endpoint matches exactly, the endpoint passed to `start`, not the proxy's `http://127.0.0.1:<port>/` address. Nothing to stop prints `No running session proxy to stop.` to stderr and exits 0. See [Troubleshooting](troubleshooting.md).

## Where the proxy keeps its state

All files live in the HarnessShifter config directory (see [Where things are stored](configuration.md#where-things-are-stored)).

- `hshifter-session-proxy-registry.json`: process id, port, real endpoint, protocol, header name, origin, and start time for each running proxy. No credentials. Launch reuse, `start`, and `stop` health-probe entries and remove dead ones; no sweeper runs.
- `hshifter-session-proxy.log`: timestamped start, first degradation per failure kind, and stop lines. On by default. No secrets.
- `hshifter-session-proxy.json`: set `diagnosticLog` to `false` to turn the log off.
- Consultation uses the port and path in `hshifter-sessionid-manager.json`; the proxy never starts that service.
