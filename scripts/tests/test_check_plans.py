import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_plans as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


def index(*rows):
    return ("# Planning\n\n| # | Subject | Goal | Status | Assigned |\n| --- | --- | --- | --- | --- |\n"
            + "".join(f"| {i + 1} | [{slug}]({slug}.md) | goal | queued | unassigned |\n" for i, (slug, n) in enumerate(rows)))


def subject(slug, tasks=(), proposals=(), needs=""):
    rows = "".join(f"| {slug}-{n} | what | {dep} | S | a test |\n" for n, dep in tasks)
    props = "".join(f"### {slug}-P{n}: a question\n\nScenario.\n\n" for n in proposals)
    return (f"# {slug}\n\n## Goal\n\nx\n\n## Tasks\n\n| Task | What | Depends on | Size | Done when |\n| --- | --- | --- | --- | --- |\n{rows}\n"
            f"## Needs from other subjects\n\n{needs}\n\n## Proposed decisions\n\n{props}")


GOOD = {
    "planning/README.md": index(("ALPHABETA", 2), ("GAMMADELTA", 1)),
    "planning/ROLES.md": "# Roles\n",
    "planning/ALPHABETA.md": subject("ALPHABETA", [(1, "none"), (2, "ALPHABETA-1")], [1]),
    "planning/GAMMADELTA.md": subject("GAMMADELTA", [(1, "ALPHABETA-2")], needs="- ALPHABETA-1: the thing; see ALPHABETA-P1."),
    "docs/a.md": "See [the plan](../planning/ALPHABETA.md).\n",
}


