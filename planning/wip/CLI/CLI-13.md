# CLI-13 (work in progress)

Built so far: view tasks `inspect`, `monitor`, `semantic_check` (the command `connection check`; `check` is the quality task's name) and
`key_map_show` in the refresh package; operations `init` (`upgrade` input; dry run prints the script), `publish` (dry run says what it would store)
and `key_map_repair` (dry run without `--apply`; `reason` required) in the operations package. Every operation that runs a command records its
document as the step `operation-result` (apply_plan, ack and sample_data too).

Left: unit tests, conformance tests on engines, the Workspace's Runs tab listing the new views, docs, subject row.
