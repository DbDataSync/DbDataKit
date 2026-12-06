# CTRIMAGE-6: the programs renamed dbdatakit-<service> (work in progress)

## Built so far

- The four programs' assembly names, `Program` constants and `dist.json` `exe` entries: `dbdatakit-console`, `dbdatakit-gateway`,
  `dbdatakit-runner`, `dbdatakit-workspace`.
- `SuiteService` keeps the service's name (`Name`, the product id: systemd unit, Linux user, log folder, failure file) apart from its
  `Program`; `dist/suite_services.py` reads both.
- Commands typed in docs, scripts, workflows, usage texts and messages, by a context-sensitive rewrite (a program name followed by one of its nouns, or
  a `.dll`/`.exe` file name), then reviewed by hand.

## Not built yet

- `scripts/check_program_names.py`, the release note, the remaining tests, the development instance run.

## Defaults taken

(none yet)

## Open questions

(none yet)
