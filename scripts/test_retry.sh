#!/usr/bin/env bash
# Runs scripts/test_retry.py with the Python the machine has: python3 on Linux, python on a Windows runner (Git Bash), so a workflow step runs
# the same line on both.
# Design: docs/ci-lessons.md#retries-and-the-retry-report
set -euo pipefail
py=$(command -v python3 || command -v python)
exec "$py" -I "$(dirname "${BASH_SOURCE[0]}")/test_retry.py" "$@"
