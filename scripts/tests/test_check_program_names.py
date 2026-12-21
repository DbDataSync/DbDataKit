import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_program_names as check  # noqa: E402

# the old names, spelled so that this file is not a hit if its exemption is removed
GATEWAY = "dbdata" + "gateway"
CONSOLE = "dbdatakit-console".removesuffix("-console")
RUNNER = "dbdata" + "runner"


def tree(files):
    root = tempfile.mkdtemp(prefix="program-names-")
    for rel, text in files.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(text if isinstance(text, bytes) else text.encode("utf-8"))
    return root


class CheckProgramNames(unittest.TestCase):
    def run_check(self, files):
        return check.check(tree(files))

    def test_the_repository_is_clean(self):
        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        problems, _ = check.check(root)
        self.assertEqual([], problems)

    def test_the_new_names_and_the_product_ids_pass(self):
        problems, warnings = self.run_check({
            "docs/a.md": "Run `dbdatakit-gateway server run`, then `dotnet dbdatakit-console.dll instance list`.\n",
            "DbDataGateway/dist.json": '{ "product": "dbdatakit-gateway", "folder": "gateway" }\n',
            "docs/b.md": "The release `dbdatakit-gateway/v2026.12.1` has `dbdatakit-gateway-v2026.12.1-win-x64.zip`, in `/opt/dbdatakit-gateway`.\n",
            "docs/c.md": f"The Gateway reports the product `dbdatakit-gateway`; `systemctl status dbdatakit-runner`; data in `/var/lib/{CONSOLE}/gateway`.\n",
            "scripts/c.sh": f"eval \"$(testenv/testenv.sh env {CONSOLE})\"\nscoop install {CONSOLE}-full\nnpm run build -w @{CONSOLE}/visuals\n",
            "a.yml": f"curl -s https://localhost:7800/version | grep -q '\"product\":\"dbdatakit-console\"'\ncp x /opt/{CONSOLE}/export/x\n",
            "b.ps1": f"$data = Join-Path $env:ProgramData 'DbDataKit'\n$programs = Join-Path $env:ProgramFiles 'DbDataKit'\n",
        })
        self.assertEqual(([], []), (problems, warnings))

    def test_the_host_service_s_folder_names_its_program_dbdatakit_and_nowhere_else(self):
        problems, _ = self.run_check({
            "DbDataHost/src/DbDataHost/DbDataHost.csproj": f"<AssemblyName>{CONSOLE}</AssemblyName>\n",
            "DbDataHost/README.md": f"`dotnet {CONSOLE}.dll serve`; the old Gateway was `{GATEWAY} server run`\n",
            "Other/Other.csproj": f"<AssemblyName>{CONSOLE}</AssemblyName>\n",
        })
        self.assertEqual(["DbDataHost/README.md", "Other/Other.csproj"], sorted(p.split(":")[0] for p in problems))

    def test_an_old_release_tag_zip_artifact_image_and_product_are_found(self):
        problems, _ = self.run_check({
            "a.yml": f'git tag "{GATEWAY}/v$VERSION"\n',
            "b.md": f"releases/download/{RUNNER}/v<version>\n",
            "c.sh": f'zip="$OUT/{RUNNER}-v$VERSION-$RID.zip"\n',
            "d.md": f"`{GATEWAY}-export-v<version>-<rid>.zip`\n",
            "e.yml": f"name: release-{RUNNER}\n",
            "f.md": f"`ghcr.io/<owner>/{GATEWAY}:latest`\n",
            "X/dist.json": f'{{ "product": "{RUNNER}" }}\n',
        })
        self.assertEqual(["X/dist.json", "a.yml", "b.md", "c.sh", "d.md", "e.yml", "f.md"], sorted(p.split(":")[0] for p in problems))

    def test_the_host_services_release_takes_the_consoles_old_release_name(self):
        problems, _ = self.run_check({
            "a.yml": f'git tag "{CONSOLE}/v$VERSION"\n',
            "b.md": f"`{CONSOLE}-v<version>-linux-x64.zip` and `images.json`, artifact `release-{CONSOLE}`\n",
            "c.md": f"`ghcr.io/<owner>/{CONSOLE}:latest`\n",
        })
        self.assertEqual(["c.md"], sorted(p.split(":")[0] for p in problems))

    def test_the_host_service_s_install_folder_and_its_service_command_are_not_the_console_s(self):
        problems, _ = self.run_check({
            "a.md": f"It puts the program in `/opt/{CONSOLE}` and links it; `{CONSOLE} service unit` prints the unit, `{CONSOLE} release check` checks it.\n",
            "b.md": f"ExecStart=/opt/{CONSOLE}/dbdatakit-console server run\n",
        })
        self.assertEqual(["b.md"], sorted(p.split(":")[0] for p in problems))

    def test_an_old_install_folder_is_found(self):
        problems, _ = self.run_check({
            "a.md": f"`install.sh --system` installs it in `/opt/{GATEWAY}`.\n",
            "b.service": f"ExecStart=/opt/{CONSOLE}/dbdatakit-console server run\n",
            "c.cs": f'Path = "/etc/{RUNNER}/server.yaml";\n',
            "d.md": "It installs to `%ProgramFiles%\\DbDataGateway`.\n",
            "e.ps1": "$console = Join-Path $env:ProgramFiles 'DbDataKit\\dbdatakit-console.exe'\n",
            "f.cs": '[InlineData(@"C:\\Program Files\\DbDataRunner\\dbdatakit-runner.exe")]\n',
        })
        self.assertEqual(["a.md", "b.service", "c.cs", "d.md", "e.ps1", "f.cs"], sorted(p.split(":")[0] for p in problems))

    def test_the_host_services_state_command_is_not_a_hit_and_the_consoles_other_commands_are(self):
        problems, _ = self.run_check({"docs/a.md": f"`sudo {CONSOLE} state password runner`\n`{CONSOLE} server run`\n"})
        self.assertEqual(["docs/a.md:2"], [":".join(p.split(":")[:2]) for p in problems])

    def test_the_host_services_machine_commands_are_not_hits_and_the_consoles_other_commands_are(self):
        problems, _ = self.run_check({"docs/a.md": f"`sudo {CONSOLE} setup invite host runner:eu`\n`sudo {CONSOLE} host list`\n`{CONSOLE} server run`\n"})
        self.assertEqual(["docs/a.md:3"], [":".join(p.split(":")[:2]) for p in problems])

    def test_an_old_program_typed_with_a_command_is_found_with_file_and_line(self):
        problems, _ = self.run_check({"docs/a.md": f"intro\n`{GATEWAY} server pair --max-role admin`\n", "s.sh": f"{CONSOLE} server run --listen https://x\n"})
        self.assertEqual(2, len(problems), problems)
        self.assertTrue(problems[0].startswith("docs/a.md:2: the program `" + GATEWAY + "` is now `dbdatakit-gateway`"), problems[0])
        self.assertTrue(problems[1].startswith("s.sh:1: the program `" + CONSOLE + "` is now `dbdatakit-console`"), problems[1])

    def test_an_old_program_file_and_the_build_and_package_names_are_found(self):
        problems, _ = self.run_check({
            "a.yml": f"run: dotnet /app/{CONSOLE}.dll health check\n",
            "b.ps1": f"& (Join-Path $dir '{RUNNER}.exe') --version\n",
            "X/dist.json": f'{{ "exe": "{GATEWAY}.exe" }}\n',
            "X/x.csproj": f"<AssemblyName>{RUNNER}</AssemblyName>\n",
            "X/Cli.cs": f'public const string Program = "{GATEWAY}";\n',
        })
        self.assertEqual(["X/Cli.cs", "X/dist.json", "X/x.csproj", "a.yml", "b.ps1"], sorted(p.split(":")[0] for p in problems))

    def test_a_program_name_missed_in_a_playwright_spec_is_found(self):
        # the console's join story split the printed command and compared its first word with the old program
        problems, _ = self.run_check({
            "tests/join-by-command.spec.ts": "const [program, ...args] = command.split(' ')\n" + f"expect(program).toBe('{RUNNER}')\n",
        })
        self.assertEqual(1, len(problems), problems)
        self.assertTrue(problems[0].startswith("tests/join-by-command.spec.ts:2: the program `" + RUNNER + "` is now `dbdatakit-runner`"), problems[0])

    def test_a_quoted_name_used_as_a_program_or_an_image_is_found(self):
        problems, _ = self.run_check({
            "a.ts": f"{{ id: 'runner', label: 'Runner', program: '{RUNNER}' }},\n",
            "b.cs": f'BinaryPath = Path.Combine(Path.GetTempPath(), "{CONSOLE}"),\n',
            "c.js": f"spawn('{GATEWAY}', ['server', 'run'])\n",
            "d.cs": f'var start = new ProcessStartInfo {{ FileName = "{RUNNER}.exe" }};\n',
            "e.py": f'subprocess.run(["dotnet", "x.dll"]); exe = "{GATEWAY}"\n',
            "Dockerfile": f"#   docker build -f X/Dockerfile -t {GATEWAY} .\n#   docker run -p 7821:7821 -v ./data:/data {GATEWAY}:latest\n",
        })
        self.assertEqual(["Dockerfile", "Dockerfile", "a.ts", "b.cs", "c.js", "d.cs", "e.py"], sorted(p.split(":")[0] for p in problems))

    def test_an_old_product_id_is_found_wherever_it_is_a_word_of_its_own(self):
        problems, _ = self.run_check({
            "tests/a.spec.ts": f"await expect(row).toContainText('{RUNNER}')\n"
                               f"json(route, [{{ id: 'gw', url: 'https://gw', product: '{GATEWAY}', version: '1' }}])\n",
            "src/a.ts": f"const COMPARABLE = new Set(['{RUNNER}', '{GATEWAY}'])\nexport const PRODUCT = '{CONSOLE}'\n",
            "c.cs": f'new LocalChannelOptions("{GATEWAY}") {{ Directory = socket }};\npublic const string Product = "{CONSOLE}";\n',
            "d.yml": f"      DBDATAKIT_INSTANCE_NAME: {GATEWAY}\n",
            "e.sh": f"eval \"$(testenv/testenv.sh env {GATEWAY})\"\n",
            "f.md": f"The server reports the product `{RUNNER}` on `/version`.\n",
            "g.json": f'{{"product":"{CONSOLE}"}}\n',
            "tests/h.spec.ts": f"await expect(page.getByTestId('upgrades-versions-{RUNNER}')).toContainText(newest)\n",
        })
        self.assertEqual(["c.cs", "c.cs", "d.yml", "e.sh", "f.md", "g.json", "src/a.ts", "src/a.ts", "tests/a.spec.ts", "tests/a.spec.ts",
                          "tests/h.spec.ts"],
                         sorted(p.split(":")[0] for p in problems))

    def test_a_word_joined_to_an_old_id_and_the_suites_own_names_are_not_hits(self):
        problems, warnings = self.run_check({
            "a.yml": f"connection: Host=db;Database={GATEWAY}_state\nuses: ./.github/workflows/{GATEWAY}-ci.yml\nDB{GATEWAY.upper()[2:]}_X: 1\n",
            "b.cs": f'public const string ServiceName = "DbDataGateway";\nUser = "x", Group = "{CONSOLE}",\nconst string Root = "{CONSOLE}";\n',
            "d.md": f"No program is named `{CONSOLE}` on its own. The system user is named as the program, in the group `{CONSOLE}`.\n",
            "e.sh": f"docker compose -f q.yml exec console dotnet /app/dbdatakit-console.dll instance confirm dbdatakit-gateway\n",
            "f.sql": f"CREATE ROLE \"svc-{CONSOLE}\" LOGIN\n",
            "scripts/branches-to-delete.txt": f"suite/r10-{RUNNER}\n",
        })
        self.assertEqual(([], []), (problems, warnings))

    def test_a_marked_line_and_the_history_are_not_hits(self):
        problems, _ = self.run_check({
            "a.md": f"<!-- retired-name-ok -->\n`{GATEWAY} server run` was the old command.\n",
            "planning/X.md": f"`{GATEWAY} server run`\n",
            "docs/release-notes-pending.md": f"`{RUNNER} server run` is now `dbdatakit-runner server run`\n",
        })
        self.assertEqual([], problems)

    def test_the_baseline_tolerates_its_count_and_only_shrinks(self):
        files = {"docs/x.md": f"`{CONSOLE} health check`\n", check.BASELINE: "docs/x.md: 1\n"}
        problems, warnings = self.run_check(files)
        self.assertEqual([], problems)
        self.assertEqual(["docs/x.md: 1 (baseline)"], warnings)
        problems, _ = self.run_check({**files, check.BASELINE: "docs/x.md: 2\n"})
        self.assertIn("lower it", problems[0])
        problems, _ = self.run_check({"docs/x.md": "`dbdatakit-console health check`\n", check.BASELINE: "docs/x.md: 1\n"})
        self.assertIn("delete the line", problems[0])


if __name__ == "__main__":
    unittest.main()
