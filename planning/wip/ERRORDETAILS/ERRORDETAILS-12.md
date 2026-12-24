# ERRORDETAILS-12 leftovers (branch backup/errordetails-catches)

Built so far:
- the catches dev brought during the last merges of ERRORDETAILS-12 (Files' ContentFolder and FileLinks, ConsoleMachineJoin, HostVaultNode,
  ServiceHost, WorkspaceBuilds, HostProgram.cs) are recoveries, a retry or an edge; their counts lowered, the stale line of the Runner's
  FileLinks.cs (the file moved to DbDataKit.Files) deleted.
- recovery and retry catches that logged only the message or the type now log the whole exception.

Not yet: build and suites; checks.
