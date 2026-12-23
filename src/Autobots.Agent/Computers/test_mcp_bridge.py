# Tests for mcp-bridge.py. Each test writes a fake stdio MCP server to a
# temporary folder and runs the bridge as Autobots runs it:
# python3 -I -c <text> <command> <request path>.
# Run: python3 test_mcp_bridge.py
# On Windows, use Git Bash and Docker, because fcntl and fork do not work there.
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import unittest
import uuid


SCRIPT_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "mcp-bridge.py")
with open(SCRIPT_PATH, encoding="utf-8") as script_file:
    SCRIPT_TEXT = script_file.read()

FAKE_SERVER_TEXT = '''
import json
import os
import sys
import time


def send(message):
    sys.stdout.write(json.dumps(message) + "\\n")
    sys.stdout.flush()


def main():
    sys.stdout.write("plain text from the server\\n")
    sys.stdout.flush()
    ping_sent = False
    while True:
        line = sys.stdin.readline()
        if not line:
            return
        try:
            message = json.loads(line)
        except ValueError:
            continue
        if not isinstance(message, dict) or "id" not in message:
            continue
        method = message.get("method")
        if method == "initialize":
            if not ping_sent:
                ping_sent = True
                send({"jsonrpc": "2.0", "id": 900, "method": "ping", "params": {}})
            send({"jsonrpc": "2.0", "id": message["id"], "result": {
                "protocolVersion": "2025-06-18", "capabilities": {},
                "serverInfo": {"name": "fake", "version": "1.0"}}})
        elif method == "tools/list":
            cursor = message.get("params", {}).get("cursor")
            if cursor:
                tools = [
                    {"name": "pid", "description": "Returns the pid.",
                     "inputSchema": {"type": "object", "properties": {}}, "extra": "drop"},
                    {"name": "image", "description": "Returns an image.",
                     "inputSchema": {"type": "object", "properties": {}}},
                ]
                send({"jsonrpc": "2.0", "id": message["id"], "result": {"tools": tools}})
            else:
                tools = [
                    {"name": "echo", "description": "Echoes text.",
                     "inputSchema": {"type": "object", "properties": {"text": {"type": "string"}}}},
                    {"name": "secret", "description": "Returns the secret.",
                     "inputSchema": {"type": "object", "properties": {}}, "extra": 1},
                ]
                send({"jsonrpc": "2.0", "id": message["id"],
                      "result": {"tools": tools, "nextCursor": "page-2"}})
        elif method == "tools/call":
            params = message.get("params", {})
            name = params.get("name")
            arguments = params.get("arguments") or {}
            if name == "slow":
                time.sleep(3)
                content = [{"type": "text", "text": "slow"}]
            elif name == "pid":
                content = [{"type": "text", "text": str(os.getpid())}]
            elif name == "secret":
                content = [{"type": "text", "text": os.environ.get("AUTOBOTS_TEST_SECRET", "missing")}]
            elif name == "image":
                content = [{"type": "image", "data": "aGVsbG8=", "mimeType": "image/png"},
                           {"type": "text", "text": "after image"}]
            else:
                content = [{"type": "text", "text": arguments.get("text", "hello")}]
            send({"jsonrpc": "2.0", "id": message["id"],
                  "result": {"content": content, "isError": False}})
        else:
            send({"jsonrpc": "2.0", "id": message["id"],
                  "error": {"code": -32601, "message": "unknown method"}})


if __name__ == "__main__":
    main()
'''


