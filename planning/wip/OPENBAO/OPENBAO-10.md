# OPENBAO-10 work in progress

Building: audit device in the node's config, host rotation, retention, disk warning, syslog copy, search operation, settings editor.
Checked on a real node: a declared device cannot be disabled or added through sys/audit; SIGHUP reopens the file; a device added to the
configuration of an existing cluster is enabled at the next reload.
