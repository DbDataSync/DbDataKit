# CTRIMAGE-7: the test-domain lab (work in progress)

## Built so far

- `testenv/windows-domain/`: `README.md` (the owner's steps from a bare Ubuntu machine to `spike.ps1 check` on `srv1`, reset and removal),
  `lab.sh`, `lab.conf`, `packer/` (the template, the two unattend templates, the guest scripts), `ansible/` (`site.yml`, `spike.yml` and the
  roles `base`, `domain_controller`, `domain_member`, `spike_identity`, `wsl`, `sql_server`, `iis_windows_auth`, `spike_package`).
- `docs/testing-environment.md`: a section that points at the lab.
- Checked here, with no KVM: `shellcheck` on `lab.sh`; `packer init`, `fmt -check` and `validate` (core and desktop); both unattend templates
  rendered by `packer console` and well-formed (`xmllint`); a Packer build up to QEMU's start (the lab CD's layout, the rendered unattend files on
  it, QEMU's command line), stopped where KVM is missing; `virt-xml-validate` on the network and both domains; `lab.sh`'s libvirt steps against
  a local libvirtd with the domain type set to `qemu` (pool, network, base volumes uploaded, overlays on them, define, start under TCG,
  snapshot, revert, status, destroy with images); `lab.sh init` and `preflight` in a scratch folder; the settings' validation errors;
  `ansible-playbook --syntax-check` of both playbooks; `ansible-lint` with the production profile; the roles' defaults evaluated against the
  generated inventory.

- Brought up to date with `main` (2026-12-10, about 150 commits): the spike package (`Shared/tests/DbDataKit.Containers.Spike`, S25),
  testenv's Samba AD domain and its section in `docs/testing-environment.md` arrived there. The lab follows them:
  - the SPN host is `spike-app` (`spike-app.lab.test`), the name the spike's README uses for `SpnHost`;
  - the README's "Run the spike in the lab" follows the spike's eleven steps with the lab's names: revert, `lab.sh spike`, `check`, `install`
    and `run` on `srv1`, `remote-check.ps1` as `LAB\spike-user` on `dc1` (SConfig's "Exit to command line"), the restart of `srv1` with
    `win_reboot` and `after-reboot`, the soak (no revert, stop or snapshot meanwhile), `collect` and the fetch of `results.zip`;
  - SQL Server takes at most 4 GB (`sql_server_max_memory_mb`, `/SQLMAXMEMORY`), so the spike's session (4 GB) and S25's second session (2 GB)
    fit in `srv1`'s 16 GB;
  - the workflow's full name and the artifact's 30 days are in the README.
- For the owner's first run: the README starts from `git clone`, adds `curl` to the packages, says what a passing `preflight` and `up` print,
  and has "What to send back when a step fails". `lab.sh` writes a log per command to `$LAB_DIR/logs/` (and Packer's detailed log per image),
  with every password of `secrets.yml` replaced by its name on the screen and in the logs; `up` ends with `lab.sh status`.
- Checked again on 2026-12-10, with no KVM: `shellcheck -x lab.sh`; `packer fmt -check` and `validate` (core and desktop, Packer 1.14.2 with
  the QEMU plugin 1.1.8); both unattend templates rendered by `packer console` (the password shows as `<sensitive>` there) and well-formed;
  `ansible-playbook --syntax-check` of both playbooks and `ansible-lint` (production profile, ansible-core from pip) with the collections
  `lab.sh init` installs; the roles' defaults evaluated against the generated inventory (the settings written into `spike.settings.psd1`, and
  each key matched against main's `spike.settings.psd1`); `lab.sh init`, `preflight` and the logs' redaction in a scratch folder (generated
  passwords, and a typed one with `.`, `/`, `+`, `%`, `@`, `=`, `:`, `,`, `-`). Not run again: the libvirt steps under TCG (this machine has no
  libvirtd now; `lab.sh`'s libvirt functions did not change).

## Left

- The owner's first run on the Ubuntu 26.04 machine: `lab.sh up`, then `lab.sh spike <zip>` and `spike.ps1 check` on `srv1`. Never run so far:
  Windows Setup with the unattend files, the virtio drivers in Windows, WinRM for Packer, Windows Update in the build, sysprep and the first
  start of a clone, every Ansible role against Windows, the policy edit for the test group, WSL and wslc in `srv1` (nested virtualization),
  SQL Server's install, IIS, chrony serving the lab, the snapshot and revert of running Windows VMs.
- After that run: fixes it needs, and the row's "Done when" (the steps and the result in the README).

## Answered by the owner

- CTRIMAGE-P8 to CTRIMAGE-P12 confirmed as chosen, with a third VM allowed if it fits 32 GB of RAM: recorded in the README ("What the lab has",
  "Memory"), `lab.conf` (the commented `cli1` line, the SQL Server and Windows update comments) and `planning/CI.md` (the follow-up for
  `testenv/windows-domain/**`).

## Settings chosen, not proposals (each is a line in lab.conf or in a role's defaults)

- The domain `lab.test` (`LAB`), the network 192.168.150.0/24, `dc1` at .10 and `srv1` at .20, the bridge `virbr-dbdlab`.
- The spike's names: `svc-dbdatakit`, the SPN host `spike-app.lab.test`, `spike-user` in `spike-users` (the names the spike's README uses as
  examples).
- Passwords generated by `lab.sh init` (`--ask` to type them), kept in `~/.local/share/dbdatakit-lab/secrets.yml`.
- VNC for the VMs' screens rather than SPICE, and the standard VGA display, so the host needs no SPICE modules.
- SQL Server's memory limit, 4 GB (`sql_server_max_memory_mb` in the role's defaults).

## Defaults taken (to become proposals if the branch is made ready before the owner's run)

- The lab leaves out S23 (`linux-check.sh`) and S20's PostgreSQL sign-in: CI runs both on every run of "Sandbox wslc check", in the Linux job
  against testenv's Samba domain. Example: the owner's `results.md` shows S20's PostgreSQL part `skipped` and has no S23 record. The other
  option: `lab.sh` installs Docker on the Ubuntu host and points its resolver at `dc1`, or a Linux VM joins the lab, so `linux-check.sh` runs
  against the Windows domain (more work and a third kind of VM; it would test the same Kerberos path against Windows instead of Samba).

## Open questions

- How the task finishes. Its "Done when" is the owner's run, which no session can do. Option: the branch merges now with the lab as written, and
  the owner's first run with its fixes moves into CTRIMAGE-12 ("the owner's run of the spike in the test-domain lab"), whose row would then say
  that fixes to `testenv/windows-domain/` found by the run are part of it. Recommendation in the worker's report; not decided here.
