import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_docs_commands as check  # noqa: E402


def tree(files):
    root = tempfile.mkdtemp()
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
    return root


class CheckDocsCommands(unittest.TestCase):
    def test_current_command_names_pass(self):
        root = tree({"DbDataSync/README.md": "Run `dbdatasync server run` and `dbdatasync server setup`.\n"})
        self.assertEqual([], check.check(root))

    def test_a_retired_command_is_reported_with_its_line_and_replacement(self):
        root = tree({"DbDataSync/README.md": "intro\nStart it with dbdatasync serve --repo x\n"})
        problems = check.check(root)
        self.assertEqual(1, len(problems))
        self.assertIn("DbDataSync/README.md:2", problems[0])
        self.assertIn("dbdatasync server run", problems[0])

    def test_each_retired_gateway_form_is_found(self):
        for text in ["dbdatakit-gateway hash-password", "dbdatakit-gateway secret hash", "dbdatakit-gateway install", "dbdatakit-gateway query select 1", "dbdatakit-gateway --healthcheck", "DbDataGateway.exe"]:
            with self.subTest(text=text):
                self.assertEqual(1, len(check.check(tree({"DbDataGateway/README.md": text + "\n"}))))

    def test_the_new_gateway_forms_pass(self):
        root = tree({"DbDataGateway/README.md": "dbdatakit-gateway query run \"select 1\"\ndbdatakit-gateway secret protect\ndbdatakit-gateway.exe server run\n"})
        self.assertEqual([], check.check(root))

    def test_history_is_not_checked(self):
        root = tree({"docs/plans/13-x.md": "dbdatasync serve\n", "DbDataBuild/docs/progress/p.md": "dbdatasync setup\n", "docs/release-notes-pending.md": "dbdatasync serve\n"})
        self.assertEqual([], check.check(root))

    def test_planning_is_not_checked_but_docs_install_md_is(self):
        self.assertEqual([], check.check(tree({"planning/INSTALLER.md": "dbdatasync serve\n"})))
        self.assertEqual(1, len(check.check(tree({"docs/install.md": "dbdatasync serve\n"}))))

    def test_a_line_can_name_the_old_form_on_purpose(self):
        root = tree({"x/README.md": "# retired-name-ok\nmv DbDataGateway.exe dbdatakit-gateway.exe\n"})
        self.assertEqual([], check.check(root))


class CheckSyncWebApp(unittest.TestCase):
    def test_each_old_way_of_saying_sync_serves_a_web_app_is_found(self):
        for text in ["Then open http://localhost:5080 in a browser.", "Open `http://localhost:8080`.",
                     "dbdatasync server run starts the API and serves the web console.", "The image carries these docs (`/app/wwwroot/docs`).",
                     "- `src/DbDataSync.Web` is the SPA."]:
            with self.subTest(text=text):
                problems = check.check_web_app(tree({"DbDataSync/docs/install.md": text + "\n"}))
                self.assertEqual(1, len(problems), problems)
                self.assertIn("DbDataSync/docs/install.md:1", problems[0])

    def test_what_is_true_now_passes(self):
        root = tree({"DbDataSync/docs/install.md": "`dbdatasync` serves no web app: its screens are the console's.\nOpen the server on the console's Servers page.\n"
                                                   "The console serves the docs at /docs/sync.\n"})
        self.assertEqual([], check.check_web_app(root))

    def test_other_products_and_history_are_not_read(self):
        root = tree({"DbDataKit/README.md": "The console serves the web app from wwwroot/docs. Open http://localhost:8080.\n",
                     "DbDataBuild/docs/progress/p.md": "open http://localhost:5080\n"})
        self.assertEqual([], check.check_web_app(root))

    def test_a_line_can_say_it_on_purpose(self):
        root = tree({"DbDataSync/docs/x.md": "<!-- retired-name-ok -->\nopen http://localhost:5080\n"})
        self.assertEqual([], check.check_web_app(root))


