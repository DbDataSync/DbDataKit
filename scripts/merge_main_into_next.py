#!/usr/bin/env python3
"""Brings `next` up to date with `main`: merges `main` into `next` and pushes the result, never forced.

Code reaches `main` through `next`, while planning and docs go to `main` straight away, so `next` falls behind `main` whenever a planning or docs
commit lands. The workflow `merge-main-into-next.yml` runs this on every push to `main`:

  - `next` already contains `main`: nothing to do;
  - `next` is behind `main` with nothing of its own: `next` is fast-forwarded to `main`;
  - otherwise: `main` is merged into `next` with a merge commit, and the merge is pushed. When `next` moved during the run (a pull request merged into
    it), the push is refused; the run fetches again and repeats, a few times.

When the merge conflicts, nothing is pushed and `next` stays where it was: the run fails and names the conflicting files, so a person resolves it.
Dry run unless --apply. Run from a clone with both branches on the remote:

  python3 -I scripts/merge_main_into_next.py [--apply] [--remote origin] [--tries 3]

Design: docs/ci-lessons.md#the-next-branch
"""
import argparse
import os
import subprocess
import sys

MAIN = "main"
NEXT = "next"


def git(*args, check=True):
    result = subprocess.run(["git", *args], capture_output=True, text=True)
    if check and result.returncode != 0:
        raise SystemExit(f"git {' '.join(args)} failed: {result.stderr.strip()}")
    return result


def rev(ref):
    result = git("rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}", check=False)
    return result.stdout.strip() if result.returncode == 0 else None


def is_ancestor(commit, of):
    return git("merge-base", "--is-ancestor", commit, of, check=False).returncode == 0


def fetch(remote):
    """Fetch both branches; a missing `next` is reported by the caller, so only `main` must be there."""
    git("fetch", "--quiet", remote, f"+refs/heads/{MAIN}:refs/remotes/{remote}/{MAIN}")
    got = git("fetch", "--quiet", remote, f"+refs/heads/{NEXT}:refs/remotes/{remote}/{NEXT}", check=False)
    if got.returncode != 0:
        git("update-ref", "-d", f"refs/remotes/{remote}/{NEXT}", check=False)


def conflicted_files():
    out = git("diff", "--name-only", "--diff-filter=U", check=False).stdout
    return [line for line in out.splitlines() if line]


def attempt(remote, apply):
    """One try: ("done" | "conflict" | "moved" | "missing", message, conflicting files)."""
    fetch(remote)
    main_sha = rev(f"{remote}/{MAIN}")
    next_sha = rev(f"{remote}/{NEXT}")
    if next_sha is None:
        return ("missing", f"The branch '{NEXT}' does not exist on {remote}. Create it from {MAIN}: git push {remote} {remote}/{MAIN}:refs/heads/{NEXT}", [])
    short_main, short_next = main_sha[:12], next_sha[:12]
    if is_ancestor(main_sha, next_sha):
        return ("done", f"'{NEXT}' ({short_next}) already contains '{MAIN}' ({short_main}); nothing to do.", [])
    if is_ancestor(next_sha, main_sha):
        if not apply:
            return ("done", f"Would fast-forward '{NEXT}' from {short_next} to '{MAIN}' ({short_main}).", [])
        pushed = git("push", remote, f"{main_sha}:refs/heads/{NEXT}", check=False)
        if pushed.returncode != 0:
            return ("moved", f"Fast-forwarding '{NEXT}' was refused: {pushed.stderr.strip()}", [])
        return ("done", f"Fast-forwarded '{NEXT}' from {short_next} to '{MAIN}' ({short_main}).", [])
    git("checkout", "--quiet", "--detach", next_sha)
    merged = git("merge", "--no-ff", "--no-edit", "-m", f"Merge {MAIN} ({short_main}) into {NEXT}", main_sha, check=False)
    if merged.returncode != 0:
        files = conflicted_files()
        git("merge", "--abort", check=False)
        if not files:
            return ("conflict", f"Merging '{MAIN}' ({short_main}) into '{NEXT}' ({short_next}) failed: {merged.stderr.strip() or merged.stdout.strip()}", [])
        return ("conflict", f"Merging '{MAIN}' ({short_main}) into '{NEXT}' ({short_next}) conflicts in {len(files)} file(s). Nothing was pushed; "
                f"'{NEXT}' is unchanged.", files)
    merge_sha = rev("HEAD")
    if not apply:
        return ("done", f"Would push the merge of '{MAIN}' ({short_main}) into '{NEXT}' ({short_next}) as {merge_sha[:12]}.", [])
    pushed = git("push", remote, f"{merge_sha}:refs/heads/{NEXT}", check=False)
    if pushed.returncode != 0:
        return ("moved", f"Pushing the merge was refused: {pushed.stderr.strip()}", [])
    return ("done", f"Merged '{MAIN}' ({short_main}) into '{NEXT}' ({short_next}) and pushed {merge_sha[:12]}.", [])


def run(remote="origin", apply=False, tries=3):
    """Returns (exit code, lines to print). A refused push is tried again, because a pull request may have merged into `next` meanwhile."""
    lines = []
    for number in range(1, tries + 1):
        state, message, files = attempt(remote, apply)
        lines.append(message)
        lines.extend(f"  {name}" for name in files)
        if state == "done":
            return 0, lines
        if state == "missing":
            return 2, lines
        if state == "conflict":
            lines.append(f"Resolve it by hand: merge '{MAIN}' into a branch made from '{NEXT}', resolve the files above, and merge that branch into "
                         f"'{NEXT}' by a pull request (docs/ci-lessons.md, \"The next branch\"). This run never forces '{NEXT}'.")
            return 1, lines
        if number < tries:
            lines.append(f"'{NEXT}' moved during the run; trying again ({number + 1} of {tries}).")
    return 1, lines


def summary(code, lines):
    """Write the outcome to the job summary when the run is in GitHub Actions, so a failure says why on the run's page."""
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if not path:
        return
    title = "Merged" if code == 0 else "Not merged"
    with open(path, "a", encoding="utf-8") as f:
        f.write(f"### {title}: {MAIN} into {NEXT}\n\n```\n" + "\n".join(lines) + "\n```\n")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--apply", action="store_true", help="push the result (the default is a dry run)")
    parser.add_argument("--remote", default="origin")
    parser.add_argument("--tries", type=int, default=3, help="how many times to try when the push is refused because next moved")
    args = parser.parse_args(argv)
    code, lines = run(args.remote, args.apply, max(1, args.tries))
    for line in lines:
        print(line, file=sys.stderr if code else sys.stdout)
    if code and os.environ.get("GITHUB_ACTIONS") == "true":
        print(f"::error::{lines[0] if lines else 'merging main into next failed'}")
    summary(code, lines)
    return code


if __name__ == "__main__":
    sys.exit(main())
