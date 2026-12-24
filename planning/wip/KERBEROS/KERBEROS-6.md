# KERBEROS-6 (with CODECLEANUP-3 and CODECLEANUP-4 on the same branch)

Built: KERBEROS-6's move (waits for the pull request's `kerberos-domain` run); CODECLEANUP-4; CODECLEANUP-3's comments and docs.

Left: the KERBEROS-6 row leaves the subject once the job passed on the pull request.

Choices: the Docker Hub images of `kerberos-domain` (ubuntu:24.04, postgres:17) come through mirror.gcr.io (docs/ci-lessons.md, "Infrastructure"); a pull request
that changes the spike's files runs the job.
