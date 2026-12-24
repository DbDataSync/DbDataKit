# CONTAINERS

The four services run from images built on one Linux base image, one per service with its own user, under a small host service, the same way on
Linux and on Windows; a Windows front keeps Windows sign-in, a Windows ODBC proxy and Kerberos sign-in cover what a Linux container cannot reach on
its own (design: [CONTAINERS/DIRECTION.md](CONTAINERS/DIRECTION.md); phases and lanes: [CONTAINERS/PHASES.md](CONTAINERS/PHASES.md)).

1. CTRIMAGE-1: phase 0, the proving spike
2. CTRIMAGE-7: phase 0, the test-domain lab the spike runs in
3. CTRIMAGE-11: phase 0, spike check S25, the host's transport and a run's channel on wslc
4. CTRIMAGE-12: phase 0, the owner's run of the spike in the lab
5. CLOUDDEV-8: phase 1, lane A, the development instance on PostgreSQL
6. CTRIMAGE-4: phase 1, lane A, every suite's state on PostgreSQL
7. CTRIMAGE-8: phase 1, lane A, SQLite removed as a state engine
8. CTRIMAGE-6: phase 1, lane B, the programs renamed `dbdatakit-<service>`
9. CTRIMAGE-13: phase 1, lane B, the product ids renamed to the programs' names
10. INSTALLER-18: phase 1, lane B, the quickstart joins through the join request
11. CTRIMAGE-2: phase 1, lane B, the base image and the console's and the Gateway's images
12. CTRIMAGE-9: phase 1, lane B, the Runner's, the Workspace's and the runtime image
13. CTRIMAGE-3: phase 1, lane B, configuration on a host folder, a volume per service
14. CTRHOST-1: phase 1, lane C, the host service's program and library on Linux
15. CTRHOST-9: phase 1, lane C, the host joins the services it starts
16. CTRHOST-13: phase 1, lane C, the relay carries connections opened from either end
17. CTRHOST-3: phase 1, lane C, the endpoint per container and the key per service
18. INSTALLER-21: phase 1, lane C, a service writes its own state settings from the host's
19. CTRHOST-10: phase 1, lane C, state through the host
20. CTRIMAGE-10: phase 1, lane C, the release builds the images and the host service
21. CTRHOST-11: phase 1, lane C, the install on Linux
22. CLOUDDEV-9: phase 1, lane C, the images from a checkout in the development docs
23. CTRSANDBOX-1: phase 1, lane C, sandboxed runs started by the host service
24. CTRSANDBOX-2: phase 1, lane C, a volume per run on Linux
25. CTRHOST-12: phase 1, the protected files' text for phase 1
26. APPHOSTING-5: phase 2, trusted proxies on the public listener
27. CTRHOST-8: phase 2, the Windows front
28. CTRIMAGE-5: phase 2, the old install paths and Windows jobs removed
29. KERBEROS-2: phase 2, after the core, a Kerberos account from a password
30. KERBEROS-3: phase 2, after the core, SQL Server, PostgreSQL and HTTP sign in with it
31. KERBEROS-5: phase 2, after the core, Windows sign-in for people on Linux
32. ODBCPROXY-1: phase 3, the proxy's read-only protocol
33. ODBCPROXY-2: phase 3, the proxy as a joined Windows service, x64 and x86
34. ODBCPROXY-3: phase 3, the proxy's configuration published by the console
35. ODBCPROXY-4: phase 3, the Runner and the Gateway read through the proxy
36. ODBCPROXY-5: phase 3, SSAS through the proxy with ADOMD.NET
37. CTRHOST-4: phase 4, upgrades by image, with a way back
38. CTRHOST-5: phase 4, the host API versioned, the call matrix, other commands through the console
39. CTRHOST-6: phase 4, the event log and the configuration, backup and log commands
40. CTRSANDBOX-3: phase 4, gVisor picked up on Linux when it is installed
41. CODECLEANUP-12: phase 4, the protected files' text (in place of the dropped CTRHOST-7)
42. CTRIMAGE-14: phase 4, the rest of the tests' state engine move

Paused until Microsoft releases a stable version of wslc (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable version"): the
host service on Windows with wslc (phase 2, CTRHOST-2, partly merged) and runs from the containers on Windows with wslc (phase 2, CTRSANDBOX-4).
On Windows the suite runs in the keeper's VM (`docs/vm-keeper.md`).
