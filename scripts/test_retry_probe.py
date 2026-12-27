#!/usr/bin/env python3
"""Shows that the automatic retry works with each test runner CI uses, on planted tests. It is run by hand after a change to the retry setup
(a new version of the Retry package or of xunit, a change to scripts/test_retry.py or to the options of the test steps); no workflow runs it.

For each runner it writes a small test project into a temporary folder, with planted tests: one that passes, one that fails the first time it
runs and passes the second (a file it writes marks the first run), one that fails every time in the "twice" case, and 21 cases of a theory that
fail every time in the "mass" case. It runs each project the way the CI workflows do, in each case:

  once   the test that fails once is retried and passes: the run must succeed, and the retry report must list that test as `flaky`;
  twice  the same, plus the test that always fails: the run must fail, and the report must list that test as `failed` with two failed attempts;
  mass   22 tests fail, more than the limit of 20: the run must fail, none may run again, and the report must name the run under `not_retried`
         and list no test (not for Playwright, which retries every failure).

The runners:

  xunit-v3    an xunit v3 project with Microsoft.Testing.Extensions.Retry, run as `dotnet test --project ... --retry-failed-tests 1
              --report-xunit-trx --results-directory ...` (the workflows' line);
  vstest      an xunit v2 project, run through `scripts/test_retry.py vstest`;
  playwright  a spec with no browser, run by `npx playwright test` with `retries: 1` and the JSON reporter, from a folder whose node_modules
              holds @playwright/test (--playwright-dir; left out when not given).

The package versions are read from Directory.Packages.props, so the probe tests the versions the suites use. The reports are written under --out.

Run: python3 scripts/test_retry_probe.py --out DIR [--playwright-dir DbDataBuild/tests/DbDataBuild.Web.Tests] [--runner xunit-v3 ...]
Design: docs/ci-lessons.md#retries-and-the-retry-report
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, HERE)
import test_retry  # noqa: E402

FACTS = """using Xunit;

namespace Planted;

public class Retry
{
    static string Marker(string name) => Path.Combine(Environment.GetEnvironmentVariable("PROBE_MARKERS")!, name);

    [Fact]
    public void Passes() { }

    [Fact]
    public void Fails_once()
    {
        if (File.Exists(Marker("once"))) return;
        File.WriteAllText(Marker("once"), "");
        Assert.Fail("the planted first failure");
    }

    [Fact]
    public void Fails_twice()
    {
        if (Environment.GetEnvironmentVariable("PROBE_TWICE") == "1") Assert.Fail("the planted failure, every time");
    }

    public static IEnumerable<object[]> Cases => Enumerable.Range(1, 21).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Mass(int n)
    {
        if (Environment.GetEnvironmentVariable("PROBE_MASS") == "1") Assert.Fail($"the planted mass failure {n}");
    }
}
"""

SPEC = """import { test, expect } from '@playwright/test'
import fs from 'node:fs'
import path from 'node:path'

const marker = (name: string) => path.join(process.env.PROBE_MARKERS!, name)

test('passes', () => {})

test('fails once', () => {
  if (fs.existsSync(marker('once'))) return
  fs.writeFileSync(marker('once'), '')
  expect(1, 'the planted first failure').toBe(2)
})

test('fails twice', () => {
  if (process.env.PROBE_TWICE === '1') throw new Error('the planted failure, every time')
})
"""

# The settings the suites' own configurations have on CI (retries and the JSON reporter); docs/ci-lessons.md, "Retries and the retry report".
PLAYWRIGHT_CONFIG = """import { defineConfig } from '@playwright/test'
export default defineConfig({
  testDir: './tests',
  workers: 1,
  retries: 1,
  reporter: [['list'], ['json', { outputFile: 'results/playwright.json' }]],
})
"""


def package_versions(root=ROOT):
    with open(os.path.join(root, "Directory.Packages.props"), encoding="utf-8") as f:
        text = f.read()
    return dict(re.findall(r'<PackageVersion\s+Include="([^"]+)"\s+Version="([^"]+)"', text))


def project(references, versions, extra=""):
    items = "\n".join(f'    <PackageReference Include="{name}" Version="{versions[name]}" />' for name in references)
    return f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
{extra}  </PropertyGroup>
  <ItemGroup>
{items}
  </ItemGroup>
</Project>
"""


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


