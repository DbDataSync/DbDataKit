#!/usr/bin/env bash
# Builds the whole solution with the trial analyzers (trial branch only) and writes every warning to codequality-trial/out/warnings.log.
# Warnings-as-errors is off for this build only, so each rule's findings are counted, not stopped at. Then: python3 -I codequality-trial/count.py
set -u
here="$(cd "$(dirname "$0")" && pwd)"; root="$(dirname "$here")"
mkdir -p "$here/out"
cd "$root" && "$root/scripts/build-slot.sh" dotnet build DbDataKit.slnx --no-incremental \
  -p:CodeQualityTrial=true -p:TreatWarningsAsErrors=false -p:MSBuildTreatWarningsAsErrors=false -p:CodeAnalysisTreatWarningsAsErrors=false \
  -p:SkipWebBuild=true -nologo -clp:ErrorsOnly "-flp:WarningsOnly;Verbosity=minimal;LogFile=$here/out/warnings.log" \
  "-flp1:ErrorsOnly;Verbosity=minimal;LogFile=$here/out/errors.log" > "$here/out/console.log" 2>&1
