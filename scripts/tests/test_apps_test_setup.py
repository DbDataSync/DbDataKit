"""The apps test's setup (docs/apps-testing.md, step 1; DbDataGateway/templates/apps/start-apps-host.sh) runs the Gateway's identity home and apps
host on its public listener alone: no module has a listen of its own, the host service publishes one port of the Gateway, and the apps host's
sign-in return address is under /-/apps/."""
import os
import re
import unittest

ROOT = os.path.join(os.path.dirname(__file__), "..", "..")
SCRIPT = "DbDataGateway/templates/apps/start-apps-host.sh"


def read(rel):
    with open(os.path.join(ROOT, rel), encoding="utf-8") as f:
        return f.read()


def gateway_settings(script):
    """The lines the script writes into the Gateway's server.yaml: the format strings of its printf commands that write to $config."""
    return [m.group(1) for m in re.finditer(r"printf '([^']*)'[^\n]*>>? \"\$config\"", script)]


class AppsTestSetupTests(unittest.TestCase):
    def setUp(self):
        self.script = read(SCRIPT)

    def test_the_script_writes_the_gateway_settings_and_no_module_has_a_listen_of_its_own(self):
        written = gateway_settings(self.script)
        self.assertTrue(any("modules:" in w for w in written), f"{SCRIPT} writes no modules: line into server.yaml")
        self.assertTrue(any(w.startswith("apps:") for w in written), f"{SCRIPT} writes no apps: line into server.yaml")
        for line in written:
            self.assertNotIn("listen", line, f"{SCRIPT} gives a module a listen of its own: {line!r}")

    def test_the_host_publishes_one_port_of_the_gateway_its_public_listener(self):
        published = re.findall(r"^\s*publish: \[([^\]]*)\]", self.script, re.MULTILINE)
        self.assertEqual(["7820"], [p.strip() for p in published], f"{SCRIPT} publishes {published}")

    def test_the_apps_host_returns_people_under_the_apps_module_path(self):
        redirects = re.findall(r"--redirect (\S+)", self.script)
        self.assertEqual(["https://localhost:7820/-/apps/-/callback"], redirects)

    def test_the_finder_reads_the_lines_the_script_writes(self):
        sample = "printf 'modules: [flightsql]\\n' > \"$config\"\n  printf 'apps: { home: { clientId: %s } }\\n' \"$client\" >> \"$config\"\n"
        self.assertEqual(["modules: [flightsql]\\n", "apps: { home: { clientId: %s } }\\n"], gateway_settings(sample))


if __name__ == "__main__":
    unittest.main()