def run(command, cwd, env=None):
    print(f"$ {' '.join(command)}", flush=True)
    return subprocess.call(command, cwd=cwd, env=env)


CASES = ("once", "twice", "mass")


def scenario_env(markers, case):
    os.makedirs(markers, exist_ok=True)
    env = dict(os.environ, PROBE_MARKERS=markers, PROBE_TWICE="1" if case == "twice" else "0", PROBE_MASS="1" if case == "mass" else "0",
               TESTINGPLATFORM_TELEMETRY_OPTOUT="1")
    return env


def expect_mass(report, runner, exit_code):
    """The problems with the mass case: the run fails, no test is listed, and the report names the run that was not retried."""
    problems = []
    if exit_code == 0:
        problems.append(f"{runner}, mass: the run succeeded, but 22 tests failed")
    if (report or {}).get("tests"):
        problems.append(f"{runner}, mass: the report lists tests, so some ran again: {[t['test'] for t in report['tests']]}")
    runs = (report or {}).get("not_retried") or []
    if len(runs) != 1 or runs[0]["failed"] <= test_retry.RETRY_LIMIT:
        problems.append(f"{runner}, mass: the report does not name one run with more than {test_retry.RETRY_LIMIT} failures as not retried: {runs}")
    return problems


def expect(report, runner, twice, exit_code, names):
    """The problems with one scenario's outcome: its exit code and the report's entries."""
    problems = []
    if twice and exit_code == 0:
        problems.append(f"{runner}, twice: the run succeeded, but a test failed twice")
    if not twice and exit_code != 0:
        problems.append(f"{runner}, once: the run failed (exit code {exit_code}), but the only failing test passed on its retry")
    tests = {entry["test"]: entry for entry in (report or {}).get("tests", [])}
    once = next((entry for name, entry in tests.items() if names["once"] in name), None)
    if not once or once["result"] != "flaky" or once["attempts"] != ["failed", "passed"] or "planted first failure" not in once["first_failure"]:
        problems.append(f"{runner}: the report does not list the test that failed once as flaky (failed, passed): {once}")
    always = next((entry for name, entry in tests.items() if names["twice"] in name), None)
    if twice and (not always or always["result"] != "failed" or always["attempts"] != ["failed", "failed"]):
        problems.append(f"{runner}, twice: the report does not list the test that failed twice as failed (failed, failed): {always}")
    if not twice and always:
        problems.append(f"{runner}, once: the report lists a test that did not fail: {always}")
    if any(names["passes"] == name.rsplit(".", 1)[-1] or name.endswith(" passes") for name in tests):
        problems.append(f"{runner}: the report lists the test that passed")
    return problems


def judge(report, runner, case, exit_code, names):
    return expect_mass(report, runner, exit_code) if case == "mass" else expect(report, runner, case == "twice", exit_code, names)


def report_of(results, playwright, job, out):
    path = os.path.join(out, f"{job}.json")
    if os.path.exists(path):
        os.remove(path)
    # no annotations: the planted tests are not tests of the suite, and a warning on every run would teach readers to ignore them
    args = argparse.Namespace(results=results, playwright=[playwright] if playwright else None, job=job, out=path, annotate=False)
    test_retry.command_report(args)
    if not os.path.exists(path):
        return None
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def probe_xunit_v3(work, out, versions):
    folder = os.path.join(work, "xunit-v3")
    write(os.path.join(folder, "Planted.Tests.csproj"),
          project(["xunit.v3", "Microsoft.Testing.Extensions.Retry"], versions,
                  "    <OutputType>Exe</OutputType>\n    <UseMicrosoftTestingPlatformRunner>true</UseMicrosoftTestingPlatformRunner>\n"))
    write(os.path.join(folder, "Retry.cs"), FACTS)
    shutil.copyfile(os.path.join(ROOT, "Shared", "global.json"), os.path.join(folder, "global.json"))
    if run(["dotnet", "build", "-c", "Release"], folder) != 0:
        return ["xunit-v3: the planted project did not build"]
    problems = []
    for case in CASES:
        results = os.path.join(work, f"xunit-v3-{case}-results")
        code = run(["dotnet", "test", "--project", "Planted.Tests.csproj", "-c", "Release", "--no-build",
                    "--retry-failed-tests", "1", "--retry-failed-tests-max-tests", str(test_retry.RETRY_LIMIT), "--report-xunit-trx",
                    "--results-directory", results],
                   folder, scenario_env(os.path.join(work, f"xunit-v3-{case}-markers"), case))
        report = report_of(results, None, f"xunit-v3-{case}", out)
        problems += judge(report, "xunit-v3", case, code, {"once": "Retry.Fails_once", "twice": "Retry.Fails_twice", "passes": "Passes"})
    return problems