class McpBridgeTest(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.root, ignore_errors=True)
        self.home = os.path.join(self.root, "home")
        self.mcp_dir = os.path.join(self.root, "mcp")
        os.makedirs(self.home)
        self.server_path = os.path.join(self.root, "fake_server.py")
        with open(self.server_path, "w", encoding="utf-8", newline="\n") as server_file:
            server_file.write(FAKE_SERVER_TEXT)
        self.request_counter = 0

    def tearDown(self):
        self.stop_all_background_processes()

    def stop_all_background_processes(self):
        if not os.path.isdir(self.mcp_dir):
            return
        for file_name in list(os.listdir(self.mcp_dir)):
            if not file_name.endswith(".sock"):
                continue
            socket_path = os.path.join(self.mcp_dir, file_name)
            try:
                client_socket = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
                client_socket.settimeout(2)
                client_socket.connect(socket_path)
                client_socket.sendall((json.dumps({"kind": "stop"}) + "\n").encode("utf-8"))
                client_socket.close()
            except OSError:
                pass
            deadline = time.monotonic() + 5
            while os.path.lexists(socket_path) and time.monotonic() < deadline:
                time.sleep(0.05)

    def run_bridge(self, kind, server_id=None, stamp="aa11", tool=None, arguments=None,
                   timeout=10, extra_env=None, command=None, server_args=None):
        self.request_counter += 1
        request = {
            "id": server_id or str(uuid.uuid4()),
            "stamp": stamp,
            "command": command or sys.executable,
            "args": server_args if server_args is not None else [self.server_path],
            "timeout": timeout,
            "tool": tool,
            "arguments": arguments or {},
        }
        request_path = os.path.join(self.root, "request-%d.json" % self.request_counter)
        with open(request_path, "w", encoding="utf-8", newline="\n") as request_file:
            json.dump(request, request_file)
        env = dict(os.environ, HOME=self.home, AUTOBOTS_MCP_DIR=self.mcp_dir)
        if extra_env:
            env.update(extra_env)
        proc = subprocess.run(
            [sys.executable, "-I", "-c", SCRIPT_TEXT, kind, request_path],
            env=env, capture_output=True, text=True, timeout=30)
        self.assertFalse(os.path.exists(request_path), "The request file remains.")
        return proc

    def output_json(self, proc):
        self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
        self.assertEqual(proc.stdout.count("\n"), 1, proc.stdout)
        return json.loads(proc.stdout)

    def error_text(self, proc):
        self.assertEqual(proc.returncode, 1, proc.stdout + proc.stderr)
        self.assertEqual(proc.stdout.count("\n"), 1, proc.stdout)
        data = json.loads(proc.stdout)
        self.assertIn("error", data)
        return data["error"]

    def socket_path(self, server_id, stamp="aa11"):
        return os.path.join(self.mcp_dir, server_id + "-" + stamp + ".sock")

    def wait_until_gone(self, path, seconds=5):
        deadline = time.monotonic() + seconds
        while os.path.lexists(path) and time.monotonic() < deadline:
            time.sleep(0.05)
        return not os.path.lexists(path)

    def wait_pid_dead(self, pid, seconds=5):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            try:
                os.kill(pid, 0)
            except ProcessLookupError:
                return True
            except PermissionError:
                pass
            time.sleep(0.05)
        return False

    def test_list_reads_two_pages_and_keeps_only_three_fields(self):
        data = self.output_json(self.run_bridge("list"))
        self.assertEqual(data, {"tools": [
            {"name": "echo", "description": "Echoes text.",
             "inputSchema": {"type": "object", "properties": {"text": {"type": "string"}}}},
            {"name": "secret", "description": "Returns the secret.",
             "inputSchema": {"type": "object", "properties": {}}},
            {"name": "pid", "description": "Returns the pid.",
             "inputSchema": {"type": "object", "properties": {}}},
            {"name": "image", "description": "Returns an image.",
             "inputSchema": {"type": "object", "properties": {}}},
        ]})

    def test_two_calls_use_same_process_and_new_stamp_stops_old(self):
        server_id = str(uuid.uuid4())
        first = self.output_json(self.run_bridge("call", server_id, tool="pid"))
        second = self.output_json(self.run_bridge("call", server_id, tool="pid"))
        self.assertEqual(first, second)
        old_pid = int(first["content"][0]["text"])
        self.output_json(self.run_bridge("call", server_id, stamp="bb22", tool="pid"))
        self.assertTrue(self.wait_pid_dead(old_pid))
        self.assertTrue(self.wait_until_gone(self.socket_path(server_id, "aa11")))

    def test_two_commands_at_once_start_one_server(self):
        server_id = str(uuid.uuid4())
        procs = []
        for _ in range(2):
            procs.append(subprocess.Popen(
                [sys.executable, "-I", "-c", SCRIPT_TEXT, "call",
                 self.write_request_file(server_id, "cc33", "pid")],
                env=dict(os.environ, HOME=self.home, AUTOBOTS_MCP_DIR=self.mcp_dir),
                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True))
        outputs = []
        for proc in procs:
            stdout, _stderr = proc.communicate(timeout=30)
            self.assertEqual(proc.returncode, 0, stdout)
            outputs.append(json.loads(stdout)["content"][0]["text"])
        self.assertEqual(outputs[0], outputs[1])

    def write_request_file(self, server_id, stamp, tool):
        self.request_counter += 1
        request_path = os.path.join(self.root, "parallel-%d.json" % self.request_counter)
        with open(request_path, "w", encoding="utf-8", newline="\n") as request_file:
            json.dump({"id": server_id, "stamp": stamp, "command": sys.executable,
                       "args": [self.server_path], "timeout": 10, "tool": tool,
                       "arguments": {}}, request_file)
        return request_path

    def test_server_prints_plain_text_and_sends_ping(self):
        data = self.output_json(self.run_bridge("call", tool="echo", arguments={"text": "hi"}))
        self.assertEqual(data, {"content": [{"type": "text", "text": "hi"}], "isError": False})

    def test_environment_reaches_server_and_stays_out_of_files(self):
        data = self.output_json(self.run_bridge(
            "call", tool="secret", extra_env={"AUTOBOTS_TEST_SECRET": "secret-value-123"}))
        self.assertEqual(data["content"][0]["text"], "secret-value-123")
        for root, _dirs, file_names in os.walk(self.mcp_dir):
            for file_name in file_names:
                if file_name.endswith(".sock"):
                    continue
                with open(os.path.join(root, file_name), "rb") as file_handle:
                    self.assertNotIn(b"secret-value-123", file_handle.read())

    def test_server_exit_gives_error_with_stderr_and_next_command_starts(self):
        crash_code = "import sys; sys.stderr.write('boom from server\\n'); sys.exit(1)"
        proc = self.run_bridge("list", server_args=["-c", crash_code])
        error = self.error_text(proc)
        self.assertTrue(error.startswith("The server stopped at its start.\n"), error)
        self.assertIn("boom from server", error)
        server_id = "11111111-1111-1111-1111-111111111111"
        self.output_json(self.run_bridge("list", server_id=server_id))

    def test_missing_program_gives_error(self):
        proc = self.run_bridge("list", command="autobots-no-such-program", server_args=[])
        self.assertEqual(self.error_text(proc),
                         "The program autobots-no-such-program was not found.")

    def test_slow_tool_gives_time_error(self):
        proc = self.run_bridge("call", tool="slow", timeout=1, extra_env={"AUTOBOTS_MCP_IDLE": "1"})
        self.assertEqual(self.error_text(proc), "The server did not answer in time.")

    def test_image_block_has_no_data(self):
        data = self.output_json(self.run_bridge("call", tool="image"))
        self.assertEqual(data, {"content": [{"type": "image"},
                                            {"type": "text", "text": "after image"}],
                                "isError": False})

    def test_idle_process_server_and_socket_go_away(self):
        server_id = str(uuid.uuid4())
        data = self.output_json(self.run_bridge(
            "call", server_id, tool="pid", extra_env={"AUTOBOTS_MCP_IDLE": "1"}))
        pid = int(data["content"][0]["text"])
        self.assertTrue(self.wait_until_gone(self.socket_path(server_id), seconds=5))
        self.assertTrue(self.wait_pid_dead(pid))


if __name__ == "__main__":
    unittest.main()
