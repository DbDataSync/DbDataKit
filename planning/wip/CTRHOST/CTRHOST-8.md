# CTRHOST-8 and CTRHOST-32, checked by hand on the test-domain lab (wip)

Branch backup/ctrhost-8. Inputs on srv1 (C:\ctr31): the images, the host's Linux release and the keeper's win-x64 build, made from dev at
2026-12-20 16:43; no product code changed on dev since (the newest product commit is 12:51). The files of the lab's checks are in
/mnt/data/dbdatakit-lab/ctr8 on the lab machine.

## Built so far
- Snapshot ctr8-base of every VM before the install (note: lab.sh snapshot starts every VM again, cli1 and ssas1 too; they were stopped again).
- Step 1: the service installed (first install 134 s: the VM made and the images loaded; installed again with an SSH key for `core` through
  `--ignition`, 15 s, services healthy after about 3 minutes).

## To do
- Step 2: Windows sign-in from dc1 as spike-user; Step 3: renewal, keys, reboot, stop, uninstall; Step 4: docs.

## Choices
(none yet)