class CheckPlans(unittest.TestCase):
    def problems(self, changes=None, drop=()):
        files = {k: v for k, v in GOOD.items() if k not in drop}
        files.update(changes or {})
        return check.problems(tree(files), rows_since=None)

    def test_a_consistent_planning_folder_passes(self):
        self.assertEqual([], self.problems())

    def test_tasks_that_depend_on_each_other_in_a_cycle_are_refused(self):
        found = self.problems({"planning/ALPHABETA.md": subject("ALPHABETA", [(1, "GAMMADELTA-1"), (2, "ALPHABETA-1")], [1])})
        self.assertEqual(["planning/ALPHABETA.md: the tasks ALPHABETA-1 -> GAMMADELTA-1 -> ALPHABETA-2 -> ALPHABETA-1 depend on each other in a cycle"], found)

    def test_a_follows_in_the_text_must_be_under_depends_on(self):
        row = "| ALPHABETA-2 | Follows ALPHABETA-1 (it exists). What | none | S | a test |\n"
        text = subject("ALPHABETA", [(1, "none")], [1]).replace("| ALPHABETA-1 | what | none | S | a test |\n", "| ALPHABETA-1 | what | none | S | a test |\n" + row)
        self.assertEqual(["planning/ALPHABETA.md: ALPHABETA-2 follows ALPHABETA-1 in its text but does not list it under Depends on"],
                         self.problems({"planning/ALPHABETA.md": text}))
        self.assertEqual([], self.problems({"planning/ALPHABETA.md": text.replace("(it exists). What | none |", "(it exists). What | ALPHABETA-1 |")}))

    def test_a_dependency_on_a_lower_ranked_subject_is_reported_not_refused(self):
        root = tree({**GOOD, "planning/ALPHABETA.md": subject("ALPHABETA", [(1, "GAMMADELTA-1"), (2, "ALPHABETA-1")], [1]),
                     "planning/GAMMADELTA.md": subject("GAMMADELTA", [(1, "none")], needs="- ALPHABETA-1: the thing; see ALPHABETA-P1.")})
        self.assertEqual([], check.problems(root, rows_since=None))
        self.assertEqual(["ALPHABETA-1 (rank 1) depends on GAMMADELTA-1 (rank 2)"], check.priority_report(root))
        self.assertEqual([], check.priority_report(tree(GOOD)))

    def test_a_subject_missing_from_the_index_is_named(self):
        found = self.problems({"planning/README.md": index(("ALPHABETA", 2))})
        self.assertTrue(any("does not list the subject planning/GAMMADELTA.md" in p for p in found), found)

    def test_an_index_line_without_its_file_is_named(self):
        found = self.problems({"planning/README.md": index(("ALPHABETA", 2), ("GAMMADELTA", 1), ("EPSILONZETA", 0))})
        self.assertTrue(any("links EPSILONZETA.md, which does not exist" in p for p in found), found)

    def with_subject(self, slug, tasks=(), proposals=(), needs=""):
        files = {"planning/README.md": index(("ALPHABETA", 2), ("GAMMADELTA", 1), (slug, 0)),
                 f"planning/{slug}.md": subject(slug, tasks, proposals, needs)}
        return self.problems(files)

    def test_a_lower_case_or_digit_first_slug_is_refused(self):
        for slug in ("Short", "9LIVES"):
            found = self.with_subject(slug)
            self.assertTrue(any(f"the slug '{slug}' must be capitals and digits, starting with a letter" in p for p in found), found)

    def test_a_short_slug_passes_with_its_tasks_and_proposals(self):
        found = self.with_subject("SEO4", [(1, "none"), (2, "SEO4-1")], [1], needs="- ALPHABETA-1: the thing; see SEO4-P1.")
        self.assertEqual([], found)

    def test_a_slug_of_the_longest_allowed_length_passes(self):
        slug = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"[:check.SLUG_MAX]
        self.assertEqual([], self.with_subject(slug, [(1, "none")]))

    def test_a_new_slug_longer_than_the_limit_is_refused(self):
        slug = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"[:check.SLUG_MAX + 1]
        found = self.with_subject(slug)
        self.assertIn(f"planning/{slug}.md: the slug '{slug}' has {check.SLUG_MAX + 1} characters; a slug has at most {check.SLUG_MAX}", found)

    def test_a_long_slug_named_before_the_limit_passes(self):
        self.assertEqual([], self.with_subject("WORKSPACEISOLATION", [(1, "none")]))

    def test_a_task_of_a_short_slug_that_does_not_exist_is_named(self):
        found = self.with_subject("SEO4", [(1, "SEO4-7")])
        self.assertIn("planning/SEO4.md: names SEO4-7, which is not a task of any subject", found)

    def test_short_words_with_a_number_that_are_not_slugs_are_not_ids(self):
        found = self.with_subject("SEO4", [(1, "none")], needs="- hashes are SHA-256 in UTF-8, tested on N-1.")
        self.assertEqual([], found)

    def test_a_task_with_another_subjects_prefix_is_refused(self):
        found = self.problems({"planning/GAMMADELTA.md": subject("GAMMADELTA", [(1, "none")]) + "\n| ALPHABETA-9 | x | none | S | t |\n"})
        self.assertTrue(any("task ALPHABETA-9 does not start with the slug GAMMADELTA" in p for p in found), found)

    def test_a_task_id_used_twice_is_refused(self):
        found = self.problems({"planning/ALPHABETA.md": subject("ALPHABETA", [(1, "none"), (1, "none")], [1])})
        self.assertTrue(any("task ALPHABETA-1 is also in" in p for p in found), found)

    def test_a_need_naming_a_task_that_does_not_exist_is_named(self):
        found = self.problems({"planning/GAMMADELTA.md": subject("GAMMADELTA", [(1, "none")], needs="- ALPHABETA-7: missing")})
        self.assertTrue(any("names ALPHABETA-7, which is not a task" in p for p in found), found)

    def test_a_proposed_decision_with_another_prefix_or_twice_is_refused(self):
        text = subject("GAMMADELTA", [(1, "none")]) + "\n### ALPHABETA-P4: x\n\n### GAMMADELTA-P1: y\n\n### GAMMADELTA-P1: z\n"
        found = self.problems({"planning/GAMMADELTA.md": text})
        self.assertTrue(any("proposed decision ALPHABETA-P4 does not start with the slug GAMMADELTA" in p for p in found), found)
        self.assertTrue(any("proposed decision GAMMADELTA-P1 is also in" in p for p in found), found)

    def test_a_reference_to_a_proposal_that_does_not_exist_is_named(self):
        found = self.problems({"planning/GAMMADELTA.md": subject("GAMMADELTA", [(1, "ALPHABETA-P8")])})
        self.assertTrue(any("names ALPHABETA-P8, which is not a proposed decision" in p for p in found), found)

    def test_a_document_that_names_docs_plans_is_refused(self):
        found = self.problems({"DbDataKit/README.md": "See `docs/plans/35-isolation.md`.\n", "docs/b.md": "[old](plans/26-app.md)\n"})
        self.assertTrue(any(p.startswith("DbDataKit/README.md: names docs/plans/") for p in found), found)
        self.assertTrue(any(p.startswith("docs/b.md: names docs/plans/") for p in found), found)

    def test_a_link_to_a_deleted_subject_is_refused(self):
        found = self.problems({"docs/c.md": "Owned by [OLDSUBJECT](../planning/OLDSUBJECT.md).\n"})
        self.assertTrue(any("docs/c.md: links ../planning/OLDSUBJECT.md, which does not exist" in p for p in found), found)

    def test_wip_notes_are_not_read_here(self):
        self.assertEqual([], self.problems({"planning/wip/ALPHABETA/ALPHABETA-1.md": "# notes\n- names NOSUCHTASK-3\n"}))

    def test_the_parked_file_needs_no_index_row_and_may_be_linked(self):
        parked = "# Parked\n\n## Offline installer\n\nThe whole design; it was ALPHABETA-2 before it was parked.\n"
        found = self.problems({
            "planning/PARKED.md": parked,
            "planning/README.md": index(("ALPHABETA", 2), ("GAMMADELTA", 1)) + "\nParked work: [PARKED](PARKED.md).\n",
            "planning/ALPHABETA.md": subject("ALPHABETA", [(1, "none"), (2, "ALPHABETA-1")], [1]) + "See [parked](PARKED.md#offline-installer).\n",
        })
        self.assertEqual([], found)

    def test_the_parked_file_holds_no_task_rows_or_proposals(self):
        found = self.problems({"planning/PARKED.md": "# Parked\n\n| PARKED-1 | what | none | S | a test |\n\n### PARKED-P1: a question\n"})
        self.assertTrue(any(p.startswith("planning/PARKED.md: has the task row PARKED-1") for p in found), found)
        self.assertTrue(any(p.startswith("planning/PARKED.md: has the proposed decision PARKED-P1") for p in found), found)

    def test_the_parked_file_naming_a_task_that_does_not_exist_is_named(self):
        found = self.problems({"planning/PARKED.md": "# Parked\n\nIt was ALPHABETA-9.\n"})
        self.assertTrue(any("planning/PARKED.md: names ALPHABETA-9, which is not a task" in p for p in found), found)

    def with_rows(self, *rows, baseline=None):
        """The problems with ALPHABETA's task rows replaced by rows of (id number, What cell, Depends on)."""
        text = subject("ALPHABETA", [], [1]).replace("| --- | --- | --- | --- | --- |\n", "| --- | --- | --- | --- | --- |\n" + "".join(
            f"| ALPHABETA-{n} | {what} | {dep} | S | a test |\n" for n, what, dep in rows), 1)
        changes = {"planning/ALPHABETA.md": text}
        if baseline is not None:
            changes["scripts/adapter_rows_baseline.txt"] = baseline
        warnings = []
        found = check.problems(tree({**GOOD, **changes}), False, warnings, rows_since=None)
        return found, warnings

    def test_an_adapter_marker_naming_a_task_of_the_subject_passes(self):
        found, warnings = self.with_rows((1, "Move it to a library; Build uses it through an adapter. Adapter removed by ALPHABETA-2.", "none"),
                                         (2, "Build calls the library directly and the adapter is deleted.", "ALPHABETA-1"))
        self.assertEqual(([], []), (found, warnings))

    def test_an_adapter_marker_naming_a_missing_task_fails_naming_the_file_and_both_ids(self):
        found, _ = self.with_rows((1, "Use it through an adapter. Adapter removed by ALPHABETA-9.", "none"), (2, "what", "ALPHABETA-1"))
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-1 names ALPHABETA-9 as the task that removes its adapter, which is "
                                            "neither a task of ALPHABETA nor merged"), found)

    def test_an_adapter_marker_naming_a_task_of_another_subject_fails(self):
        found, _ = self.with_rows((1, "Use it through an adapter. Adapter removed by GAMMADELTA-1.", "none"), (2, "what", "ALPHABETA-1"))
        self.assertEqual(["planning/ALPHABETA.md: ALPHABETA-1 names GAMMADELTA-1 as the task that removes its adapter, but GAMMADELTA-1 is in "
                          "another subject; the removal task is a task of ALPHABETA"], found)

    def test_a_row_that_says_adapter_without_the_marker_fails(self):
        for what in ("Move it; Build uses it through an adapter.", "Delete the old path (adapter first: the new one runs)."):
            found, _ = self.with_rows((1, what, "none"), (2, "what", "ALPHABETA-1"))
            self.assertEqual(1, len(found), found)
            self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-1 says 'adapter' in its What cell but names no removal task"), found)
        # the word in another cell is not read
        self.assertEqual(([], []), self.with_rows((1, "what", "none"), (2, "what", "ALPHABETA-1 (its adapter)")))

    def test_a_baselined_row_passes_and_a_stale_baseline_line_is_a_warning(self):
        baseline = "# rows\nplanning/ALPHABETA.md: ALPHABETA-1\n"
        self.assertEqual(([], []), self.with_rows((1, "Build uses it through an adapter.", "none"), (2, "what", "ALPHABETA-1"), baseline=baseline))
        found, warnings = self.with_rows((1, "what", "none"), (2, "what", "ALPHABETA-1"), baseline=baseline)
        self.assertEqual([], found)
        self.assertEqual(1, len(warnings), warnings)
        self.assertIn("scripts/adapter_rows_baseline.txt:2: planning/ALPHABETA.md: ALPHABETA-1 no longer needs its line", warnings[0])
        # a new row next to the baselined one still fails
        found, _ = self.with_rows((1, "Build uses it through an adapter.", "none"), (2, "Another adapter.", "ALPHABETA-1"), baseline=baseline)
        self.assertEqual(1, len(found), found)
        self.assertIn("ALPHABETA-2 says 'adapter'", found[0])

    def test_a_row_naming_the_adapter_it_removes_passes_in_any_letter_case(self):
        for what in ("Build calls the library directly and the adapter of ALPHABETA-1 is deleted.", "Remove The Adapter of ALPHABETA-1."):
            found, warnings = self.with_rows((1, "Build uses it through an adapter. Adapter removed by ALPHABETA-2.", "none"),
                                             (2, what, "ALPHABETA-1"))
            self.assertEqual(([], []), (found, warnings), what)
        # the id is case-sensitive: a lower-case id is not one, so the row says "adapter" with nothing that exempts it
        found, _ = self.with_rows((1, "what", "none"), (2, "The adapter of alphabeta-1 is deleted.", "ALPHABETA-1"))
        self.assertEqual(1, len(found), found)
        self.assertIn("ALPHABETA-2 says 'adapter'", found[0])

    def test_a_row_removing_the_adapter_of_an_unknown_task_fails_naming_the_file_and_the_id(self):
        # Without git history the id cannot be proved merged: a problem, or a warning with history_optional.
        found, _ = self.with_rows((1, "what", "none"), (2, "The adapter of ALPHABETA-9 is deleted.", "ALPHABETA-1"))
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-2 removes the adapter of ALPHABETA-9, which is neither a task of a "
                                            "subject nor merged"), found)
        self.assertIn("--history-optional", found[0])

    def test_a_baseline_line_of_a_row_that_names_the_adapter_it_removes_is_a_warning(self):
        baseline = "# rows\nplanning/ALPHABETA.md: ALPHABETA-2\n"
        found, warnings = self.with_rows((1, "Through an adapter. Adapter removed by ALPHABETA-2.", "none"),
                                         (2, "The adapter of ALPHABETA-1 is deleted.", "ALPHABETA-1"), baseline=baseline)
        self.assertEqual([], found)
        self.assertEqual(1, len(warnings), warnings)
        self.assertIn("ALPHABETA-2 no longer needs its line", warnings[0])

    def test_a_task_row_or_proposal_that_queues_a_task_of_its_own_fails(self):
        found, _ = self.with_rows((1, "what", "none"), (2, "The rest is A Task Of Its Own.", "ALPHABETA-1"))
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-2 says 'A Task Of Its Own'; do the work in the task that finds it"),
                        found)
        text = subject("ALPHABETA", [(1, "none"), (2, "ALPHABETA-1")], [1, 2]).replace(
            "### ALPHABETA-P2: a question\n\nScenario.", "### ALPHABETA-P2: a question\n\nScenario.\n\n#### Options\n\nThe larger one is a task of its own.")
        self.assertEqual(["planning/ALPHABETA.md: ALPHABETA-P2 says 'a task of its own'; do the work in the task that finds it (planning/ROLES.md, "
                          "'Follow-up work'): say what is open instead of queuing a task"], self.problems({"planning/ALPHABETA.md": text}))
        # outside a task row or a proposed decision (an open design, the goal) the phrase is not read
        text = subject("ALPHABETA", [(1, "none"), (2, "ALPHABETA-1")], [1]) + "## Open designs\n\nLater, a task of its own.\n"
        self.assertEqual([], self.problems({"planning/ALPHABETA.md": text}))

    def test_each_phrase_that_queues_work_fails_in_a_row(self):
        for phrase in check.QUEUED_PHRASES:
            found, _ = self.with_rows((1, f"The rest goes to {phrase}.", "none"), (2, "what", "ALPHABETA-1"))
            self.assertEqual(1, len(found), (phrase, found))
            self.assertIn(f"says '{phrase}'", found[0])

    def test_a_why_not_now_that_is_empty_or_only_says_bigger_fails(self):
        for reason in ("", "it is bigger.", "too much work for this task.", "out of scope."):
            found, _ = self.with_rows((1, f"The rest. Why not now: {reason}", "none"), (2, "what", "ALPHABETA-1"))
            self.assertEqual(1, len(found), (reason, found))
            self.assertIn("ALPHABETA-1 says 'Why not now:' without a reason", found[0])
        for reason in ("it needs the owner's lab machines.",
                       "it is bigger: it needs the SQL Server 2025 runners, which the CI account does not have yet."):
            self.assertEqual(([], []), self.with_rows((1, f"The rest. Why not now: {reason}", "none"), (2, "what", "ALPHABETA-1")), reason)

    def test_retired_wording_in_a_rule_file_fails_naming_the_line(self):
        for line in ("A worker never decides a design question.", "Report the defaults it took.", "Merge into `next`.",
                     "Run it on origin/next first.", "Open a fix task for it.", "Merge one batch at a time.", "Combine them on work/<slug>."):
            found = self.problems({"docs/agent-workflow.md": f"# Workflow\n\n{line}\n"})
            self.assertEqual(1, len(found), (line, found))
            self.assertTrue(found[0].startswith("docs/agent-workflow.md:3: retired wording"), found)
        # the old name said as history passes, and a file that is not a rule file is not read
        self.assertEqual([], self.problems({"docs/agent-workflow.md": "# W\n\nRuns on `next`, the old name of `dev`, count.\n"}))
        self.assertEqual([], self.problems({"docs/other.md": "# W\n\nMerge into `next`.\n"}))

    def test_the_repository_is_consistent(self):
        # Run as the workflow step runs the check: on the whole history (Repository checks checks out with fetch-depth 0).
        root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
        self.assertEqual([], check.problems(root))


