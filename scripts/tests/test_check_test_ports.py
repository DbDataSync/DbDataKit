import os
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import check_test_ports as check  # noqa: E402

PICKED = """    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
"""
HELD = """    private static TcpListener Hold(out int port)
    {
        // the port is held until the test disposes the listener
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
"""


class CheckTestPorts(unittest.TestCase):
    def problems(self, files):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        for rel, text in files.items():
            path = os.path.join(root, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        return check.check(root)

    def test_a_port_found_by_binding_port_0_and_letting_it_go_is_named_with_its_line(self):
        found = self.problems({"Shared/tests/A.Tests/PortTests.cs": PICKED})
        self.assertEqual(1, len(found))
        self.assertTrue(found[0].startswith("Shared/tests/A.Tests/PortTests.cs:3: binds port 0"), found[0])

    def test_every_form_of_the_bind_is_found_in_csharp_and_typescript(self):
        found = self.problems({
            "P/tests/B.Tests/a.cs": "var a = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);\n",
            "P/tests/B.Tests/b.cs": "var b = TcpListener.Create(0);\n",
            "P/tests/B.Tests/c.cs": "socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));\n",
            "P/tests/Web.Tests/tests/d.spec.ts": "server.listen(0, '127.0.0.1', resolve)\n",
        })
        self.assertEqual(4, len(found), found)

    def test_a_listener_the_comment_says_is_held_or_kept_passes(self):
        self.assertEqual([], self.problems({
            "P/tests/B.Tests/a.cs": HELD,
            "P/tests/Web.Tests/tests/d.spec.ts": "  // the receiver binds port 0 itself and is kept listening\n  server.listen(0, '127.0.0.1', resolve)\n",
        }))

    def test_product_code_and_built_output_are_not_test_sources(self):
        self.assertEqual([], self.problems({
            "P/src/Server/Web.cs": PICKED,
            "P/tests/B.Tests/bin/Debug/x.cs": PICKED,
            "Shared/src/DbDataKit.Testing.Ports/TestPorts.cs": PICKED,
        }))


if __name__ == "__main__":
    unittest.main()
