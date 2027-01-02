# RELEASES-23 (work in progress)

Built so far: nothing yet.

Plan:
- `build-replications/1` records whether each referred mapping's replication is continuous (`continuous`), so the compile and the Runner know.
- `loads.yml` gets a `replications:` section: one step per mapping of a periodic replication that a loaded model reads, with the models that read it.
- `connection refresh` runs the steps a run's loads read before those loads, through a starter the Runner task gives (`Run.StartTaskAsync`).
- `preflight` asks the Runner whether each start would be allowed (a new protocol call `CheckStart`) and warns for each refusal.

Open questions: none yet.
