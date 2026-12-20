# CTRHOST-8 work in progress

Built so far: the signed front header (`HostFrontHeader`, Secrets.Store), the step every service pipeline starts with (`UseHostFront`, Hosting),
the Windows front (`DbDataKit.Host.Front`: HTTP.sys or Kestrel, YARP forwarding by local port, the challenge round trip, certificates, firewall),
the identity home's Windows sign-in through the front (`WindowsUpstream(Front: true)`), the Gateway choosing it when it runs under the host service.

Not built yet: the host's `front:` settings and its wiring in `dbdatakit serve` on Windows, the Windows CI leg for Host.Front, the docs section,
the formats and ui-editors entries.

Choices to resolve: the front accepts any certificate from the service behind it (loopback or the keeper's internal switch); the console's pin on a
management listener when the front's certificate is renewed.
