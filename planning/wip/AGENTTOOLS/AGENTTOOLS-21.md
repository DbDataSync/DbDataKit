# AGENTTOOLS-21 (work in progress)

Built: `ConsoleMcp` holds an approved step's output with the time it ran, on the `TimeProvider` registered with the console (the system clock
otherwise); `approval_status` removes it on the first read, and an output 24 hours old or more is dropped on every run and read. Tests in
`ConsoleMcpTests`: read once then gone, gone after 24 hours on a moved clock, the agents' record never holds the invitation link. Release note added.

Left: remove the row from the subject; delete this file.

Open questions: none. Defaults: none that the owner's answer (P28) does not already settle.
