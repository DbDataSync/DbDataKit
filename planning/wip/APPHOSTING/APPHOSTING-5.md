# APPHOSTING-5 (work in progress)

## Built so far

- `DbDataKit.Hosting.TrustedProxies.UseTrustedProxies(policy)`: from a listed proxy, X-Forwarded-For, -Proto and -Host applied (ASP.NET's
  forwarded headers middleware); from any other address every X-Forwarded-* header (Prefix included) is removed.
- `ForwardedHeadersPolicy.Trusts(address)`; a CIDR entry with host bits set (`10.4.5.6/8`) is read as its network.
- Gateway: `public.trustedProxies`, applied by the public listener before it routes by host name; validated per entry; the apps module on a port
  of its own applies the same list. `apps.trustedProxies` is refused at start naming it.
- `AppAddressing` no longer checks proxies itself: it reads the host the listener set and `X-Forwarded-Prefix` (which only a trusted proxy's
  request still has).

## Not built yet

- Gateway test of the listener, Hosting tests, docs, release note, ui-editors row.

## Defaults taken

- D1: X-Forwarded-Prefix stays an apps-module header (apps addresses with a path), believed only from `public.trustedProxies`; other modules
  ignore it. Example: a proxy at 10.0.0.5 forwards `www.contoso.test/planning/a` with `X-Forwarded-Prefix: /planning`; the apps module routes it
  to the binding at `/planning`; the store module behind the same proxy does not add `/planning` to its links.
- D2: the editor is the Server settings screen's YAML view (partial), as for `apps.packageStore`; no form field.