def probe_vstest(work, out, versions):
    folder = os.path.join(work, "vstest")
    write(os.path.join(folder, "Planted.Tests.csproj"),
          project(["Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio"], versions))
    write(os.path.join(folder, "Retry.cs"), FACTS)
    if run(["dotnet", "build", "-c", "Release"], folder) != 0:
        return ["vstest: the planted project did not build"]
    problems = []
    for case in CASES:
        results = os.path.join(work, f"vstest-{case}-results")
        code = run([sys.executable, "-I", os.path.join(HERE, "test_retry.py"), "vstest", "--results", results, "--",
                    "dotnet", "test", "Planted.Tests.csproj", "-c", "Release", "--no-build", "--filter", "FullyQualifiedName~Planted"],
                   folder, scenario_env(os.path.join(work, f"vstest-{case}-markers"), case))
        report = report_of(results, None, f"vstest-{case}", out)
        problems += judge(report, "vstest", case, code, {"once": "Retry.Fails_once", "twice": "Retry.Fails_twice", "passes": "Passes"})
    return problems


def probe_playwright(work, out, playwright_dir):
    # The spec runs inside the folder that has @playwright/test installed, so it resolves the same package the suite uses.
    folder = os.path.join(os.path.abspath(playwright_dir), f".retry-probe-{os.getpid()}")
    try:
        write(os.path.join(folder, "playwright.config.ts"), PLAYWRIGHT_CONFIG)
        write(os.path.join(folder, "tests", "planted.spec.ts"), SPEC)
        npx = shutil.which("npx") or "npx"
        problems = []
        for case in ("once", "twice"):
            json_report = os.path.join(folder, "results", "playwright.json")
            if os.path.exists(json_report):
                os.remove(json_report)
            code = run([npx, "playwright", "test", "--config", "playwright.config.ts"], folder,
                       scenario_env(os.path.join(work, f"playwright-{case}-markers"), case))
            report = report_of(None, json_report if os.path.exists(json_report) else None, f"playwright-{case}", out)
            problems += judge(report, "playwright", case, code, {"once": "fails once", "twice": "fails twice", "passes": "passes"})
        return problems
    finally:
        shutil.rmtree(folder, ignore_errors=True)


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--out", required=True, help="the folder for the reports of each case")
    parser.add_argument("--playwright-dir", help="a folder whose node_modules holds @playwright/test")
    parser.add_argument("--runner", action="append", choices=["xunit-v3", "vstest", "playwright"], help="only these runners (repeatable)")
    args = parser.parse_args(argv[1:])
    runners = args.runner or ["xunit-v3", "vstest"] + (["playwright"] if args.playwright_dir else [])
    os.makedirs(args.out, exist_ok=True)
    versions = package_versions()
    work = tempfile.mkdtemp(prefix="retry-probe-")
    problems = []
    try:
        if "xunit-v3" in runners:
            problems += probe_xunit_v3(work, args.out, versions)
        if "vstest" in runners:
            problems += probe_vstest(work, args.out, versions)
        if "playwright" in runners:
            if not args.playwright_dir:
                problems.append("playwright: --playwright-dir is needed")
            else:
                problems += probe_playwright(work, args.out, args.playwright_dir)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    print()
    for problem in problems:
        print(f"::error::{problem}")
    if problems:
        print(f"{len(problems)} problem(s)")
        return 1
    print(f"the retry works for {', '.join(runners)}: a test that fails once passes the run and is in the report, one that fails twice fails it, "
          f"and a run with more than {test_retry.RETRY_LIMIT} failures runs none again (not Playwright)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
