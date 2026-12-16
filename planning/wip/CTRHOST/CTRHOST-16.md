# CTRHOST-16: the host's master key sealed to the TPM on Linux

Built: `master_key: tpm` in the host's settings file seals the master key with `systemd-creds encrypt --with-key=tpm2` (protector kind 5 of
the key ring); `dbdatakit check` and `serve` refuse a machine without a TPM 2.0. Tests with a fake `systemd-creds` pass (HostKeyTests).

Not yet: the docs section in docs/host-service.md, release notes, the formats note, the subject row, the suite runs and premerge.

Waits on nothing outside: this machine has no TPM (`systemd-creds has-tpm2` says partial, exit 27) and no swtpm, so the real seal is not run here.
