# CODECLEANUP cleanups (owner, 2026-12-24: "Yes to those")

- [x] 1. `DriverFailures.IncludeDetails` and `Diagnostics__DriverDetails` removed; behaviour is the old default (off). Release note added.
- [ ] 2. `DriverLibrariesPart.Platforms` removed; Sync.Libraries references Runner.Abstractions and uses `RuntimePlatforms`.
- [ ] 3. `test_zz_git_config_untouched`: cause to find.

Choices: the platform list stays in Runner.Abstractions (what a Runner and its publishers share); Sync.Libraries gains a reference to it
(its closure gains only Runner.Abstractions and Scheduling). Example: a publish for `osx-arm64` is refused naming `win-x64, linux-x64`.