if __name__ == "__main__":
    unittest.main()


sys.path.insert(0, os.path.dirname(__file__))
from plan_repo import PlanRepo, git, plan  # noqa: E402
from gitenv import run_git  # noqa: E402


class CheckPlanFiles(PlanRepo, unittest.TestCase):
    """The plans under planning/plans/ in a git repository (plan_repo.py has its history)."""

    def found(self, root=None, history_optional=False):
        warnings = []
        found = check.problems(root or self.work, history_optional, warnings, rows_since=None)
        return found, warnings

    def test_a_plan_of_subject_tasks_and_merged_tasks_passes_and_needs_no_index_row(self):
        self.add_plan("READY", "ALPHABETA-1", "ALPHABETA-6", "ALPHABETA-3", "ALPHABETA-4")
        self.assertEqual(([], []), self.found())

    def test_a_plan_naming_an_unknown_id_fails_naming_the_plan_and_the_id(self):
        self.add_plan("READY", "ALPHABETA-1", "ALPHABETA-9")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/plans/READY.md: names ALPHABETA-9, which is neither a task of a subject nor merged"), found)
        # with the full history, the flag changes nothing
        self.assertEqual(found, self.found(history_optional=True)[0])

    def test_a_plan_holds_no_task_rows_or_proposed_decisions(self):
        text = plan("READY", "ALPHABETA-2") + "\n| ALPHABETA-2 | what | none | S | a test |\n\n### ALPHABETA-P1: a question\n"
        os.makedirs(os.path.join(self.work, "planning", "plans"))
        with open(os.path.join(self.work, "planning", "plans", "READY.md"), "w", encoding="utf-8") as f:
            f.write(text)
        found, _ = self.found()
        self.assertTrue(any("a plan holds no task rows" in p for p in found), found)
        self.assertTrue(any("a plan holds no proposed decisions" in p for p in found), found)

    def test_a_link_to_a_plan_is_not_a_link_to_the_old_plans(self):
        self.add_plan("READY", "ALPHABETA-2")
        with open(os.path.join(self.work, "planning", "README.md"), "a", encoding="utf-8") as f:
            f.write("\nThe plan [READY](plans/READY.md).\n")
        self.assertEqual(([], []), self.found())

    def test_in_a_shallow_clone_a_merged_id_fails_unless_the_history_is_optional(self):
        self.add_plan("READY", "ALPHABETA-1", "ALPHABETA-2")
        shallow = os.path.join(self.tmp.name, "shallow")
        run_git(self.tmp.name, "clone", "-q", "--depth", "1", "file://" + self.remote, shallow)
        found, _ = self.found(shallow)
        self.assertEqual(1, len(found), found)
        self.assertIn("names ALPHABETA-1", found[0])
        self.assertIn("--history-optional", found[0])
        found, warnings = self.found(shallow, history_optional=True)
        self.assertEqual([], found)
        self.assertEqual(1, len(warnings), warnings)
        self.assertIn("names ALPHABETA-1", warnings[0])

    def test_a_plan_of_subject_tasks_needs_no_git_history(self):
        self.add_plan("READY", "ALPHABETA-2")
        git(self.work, "push", "origin", "dev")
        files = {}
        for rel in ("planning/README.md", "planning/ROLES.md", "planning/ALPHABETA.md", "planning/plans/READY.md"):
            with open(os.path.join(self.work, rel), encoding="utf-8") as f:
                files[rel] = f.read()
        self.assertEqual(([], []), self.found(tree(files)))

    def test_an_adapter_marker_naming_a_merged_task_passes(self):
        # ALPHABETA-1 has left the subject and a commit subject starts with `ALPHABETA-1:`; ALPHABETA-8 is neither a row nor merged.
        path = os.path.join(self.work, "planning", "ALPHABETA.md")
        with open(path, encoding="utf-8") as f:
            text = f.read()
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | Through an adapter. Adapter removed by ALPHABETA-1. |"))
        self.commit("Planning: the adapter of ALPHABETA-2")
        self.assertEqual(([], []), self.found())
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | Through an adapter. Adapter removed by ALPHABETA-8. |"))
        self.commit("Planning: the adapter of ALPHABETA-2, removed by a task that does not exist")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertIn("ALPHABETA-2 names ALPHABETA-8 as the task that removes its adapter, which is neither a task of ALPHABETA nor merged", found[0])

    def test_a_removal_row_passes_after_the_adding_row_has_merged(self):
        # ALPHABETA-1 added the adapter; its row (and its marker) left the subject when it merged, and a commit subject starts with
        # `ALPHABETA-1:`. ALPHABETA-8 is neither a row nor merged: a typo.
        path = os.path.join(self.work, "planning", "ALPHABETA.md")
        with open(path, encoding="utf-8") as f:
            text = f.read()
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | Build calls the library directly and the adapter of ALPHABETA-1 is deleted. |"))
        self.commit("Planning: ALPHABETA-2 removes the adapter of ALPHABETA-1")
        self.assertEqual(([], []), self.found())
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | Build calls the library directly and the adapter of ALPHABETA-8 is deleted. |"))
        self.commit("Planning: ALPHABETA-2 removes the adapter of a task that does not exist")
        found, _ = self.found()
        self.assertEqual(["planning/ALPHABETA.md: ALPHABETA-2 removes the adapter of ALPHABETA-8, which is neither a task of a subject nor merged "
                          "(no commit subject starts with 'ALPHABETA-8:')"], found)
        # with the full history, the flag changes nothing
        self.assertEqual(found, self.found(history_optional=True)[0])

    def test_in_a_shallow_clone_an_unproved_adapter_of_is_a_warning_with_the_history_optional(self):
        path = os.path.join(self.work, "planning", "ALPHABETA.md")
        with open(path, encoding="utf-8") as f:
            text = f.read()
        with open(path, "w", encoding="utf-8") as f:
            f.write(text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | The adapter of ALPHABETA-1 is deleted. |"))
        self.commit("Planning: ALPHABETA-2 removes the adapter of ALPHABETA-1")
        git(self.work, "push", "origin", "dev")
        shallow = os.path.join(self.tmp.name, "shallow")
        run_git(self.tmp.name, "clone", "-q", "--depth", "1", "file://" + self.remote, shallow)
        found, _ = self.found(shallow)
        self.assertEqual(1, len(found), found)
        self.assertIn("removes the adapter of ALPHABETA-1", found[0])
        found, warnings = self.found(shallow, history_optional=True)
        self.assertEqual([], found)
        self.assertEqual(1, len(warnings), warnings)
        self.assertIn("removes the adapter of ALPHABETA-1", warnings[0])


class CheckNewTaskRows(PlanRepo, unittest.TestCase):
    """Task rows added after the commit the rule on follow-up work began with (plan_repo.py has the history; the rule begins at its HEAD)."""

    def setUp(self):
        super().setUp()
        self.since = run_git(self.work, "rev-parse", "HEAD").strip()
        self.path = os.path.join(self.work, "planning", "ALPHABETA.md")
        with open(self.path, encoding="utf-8") as f:
            self.text = f.read()

    def found(self, root=None, history_optional=False):
        warnings = []
        found = check.problems(root or self.work, history_optional, warnings, rows_since=self.since)
        return found, warnings

    def add_row(self, n, what, message=None):
        self.text = self.text.replace("| ALPHABETA-7 | what | none | S | a test |\n",
                                      f"| ALPHABETA-7 | what | none | S | a test |\n| ALPHABETA-{n} | {what} | none | S | a test |\n")
        with open(self.path, "w", encoding="utf-8") as f:
            f.write(self.text)
        if message:
            self.commit(message)

    def test_rows_from_before_the_rule_pass(self):
        self.assertEqual(([], []), self.found())

    def test_a_new_row_without_why_not_now_fails_naming_the_file_the_id_and_what_to_do(self):
        self.add_row(8, "The larger option.", "ALPHABETA-5: the rest is a new row")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-8 is a new task row (added by "), found)
        self.assertIn("'ALPHABETA-5: the rest is a new row') without 'Why not now:'; do the work in the task that finds it", found[0])
        # with the full history, the flag changes nothing
        self.assertEqual(found, self.found(history_optional=True)[0])

    def test_a_new_row_with_why_not_now_passes(self):
        self.add_row(8, "Run it on the lab's machines. Why not now: it needs the owner's lab.", "ALPHABETA-5: the lab part")
        self.assertEqual(([], []), self.found())

    def test_a_new_row_the_owner_asked_for_passes(self):
        for n, message in ((8, "Planning: ALPHABETA-8 written (approved by the owner)"), (9, "Planning: ALPHABETA-P3 answered by the owner: yes")):
            self.add_row(n, "what", message)
        self.assertEqual(([], []), self.found())

    def test_a_new_row_whose_message_only_mentions_the_owner_fails(self):
        self.add_row(8, "what", "Planning: ALPHABETA-8 at the owner's request")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertIn("ALPHABETA-8 is a new task row", found[0])

    def test_an_edited_old_row_is_not_new_and_an_uncommitted_new_row_fails(self):
        self.text = self.text.replace("| ALPHABETA-2 | what |", "| ALPHABETA-2 | what, changed |")
        self.add_row(8, "what")
        self.commit("ALPHABETA-2: changed")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertTrue(found[0].startswith("planning/ALPHABETA.md: ALPHABETA-8 is a new task row (added by "), found)
        self.add_row(9, "what")
        found, _ = self.found()
        self.assertEqual(2, len(found), found)
        self.assertTrue(found[1].startswith("planning/ALPHABETA.md: ALPHABETA-9 is a new task row (not committed yet)"), found)

    def test_in_a_shallow_clone_the_rows_fail_even_with_the_history_optional(self):
        shallow = os.path.join(self.tmp.name, "shallow")
        run_git(self.tmp.name, "clone", "-q", "--depth", "1", "file://" + self.remote, shallow)
        for optional in (False, True):
            found, _ = self.found(shallow, history_optional=optional)
            self.assertEqual(1, len(found), found)
            self.assertIn("the task rows added since", found[0])
            self.assertIn("fetch-depth 0", found[0])

    def test_a_history_that_does_not_contain_the_rule_fails(self):
        git(self.work, "checkout", "-q", "-b", "old", "HEAD~1")
        found, _ = self.found()
        self.assertEqual(1, len(found), found)
        self.assertIn("does not contain", found[0])
