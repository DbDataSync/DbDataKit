# CONTAINERS

The four services run from images built on one Linux base image, one per service with its own user, under a small host service, the same way on
Linux and on Windows; a Windows front keeps Windows sign-in, a Windows ODBC proxy and Kerberos sign-in cover what a Linux container cannot reach on
its own (design: [CONTAINERS/DIRECTION.md](CONTAINERS/DIRECTION.md); phases: [CONTAINERS/PHASES.md](CONTAINERS/PHASES.md)).

1. CTRIMAGE-1: phase 0, the proving spike
2. CTRIMAGE-7: phase 0, the test-domain lab the spike runs in
3. CLOUDDEV-8: phase 1, the development instance on PostgreSQL
4. CTRIMAGE-2: phase 1, the base image, the service images and the runtime image
5. CTRIMAGE-6: phase 1, the programs renamed `dbdatakit-<service>`
6. CTRIMAGE-3: phase 1, configuration on a host folder, a volume per service
7. CTRIMAGE-4: phase 1, SQLite removed as a state engine
8. CTRHOST-1: phase 1, the host service on Linux
9. CTRHOST-3: phase 1, the endpoint per container and the key per service
10. CTRSANDBOX-1: phase 1, sandboxed runs started by the host service
11. CTRSANDBOX-2: phase 1, a folder per run, the relay for runs removed
12. CTRHOST-2: phase 2, the host service on Windows with wslc
13. APPHOSTING-5: phase 2, trusted proxies on the public listener
14. CTRHOST-8: phase 2, the Windows front
15. KERBEROS-2: phase 2, a Kerberos account from a password
16. KERBEROS-3: phase 2, SQL Server, PostgreSQL and HTTP sign in with it
17. KERBEROS-5: phase 2, Windows sign-in for people on Linux
18. CTRIMAGE-5: phase 2, the old install paths and Windows jobs removed
19. ODBCPROXY-1: phase 3, the proxy's read-only protocol
20. ODBCPROXY-2: phase 3, the proxy as a paired Windows service, x64 and x86
21. ODBCPROXY-3: phase 3, the proxy's configuration published by the console
22. ODBCPROXY-4: phase 3, the Runner and the Gateway read through the proxy
23. ODBCPROXY-5: phase 3, SSAS through the proxy with ADOMD.NET
24. CTRHOST-4: phase 4, upgrades by image, with a way back
25. CTRHOST-5: phase 4, the host API versioned, the call matrix, other commands through the console
26. CTRHOST-6: phase 4, the event log and the configuration, backup and log commands
27. CTRSANDBOX-3: phase 4, gVisor picked up on Linux when it is installed
28. CTRHOST-7: phase 4, the waiting text copied into the protected files