SHARED = {
    "Shared/src/DbDataKit.Cli/Nouns/ServerNoun.cs": """
public static class ServerNoun {
    public static Noun Create(Func<string[], CliContext, Task<int>> run) => new("server", "The long-running process",
    [
        new Verb("run", "Run the server", EffectClass.OfflineOnly, "[options]", run),
    ]);
}
""",
    "Shared/src/DbDataKit.Web/PairingVerbs.cs": """
public static class PairingVerbs {
    public static Verb[] Create(Func<string[], PairingFiles> files) =>
    [
        new Verb("pair", "Make a code", EffectClass.RepoFilesOnly, "", null),
        new Verb("unpair", "Remove one", EffectClass.RepoFilesOnly, "", null),
    ];
}
""",
    "DbDataKit/src/DbDataKit.Server/ConsoleCli.cs": """
public static class ConsoleCli {
    static NounRouter Router() => new("dbdatakit-console", [ ServerNoun.Create(Run).With([.. PairingVerbs.Create(f)]), InstanceNoun(), UserNoun() ]);
    private static Noun InstanceNoun() => new("instance", "The servers this console manages",
    [
        new Verb("add", "Pair", EffectClass.RepoFilesOnly, "", null),
        new Verb("rotate-key", "Rotate", EffectClass.RepoFilesOnly, "", null),
    ]);
    private static Noun UserNoun() => new("user", "The people",
    [
        Forward("invite", "Print an invitation, with \\"quotes\\"", EffectClass.RepoFilesOnly, "", null),
    ]);
}
""",
    "DbDataBuild/src/DbDataBuild.Cli/Program.cs": "static class P { }\n",
    "DbDataBuild/docs/commands.md": "| Command | Purpose |\n|---|---|\n| [`project show graph`](#project-show-graph) | `P` | x |\n",
}


