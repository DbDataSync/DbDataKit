# APPHOSTING-4: host bindings in gateway/host-bindings.yaml

## Built so far

- nothing yet; audit of the code done.

## Plan

- Shared `DbDataKit.Apps.Instances`: `HostBindings` (file name, format `host-bindings/1`, read, write, check); `AppInstance` loses `Addresses`; a stored instance with `addresses` is refused naming it and the file; the portal manifest's `addresses` is refused.
- Apps host: the binding table reads the bindings; a bound name's root is the instance; every `/-/apps/` path answers on every name; the session cookie at a bound name is at the listener's base path.
- Gateway: `GatewayHostBindings` (the file), `GET`/`PUT /api/v1/host-bindings`, the folder check, the public listener's redirect and HTML or JSON 404, the redirect URIs from the bindings; custom domains, the DNS-TXT check and the verifier go.
- Web: the instance editor's Host bindings section.
- Docs: apps.md, serving-layer.md, hosted-pages.md, formats.json, ui-editors.md, release notes.

## Choices

(filled while building)

## Open questions

(none yet)
