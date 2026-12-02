# SANDBOX-21 work in progress

Built: folders, projects, namespaces and packages renamed to `DbDataKit.Jobs*`; references, slnx/slnf, templates, docs and comments; "the kit"
wording replaced; `DBD-INT-RENAMED` finding in the csx build; `scripts/check_kit_name.py` with its test and the repo-checks step; release note.

Not yet: full build and suites.

Defaults:
- The `package/1` key `built_against.kit` keeps its name (the format is frozen). Example: a package built today still writes
  `built_against: { kit: "1" }`; the C# property is `BuiltAgainst.Jobs`.
- `planning/README.md` line 44 says "the kit" (only the owner's sessions edit it): in `scripts/kit_name_baseline.txt`.
