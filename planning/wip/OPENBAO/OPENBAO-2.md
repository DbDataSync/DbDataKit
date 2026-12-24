# OPENBAO-2 (last part): Raft health, snapshots, CI

Built so far: nothing yet on this branch.

Plan:
- raft and snapshot links of the node, recorded in the host's LinkBook, given to the console in the host API's `health` answer and shown by the
  console's `GET /api/v1/links` (Monitoring), and by `dbdatakit status`.
- `vault.backup_directory` in host.yaml: one snapshot a day, newest 14 kept.
- Docker tests: three nodes with one stopped, two zones, restart unseals.

Open questions: none yet.
