# CONTAINERS

The four services run from one Linux image under a small host service, the same way on Linux and on Windows; a Windows ODBC proxy and Kerberos
sign-in cover what a Linux container cannot reach on its own (design: [CONTAINERS/DIRECTION.md](CONTAINERS/DIRECTION.md)).

1. CTRIMAGE-1: check wslc for production use
2. KERBEROS-1: check Kerberos from a keytab in a Linux container
3. CTRIMAGE-2: one image for the four services
4. CTRIMAGE-3: configuration on a host folder, data on volumes
5. CTRIMAGE-4: SQLite removed as a state engine
6. CTRIMAGE-5: the old install paths and Windows jobs removed
7. CTRHOST-1: the host service on Linux
8. CTRHOST-2: the host service on Windows with wslc
9. CTRHOST-3: the master key handed in by the host
10. CTRSANDBOX-1: sandboxed runs started by the host service
11. CTRSANDBOX-2: run folders on a shared volume, the relay for runs removed
12. CTRHOST-4: upgrades by image, with a state backup
13. CTRHOST-5: the host API versioned, other commands found through the console
14. CTRHOST-6: the event log and the configuration, backup and log commands
15. CTRSANDBOX-3: gVisor picked up on Linux when it is installed
16. ODBCPROXY-1: the proxy's read-only protocol
17. ODBCPROXY-2: the proxy as a paired Windows service, x64 and x86
18. ODBCPROXY-3: the proxy's configuration published by the console
19. ODBCPROXY-4: the Runner and the Gateway read through the proxy
20. KERBEROS-2: a Kerberos account from a password
21. KERBEROS-3: SQL Server, PostgreSQL and HTTP sign in with it
22. KERBEROS-4: SMB file connections through libsmbclient
23. CTRHOST-7: the waiting text copied into the protected files
