# BACKUPRESTORE-1 (work in progress)

Built so far (row rewritten to the upgrade part; P2 and P3 written): `backup.yml` (`backup-set/1`) on the console with its copies, `BackupPlan`, the volume copy (`volume-copy/1`) in each snapshot,
the four servers wired, the host's `backups/<service>` mount at `/backup`, the Restore page's Backup set card, Monitoring's backup rows.

Not built yet: tests, docs, the upgrade's way back through the set.

Choices: the machine files (`host.yaml`, the settings files) are not in the set; `instances.yaml` and `state-connections.json` are, with the
console's volume. Keys are never copied.