class CommandsThatExist(unittest.TestCase):
    def tree(self, extra):
        return tree({**SHARED, **extra})

    def problems(self, text, path="DbDataKit/README.md"):
        return check.check_exist(self.tree({path: text}))

    def test_the_commands_are_read_from_the_sources(self):
        root = self.tree({})
        self.assertEqual({("server", "run"), ("server", "pair"), ("server", "unpair"), ("instance", "add"), ("instance", "rotate-key"), ("user", "invite")},
                         check.commands_of(root, "dbdatakit-console"))
        self.assertIn(("project", "show", "graph"), check.commands_of(root, "dbdatabuild"))

    def test_shared_verbs_join_the_noun_a_product_lists_them_under(self):
        root = self.tree({
            "Shared/src/DbDataKit.Identity/IdentityVerbs.cs": """
public static class IdentityVerbs {
    public static Verb[] Admin(IdentityAdminLocation where) =>
    [
        new Verb("invite", "Print an invitation", EffectClass.RepoFilesOnly, "", null),
        new Verb("assign", "Give roles", EffectClass.RepoFilesOnly, "", null),
    ];
}
""",
            "DbDataGateway/src/DbDataGateway.Server/Hosting/IdentityCommand.cs": """
public static class IdentityCommand {
    public static Noun Noun() => new("identity", "The identity home this gateway serves", [.. IdentityVerbs.Admin(new IdentityAdminLocation("", Open, Url))]);
}
""",
        })
        self.assertEqual({("identity", "invite"), ("identity", "assign")}, check.commands_of(root, "dbdatakit-gateway"))

    def test_a_shared_factory_of_one_verb_joins_the_noun_a_product_lists_it_under(self):
        root = self.tree({
            "Shared/src/DbDataKit.Web/ServerIdVerb.cs": """
public static class ServerIdVerb {
    public static Verb Create(Func<string[], string?> knownId) =>
        new("id", "The instance id", EffectClass.OfflineOnly, "[--repo <path>]", null);
}
""",
            "DbDataRunner/src/DbDataRunner.Server/RunnerCli.cs": """
public static class RunnerCli {
    static NounRouter Router() => new("dbdatakit-runner", [ ServerNoun.Create(Run).With([ServerIdVerb.Create(args => null)]) ]);
}
""",
        })
        self.assertEqual({("server", "run"), ("server", "id")}, check.commands_of(root, "dbdatakit-runner"))

    def test_a_command_of_one_word_is_read_from_a_shared_factory_and_from_a_product(self):
        root = self.tree({
            "Shared/src/DbDataKit.Web/JoinPairCommand.cs": """
public static class JoinPairCommand {
    public static Noun Create(PairCommandOptions options) => Noun.Command("pair", new Verb("pair", "Join the console", EffectClass.RepoFilesOnly, "", null));
}
""",
            "DbDataRunner/src/DbDataRunner.Server/RunnerCli.cs": """
public static class RunnerCli {
    static NounRouter Router() => new("dbdatakit-runner", [ ServerNoun.Create(Run), JoinPairCommand.Create(options), Noun.Command("hello", new Verb("hello", "Say hello", EffectClass.OfflineOnly, "", null)) ]);
}
""",
        })
        self.assertEqual({("server", "run"), ("pair",), ("hello",)}, check.commands_of(root, "dbdatakit-runner"))

    def test_a_command_that_exists_passes(self):
        text = "```\ndbdatakit-console server run --listen https://x\ndbdatakit-console instance add https://b --code c\n```\nOr `dbdatakit-console user invite`, `dbdatakit-console instance` and `dbdatakit-console.exe server pair`.\n"
        self.assertEqual([], self.problems(text))

    def test_a_build_command_of_three_words_passes(self):
        self.assertEqual([], self.problems("`dbdatabuild project show graph --format json`\n", "DbDataBuild/README.md"))

    def test_a_verb_that_does_not_exist_fails_and_names_the_ones_that_do(self):
        problems = self.problems("`dbdatakit-console user remove bob`\n")
        self.assertEqual(1, len(problems))
        self.assertIn("DbDataKit/README.md:1", problems[0])
        self.assertIn("dbdatakit-console user remove", problems[0])
        self.assertIn("invite", problems[0])

    def test_a_noun_that_does_not_exist_fails(self):
        self.assertEqual(1, len(self.problems("```\ndbdatakit-console console start\n```\n")))
        self.assertEqual(1, len(self.problems("`dbdatabuild ui web`\n", "DbDataBuild/README.md")))

    def test_the_host_service_form_of_a_command_is_checked_as_the_service_program(self):
        self.assertEqual([], self.problems("```\nsudo dbdatakit console user invite --email a@example.com\n```\nOr `sudo dbdatakit console instance add`.\n"))
        problems = self.problems("`sudo dbdatakit console user remove bob`\n")
        self.assertEqual(1, len(problems), problems)
        self.assertIn("dbdatakit-console user remove", problems[0])

    def test_a_bare_host_command_is_not_read_as_the_console(self):
        self.assertEqual([], self.problems("```\nsudo dbdatakit status\nsudo dbdatakit state backup\n```\n"))

    def test_prose_outside_code_is_not_a_command(self):
        self.assertEqual([], self.problems("dbdatakit-console manages the servers, and dbdatakit-console console is a phrase in a sentence.\n"))
        self.assertEqual([], self.problems("```\nRun dbdatakit-console with the options you like.\n```\n"))

    def test_the_marker_lets_a_line_name_a_command_that_is_gone(self):
        self.assertEqual([], self.problems("`dbdatakit-console console start` <!-- retired-name-ok -->\n"))
        self.assertEqual([], self.problems("<!-- retired-name-ok -->\n`dbdatakit-console console start`\n"))

    def test_history_and_fixtures_are_skipped(self):
        files = {"docs/plans/13-x.md": "`dbdatakit-console console start`\n", "DbDataKit/tests/Fixture/a.md": "`dbdatakit-console nope`\n", "DbDataKit/docs/progress/p.md": "`dbdatakit-console nope`\n"}
        self.assertEqual([], check.check_exist(self.tree(files)))

    def test_a_product_without_sources_is_not_audited(self):
        self.assertEqual([], check.check_exist(tree({"DbDataGateway/README.md": "`dbdatakit-gateway nothing here`\n"})))

    def test_a_product_whose_commands_cannot_be_read_is_reported(self):
        problems = check.check_exist(tree({"DbDataStore/src/x.cs": "class X {}\n"}))
        self.assertEqual(1, len(problems))
        self.assertIn("DbDataStore", problems[0])

    def test_a_readme_may_show_a_noun_in_the_host_service_form(self):
        text = "dbdatakit-console server run\n`sudo dbdatakit console user invite`\n`sudo dbdatakit console instance add`\n"
        self.assertEqual([], check.check_readmes(self.tree({"DbDataKit/README.md": text})))

    def test_the_consoles_readme_must_show_every_noun(self):
        problems = check.check_readmes(self.tree({"DbDataKit/README.md": "`dbdatakit-console server run`\n`dbdatakit-console user invite`\n"}))
        self.assertEqual(["DbDataKit/README.md: the command line has `dbdatakit-console instance` and the README does not show it"], problems)
        self.assertEqual([], check.check_readmes(self.tree({"DbDataKit/README.md": "dbdatakit-console server run\ndbdatakit-console user invite\ndbdatakit-console instance add\n"})))

    def test_the_repository_itself_passes(self):
        self.assertEqual([], check.check(os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))))


