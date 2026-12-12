# CTRIMAGE-3: work in progress

## Built so far

- `SuiteEnvironment.VolumeVariable`/`VolumeFolder` (`DBDATAKIT_VOLUME_<X>`, else the data folder), with its test.
- The console, the Runner, the Workspace and the Gateway keep their working files in the volume and their settings, join request, FIRST-RUN and
  logs in the data folder; the start checks and makes the volume folder.
- The images set `DBDATAKIT_VOLUME_<X>=/volume`; the Gateway's image turns its local channel on in `/volume/run/local`.
- `dist/compose/services.yml` and `quickstart.yml` mount `<service>-data` and `<service>-volume`; `check.sh` checks where the files are, that no
  container mounts another's folders and that the Gateway's channel answers.
- docs/install.md "The data folder and the volume"; docs/testing-environment.md "Developing on Windows".

## Not built yet

- Builds and test runs; release notes; the subject's row.

## Defaults taken

- D1. The second folder setting is `DBDATAKIT_VOLUME_<X>`; unset, the volume's files stay in the data folder.
- D2. In the images the data folder is `/data` (as before) and the volume `/volume`.
- D3. The Gateway's image turns the local channel on.
- D4. The console's configuration repository (connections, agents, skills, bindings) is on the volume.

## Open questions

- Q1. The Gateway's configuration repository `config/` is a git repository on the data folder; on wslc a host folder is seen as root with mode 777,
  so git may refuse it for its owner.
