# Running the SSAS tests in this repository's CI

[ssas.md](ssas.md) is QIS's record of how a Tabular server was found, what it needed and what the first runs showed; it stays as it was imported. This is how the suite runs it now.

- **What runs where.** The SSAS source of the sample catalog (`ssas_finance`) is emitted as DAX. On the Linux jobs and on a developer machine without a server it runs on the DuckDB stand-in. With `DBDATAKIT_TEST_SSAS` set (the connection string of an instance without a catalog, such as `Data Source=localhost:2383`), `EngineConformanceTests` deploys `conformance/ssas/model.tmsl.json` of `DbDataKit.Semantic.Tests` as database `qis_budget` and runs every fixture, in the three subtotal modes, with `SsasExecutor` (`DbDataKit.Semantic.Ssas`) for that source. `DBDATAKIT_TEST_REQUIRE_SSAS=true` fails the tests instead of skipping them.
- **The job.** `semantic-ssas` in `.github/workflows/shared-ci.yml`. It runs on a pull request only when the pull request changes `Emit/DaxEmitter.cs`, `conformance/ssas/` (the model) or `DbDataKit.Semantic.Ssas` (job `ssas-changes` decides; owner's decision 2026-10-27), and by hand (Actions, "DbDataKit CI", Run workflow, `ssas` on; `ssas_probe` runs only `SsasProbe`, which writes what a set of DAX shapes returned to `ssas-probe.txt`). It installs Analysis Services Tabular with Chocolatey on `windows-2022` (about 3 minutes), reads the instance's port from `msmdsrv.port.txt`, runs the suite and groups failures by cause from the TRX file. Run it after a change to the DAX emitter, the catalog's DAX bindings, the model or `SsasExecutor`. QIS's last runs of the same steps passed all 503 tests (run 12, 2026-10-27).
- **Recording a session (J20).** With the manual input `ssas_record` on (together with `ssas`), the job also runs `SsasRecordingTests`: the XMLA forwarder (`Shared/tools/DbDataKit.Tools.XmlaForwarder`) listens on a free port in front of the instance, the ADOMD.NET client runs two DAX queries through it, and the recording is uploaded as the artifact `xmla-recording` (per connection the raw bytes each way, the readable text found in them, and `session.jsonl`). The test asserts bytes both ways on at least one connection; whether the DAX is readable in the client stream is only reported (`summary.txt`), because it is not known whether the protocol compresses it. It never runs on a pull request. This step has not run on a Windows runner yet.
- **Left out on purpose:** the `bootstrapper` install method of QIS's workflow (it hung in three runs; Chocolatey is the method that works). The self-hosted VM in ssas.md is still the fallback if hosted installs stop working.
- **Always on, everywhere:** `SsasModelTests` keeps the model from drifting from the seed data and from the catalog's DAX names.
- **Decided:** no nightly run. **Not decided here:** the Windows job of J16 that hosts the executor in Gateway.

## In the test-domain lab

CI's job installs Analysis Services as a local administrator on a fresh runner, so it cannot test anything that depends on a domain. The test-domain lab
(`testenv/windows-domain`, its README, "Analysis Services") has a VM, `ssas1`, with Analysis Services in Tabular mode, built by the lab's playbook: the
service runs as the domain account `LAB\svc-ssas`, which has the SPNs `MSOLAPSvc.3/ssas1.lab.test` and `MSOLAPSvc.3/ssas1`, so clients sign in with Kerberos.
The version is the SQL Server 2022 Developer full ISO at a fixed Microsoft address, named and hashed once in the lab's `lab.conf` (`SSAS_ISO_URL`, `SSAS_ISO_SHA256`). Setup accepts the Developer edition's licence terms, which the lab's owner accepted.

- **The variables of the suite in the lab:** `DBDATAKIT_TEST_SSAS=Data Source=ssas1.lab.test` and `DBDATAKIT_TEST_REQUIRE_SSAS=true`, set for the suite's process by
  `lab.sh ssas-suite`. The connection string has no user or password: the suite runs as the domain user `LAB\ssas-admin`, a server administrator, and Analysis
  Services takes that identity from the Kerberos sign-in.
- **The known state:** `lab.sh ssas-reset` deletes every database on the instance, deploys `conformance/ssas/model.tmsl.json` of the checkout, processes it and adds
  the database roles. The suite deploys the same model again when it starts, so the roles exist only between the reset and the suite.
- **The roles:** a domain user in a domain group for each of these: read-only, read with row-level security (the West region only), read and process, database
  administrator, and server administrator, and a user with no role. `lab.sh ssas-check` signs in as each of them from the member server `srv1` and requires the
  result each role gives: the rows it reads, whether a processing command and a change of the database are accepted, and a Kerberos ticket for the service in the
  sign-in. A user with no role gets no access to the database. The processing and administrator roles are the ones a read-only source has to refuse.
- **The result:** the suite passes there with the same counts as the CI job: every test that needs Analysis Services passes, and the fixtures of the SQL Server and
  PostgreSQL engines are skipped because those engines are not set up on `srv1`.