class ForbiddenWords(unittest.TestCase):
    """The verb that checks a service was renamed `service check`; its old name, `doctor`, must not come back in any tracked file."""

    def test_a_file_naming_the_word_fails_with_its_line(self):
        problems = check.check_words(tree({"docs/x.md": "intro\nRun `dbdatakit-console service doctor` to see what is wrong.\n"}))
        self.assertEqual(1, len(problems))
        self.assertTrue(problems[0].startswith("docs/x.md:2: `doctor`"), problems[0])
        self.assertIn("use `check`", problems[0])

    def test_the_word_in_any_case_and_inside_an_identifier_fails(self):
        for text in ["public sealed class ServiceDoctor {}", "var report = new DoctorReport([]);", "DOCTOR", "the doctor is right"]:
            with self.subTest(text=text):
                self.assertEqual(1, len(check.check_words(tree({"Shared/src/X/A.cs": text + "\n"}))))

    def test_a_planning_file_a_test_and_a_history_document_are_read_too(self):
        root = tree({"planning/X.md": "doctor\n", "Shared/tests/X.Tests/A.cs": "Doctor_runs()\n", "DbDataSync/architecture/implementation/done/p.md": "dbdatasync doctor\n"})
        self.assertEqual(3, len(check.check_words(root)))

    def test_a_path_with_the_word_fails(self):
        problems = check.check_words(tree({"Shared/tests/X.Tests/DoctorTests.cs": "public class ServiceCheckTests {}\n"}))
        self.assertEqual(["Shared/tests/X.Tests/DoctorTests.cs: the path contains `Doctor`; use `check`"], problems)

    def test_rdl_doctor_the_name_of_another_products_tool_passes(self):
        self.assertEqual([], check.check_words(tree({"planning/README.md": "Majorsilence Reporting checks a report with `rdl-doctor`.\n"})))
        self.assertEqual(1, len(check.check_words(tree({"planning/README.md": "`rdl-doctor`, then `service doctor`.\n"}))))

    def test_the_check_and_its_tests_are_exempt(self):
        root = tree({"scripts/check_docs_commands.py": "FORBIDDEN_WORDS = {\"doctor\": \"check\"}\n", "scripts/tests/test_check_docs_commands.py": "doctor\n"})
        self.assertEqual([], check.check_words(root))

    def test_the_words_are_part_of_the_whole_check(self):
        self.assertEqual(1, len([p for p in check.check(tree({"DbDataKit/README.md": "doctor\n"})) if "`doctor`" in p]))

    def test_the_repository_itself_passes(self):
        self.assertEqual([], check.check_words(os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))))


if __name__ == "__main__":
    unittest.main()
