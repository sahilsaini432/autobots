# Bridge to a local MCP server in a Linux computer.
# Usage: python3 -I -c <text of this file> <command> <request path>
#
# Commands:
#   list
#       Prints {"tools": [{"name": "...", "description": "...", "inputSchema": {...}}]}.
#   call
#       Prints {"content": [...], "isError": false}.
#
# Request file: a JSON object with the fields "id", "stamp", "command", "args",
# "timeout", "tool", and "arguments". The bridge reads the file and deletes it at once.
# A failure prints {"error": "<text>"} and exits with code 1.
# Stdout has exactly one line of JSON.
#
# Folder: $AUTOBOTS_MCP_DIR, or /tmp/autobots/mcp, with mode 0700.
# Socket: <folder>/<id>-<stamp>.sock. Lock file: <folder>/<id>.lock.
# Environment: $HOME gives the working folder for the server. $AUTOBOTS_MCP_IDLE
# sets the idle stop delay in seconds. The default value is 600.
# The server gets the environment of the command. The bridge never writes an
# environment value to a file or to an error text.
import fcntl
import json
import os
import re
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time


DEFAULT_MCP_DIR = "/tmp/autobots/mcp"
DEFAULT_TIMEOUT_SECONDS = 120.0
DEFAULT_IDLE_SECONDS = 600.0
MAX_TEXT_LENGTH = 200000
MAX_LIST_PAGES = 50
MAX_LOG_TAIL_LENGTH = 2000
SERVER_STOP_WAIT_SECONDS = 3.0
PROTOCOL_VERSION = "2025-06-18"
CLIENT_NAME = "Autobots"
CLIENT_VERSION = "1.0"
REQUEST_ID_RE = re.compile(r"[0-9a-f-]{1,64}")
STAMP_RE = re.compile(r"[0-9a-f]{1,64}")


class BridgeError(Exception):
    pass


def fail(message):
    print(json.dumps({"error": message}))
    sys.exit(1)


def require(condition, message):
    if not condition:
        fail(message)


def encode_message(message):
    return (json.dumps(message) + "\n").encode("utf-8")


def parse_json_bytes(raw_bytes):
    try:
        return json.loads(raw_bytes.decode("utf-8", errors="replace"))
    except ValueError:
        return None


def ignore_os_error(function_call):
    try:
        function_call()
    except OSError:
        pass


def close_quietly(closeable):
    if closeable is not None:
        ignore_os_error(closeable.close)


def read_request_file(request_path):
    try:
        with open(request_path, encoding="utf-8") as request_file:
            request_text = request_file.read()
    except OSError:
        fail("The request file does not exist.")
    ignore_os_error(lambda: os.unlink(request_path))
    request_data = parse_json_bytes(request_text.encode("utf-8"))
    require(isinstance(request_data, dict), "The request file is not valid JSON.")
    request_id = request_data.get("id")
    stamp = request_data.get("stamp")
    require(isinstance(request_id, str) and REQUEST_ID_RE.fullmatch(request_id)
            and isinstance(stamp, str) and STAMP_RE.fullmatch(stamp),
            "The request has a bad id or stamp.")
    command = request_data.get("command")
    arguments_list = request_data.get("args")
    require(isinstance(command, str) and bool(command)
            and isinstance(arguments_list, list)
            and all(isinstance(item, str) for item in arguments_list),
            "The request has bad arguments.")
    timeout = request_data.get("timeout", DEFAULT_TIMEOUT_SECONDS)
    arguments = request_data.get("arguments", {})
    require(not isinstance(timeout, bool) and isinstance(timeout, (int, float))
            and timeout > 0 and isinstance(arguments, dict),
            "The request has bad arguments.")
    return {"id": request_id, "stamp": stamp, "command": command,
            "args": list(arguments_list), "timeout": float(timeout),
            "tool": request_data.get("tool"), "arguments": arguments}


def get_mcp_folder():
    folder = os.environ.get("AUTOBOTS_MCP_DIR") or DEFAULT_MCP_DIR
    if not os.path.exists(folder):
        try:
            os.makedirs(folder, mode=0o700, exist_ok=True)
            os.chmod(folder, 0o700)
        except OSError:
            fail("The MCP folder cannot be created.")
        return folder
    require(os.path.isdir(folder), "The MCP path is not a folder.")
    try:
        folder_owner = os.stat(folder).st_uid
    except OSError:
        fail("The MCP folder cannot be read.")
    require(folder_owner == os.getuid(), "The MCP folder has another owner.")
    ignore_os_error(lambda: os.chmod(folder, 0o700))
    return folder


def socket_path_for(folder, request):
    return os.path.join(folder, request["id"] + "-" + request["stamp"] + ".sock")


def lock_path_for(folder, request_id):
    return os.path.join(folder, request_id + ".lock")


def log_path_for(folder, request_id):
    return os.path.join(folder, request_id + ".log")


def startup_error_message(folder, request_id):
    try:
        with open(log_path_for(folder, request_id), "rb") as log_file:
            log_tail = log_file.read().decode("utf-8", errors="replace")[-MAX_LOG_TAIL_LENGTH:]
    except OSError:
        log_tail = ""
    if log_tail:
        return "The server stopped at its start.\n" + log_tail
    return "The server stopped at its start."


class McpBackgroundProcess:
    def __init__(self, folder, request):
        self.folder = folder
        self.request = request
        self.request_id = request["id"]
        self.socket_path = socket_path_for(folder, request)
        self.log_path = log_path_for(folder, request["id"])
        self.write_lock = threading.Lock()
        self.request_lock = threading.Lock()
        self.activity_lock = threading.Lock()
        self.next_request_id = 1
        self.pending_requests = {}
        self.ready = False
        self.stop_requested = False
        self.shutdown_started = False
        self.server_process = None
        self.listener_socket = None
        self.log_file = None
        self.active_call_count = 0
        self.last_activity_time = time.monotonic()

    def write_to_server(self, message):
        with self.write_lock:
            if self.server_process is None or self.server_process.stdin is None:
                raise BridgeError("The server stopped.")
            try:
                self.server_process.stdin.write(encode_message(message))
                self.server_process.stdin.flush()
            except (OSError, ValueError):
                raise BridgeError("The server stopped.")

    def send_notification(self, method, params):
        try:
            self.write_to_server({"jsonrpc": "2.0", "method": method, "params": params})
        except BridgeError:
            pass

    def rpc(self, method, params, deadline):
        with self.request_lock:
            request_id = self.next_request_id
            self.next_request_id += 1
            response_event = threading.Event()
            response_holder = {"result": None, "error": None}
            self.pending_requests[request_id] = (response_event, response_holder)
        try:
            self.write_to_server({"jsonrpc": "2.0", "id": request_id,
                                  "method": method, "params": params})
        except BridgeError:
            with self.request_lock:
                self.pending_requests.pop(request_id, None)
            raise
        while not response_event.wait(0.05):
            if self.stop_requested or (self.server_process is not None
                                        and self.server_process.poll() is not None):
                with self.request_lock:
                    self.pending_requests.pop(request_id, None)
                raise BridgeError("The server stopped.")
            if deadline is not None and time.monotonic() > deadline:
                with self.request_lock:
                    self.pending_requests.pop(request_id, None)
                if method == "tools/call":
                    self.send_notification("notifications/cancelled", {"requestId": request_id})
                raise BridgeError("The server did not answer in time.")
        with self.request_lock:
            self.pending_requests.pop(request_id, None)
        if response_holder["error"] is not None:
            raise BridgeError(response_holder["error"])
        return response_holder["result"]

    def read_server_lines(self):
        while True:
            line_bytes = self.server_process.stdout.readline()
            if not line_bytes:
                break
            message = parse_json_bytes(line_bytes)
            if not isinstance(message, dict) or "id" not in message:
                continue
            if "method" in message:
                if message["method"] == "ping":
                    reply = {"jsonrpc": "2.0", "id": message["id"], "result": {}}
                else:
                    reply = {"jsonrpc": "2.0", "id": message["id"],
                             "error": {"code": -32601, "message": "The method does not exist."}}
                try:
                    self.write_to_server(reply)
                except BridgeError:
                    pass
                continue
            with self.request_lock:
                pending_item = self.pending_requests.get(message["id"])
            if pending_item is None:
                continue
            response_event, response_holder = pending_item
            error_value = message.get("error")
            if isinstance(error_value, dict):
                response_holder["error"] = error_value.get("message") or "The server returned an error."
            else:
                response_holder["result"] = message.get("result")
            response_event.set()
        self.stop_requested = True
        with self.request_lock:
            pending_items = list(self.pending_requests.values())
        for response_event, response_holder in pending_items:
            response_holder["error"] = "The server stopped."
            response_event.set()

    def list_tools(self, deadline):
        tools = []
        cursor = None
        for _page_number in range(MAX_LIST_PAGES):
            params = {"cursor": cursor} if isinstance(cursor, str) and cursor else {}
            result = self.rpc("tools/list", params, deadline)
            if not isinstance(result, dict):
                raise BridgeError("The server returned a bad result.")
            page_tools = result.get("tools")
            if isinstance(page_tools, list):
                for tool_entry in page_tools:
                    if isinstance(tool_entry, dict):
                        tools.append({field: tool_entry[field]
                                      for field in ("name", "description", "inputSchema")
                                      if field in tool_entry})
            cursor = result.get("nextCursor")
            if not isinstance(cursor, str) or not cursor:
                break
        return {"tools": tools}

    def call_tool(self, message, deadline):
        result = self.rpc("tools/call",
                          {"name": message.get("tool"),
                           "arguments": message.get("arguments") or {}}, deadline)
        if not isinstance(result, dict):
            raise BridgeError("The server returned a bad result.")
        content = result.get("content") if isinstance(result.get("content"), list) else []
        output_content = []
        total_text_length = 0
        text_cut = False
        for block in content:
            if not isinstance(block, dict):
                continue
            if block.get("type") == "text" and isinstance(block.get("text"), str):
                if text_cut:
                    continue
                text_value = block["text"]
                if total_text_length + len(text_value) <= MAX_TEXT_LENGTH:
                    output_content.append(block)
                    total_text_length += len(text_value)
                else:
                    remaining_length = MAX_TEXT_LENGTH - total_text_length
                    if remaining_length > 5:
                        output_content.append({**block, "text": text_value[:remaining_length - 5] + "[cut]"})
                    elif remaining_length > 0:
                        output_content.append({**block, "text": "[cut]"[:remaining_length]})
                    text_cut = True
                    total_text_length = MAX_TEXT_LENGTH
            elif isinstance(block.get("type"), str):
                output_content.append({"type": block["type"]})
        return {"content": output_content, "isError": result.get("isError") is True}

    def handle_client(self, client_socket):
        try:
            client_file = client_socket.makefile("rb")
            try:
                line_bytes = client_file.readline()
            finally:
                close_quietly(client_file)
            message = parse_json_bytes(line_bytes)
            if not isinstance(message, dict):
                return
            with self.activity_lock:
                self.last_activity_time = time.monotonic()
            kind = message.get("kind")
            if kind == "probe":
                try:
                    send_message(client_socket, {"ready": self.ready})
                except OSError:
                    pass
                return
            if kind == "stop":
                self.stop_requested = True
                try:
                    send_message(client_socket, {"ok": True})
                except OSError:
                    pass
                return
            if kind not in ("list", "call"):
                try:
                    send_message(client_socket, {"error": "The kind has an unknown value."})
                except OSError:
                    pass
                return
            try:
                timeout_value = float(message.get("timeout") or 10)
            except (TypeError, ValueError):
                try:
                    send_message(client_socket, {"error": "The timeout has a bad value."})
                except OSError:
                    pass
                return
            deadline = time.monotonic() + timeout_value
            while not self.ready and not self.stop_requested and time.monotonic() <= deadline:
                time.sleep(0.02)
            if self.stop_requested or not self.ready:
                try:
                    send_message(client_socket, {"error": "The server stopped." if self.stop_requested
                                                 else "The server did not answer in time."})
                except OSError:
                    pass
                return
            with self.activity_lock:
                self.active_call_count += 1
                self.last_activity_time = time.monotonic()
            try:
                if kind == "list":
                    data = self.list_tools(deadline)
                else:
                    data = self.call_tool(message, deadline)
            except BridgeError as error:
                data = {"error": str(error)}
            except Exception:
                data = {"error": "The server stopped."}
            finally:
                with self.activity_lock:
                    self.active_call_count -= 1
                    self.last_activity_time = time.monotonic()
            try:
                send_message(client_socket, data)
            except OSError:
                pass
        finally:
            close_quietly(client_socket)

    def accept_clients(self):
        self.listener_socket.settimeout(0.5)
        while not self.stop_requested:
            try:
                client_socket, _address = self.listener_socket.accept()
            except socket.timeout:
                continue
            except OSError:
                break
            threading.Thread(target=self.handle_client, args=(client_socket,), daemon=True).start()

    def shutdown(self):
        if self.shutdown_started:
            return
        self.shutdown_started = True
        self.stop_requested = True
        server_process = self.server_process
        if server_process is not None and server_process.poll() is None:
            ignore_os_error(lambda: os.killpg(server_process.pid, signal.SIGTERM))
            stop_deadline = time.monotonic() + SERVER_STOP_WAIT_SECONDS
            while server_process.poll() is None and time.monotonic() < stop_deadline:
                time.sleep(0.05)
            if server_process.poll() is None:
                ignore_os_error(lambda: os.killpg(server_process.pid, signal.SIGKILL))
                try:
                    server_process.wait(timeout=1)
                except (OSError, subprocess.TimeoutExpired):
                    pass
        close_quietly(self.listener_socket)
        close_quietly(self.log_file)
        if server_process is not None:
            close_quietly(server_process.stdin)
        ignore_os_error(lambda: os.unlink(self.socket_path))

    def start(self):
        os.umask(0o077)
        ignore_os_error(lambda: os.unlink(self.socket_path))
        self.listener_socket = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.listener_socket.bind(self.socket_path)
        self.listener_socket.listen(16)
        log_descriptor = os.open(self.log_path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        self.log_file = os.fdopen(log_descriptor, "wb")
        os.chmod(self.log_path, 0o600)
        try:
            self.server_process = subprocess.Popen(
                [self.request["command"], *self.request["args"]],
                cwd=os.environ.get("HOME") or "/", stdin=subprocess.PIPE,
                stdout=subprocess.PIPE, stderr=self.log_file, start_new_session=True)
        except (OSError, ValueError):
            self.shutdown()
            os._exit(1)
        threading.Thread(target=self.read_server_lines, daemon=True).start()
        threading.Thread(target=self.accept_clients, daemon=True).start()
        try:
            self.rpc("initialize",
                     {"protocolVersion": PROTOCOL_VERSION, "capabilities": {},
                      "clientInfo": {"name": CLIENT_NAME, "version": CLIENT_VERSION}}, None)
        except BridgeError:
            self.shutdown()
            os._exit(1)
        self.send_notification("notifications/initialized", {})
        self.ready = True
        with self.activity_lock:
            self.last_activity_time = time.monotonic()
        try:
            idle_seconds = float(os.environ.get("AUTOBOTS_MCP_IDLE") or DEFAULT_IDLE_SECONDS)
        except ValueError:
            idle_seconds = DEFAULT_IDLE_SECONDS
        if idle_seconds <= 0:
            idle_seconds = DEFAULT_IDLE_SECONDS
        while not self.stop_requested:
            with self.activity_lock:
                idle_now = self.active_call_count == 0 and time.monotonic() - self.last_activity_time > idle_seconds
            if idle_now:
                break
            time.sleep(0.1)
        self.shutdown()
        os._exit(0)


def close_all_inherited_descriptors():
    # A held lock descriptor keeps the lock until the background process ends.
    try:
        descriptor_names = os.listdir("/proc/self/fd")
    except OSError:
        descriptor_names = None
    if descriptor_names is not None:
        for descriptor_name in descriptor_names:
            try:
                descriptor_number = int(descriptor_name)
            except ValueError:
                continue
            if descriptor_number > 2:
                ignore_os_error(lambda descriptor_number=descriptor_number: os.close(descriptor_number))
        return
    maximum_descriptor = 4096
    try:
        import resource
        _current_limit, maximum_descriptor = resource.getrlimit(resource.RLIMIT_NOFILE)
        if maximum_descriptor == resource.RLIM_INFINITY:
            maximum_descriptor = 1048576
    except Exception:
        pass
    os.closerange(3, maximum_descriptor)


def spawn_background_process(folder, request):
    first_child_pid = os.fork()
    if first_child_pid != 0:
        try:
            os.waitpid(first_child_pid, 0)
        except ChildProcessError:
            pass
        return
    os.setsid()
    if os.fork() != 0:
        os._exit(0)
    try:
        dev_null_descriptor = os.open("/dev/null", os.O_RDWR)
        for standard_descriptor in (0, 1, 2):
            os.dup2(dev_null_descriptor, standard_descriptor)
        close_all_inherited_descriptors()
        McpBackgroundProcess(folder, request).start()
    except Exception:
        pass
    os._exit(1)


def send_message(socket_object, message):
    socket_object.sendall(encode_message(message))


def ask_server(socket_path, kind):
    try:
        client_socket = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        client_socket.settimeout(1)
        client_socket.connect(socket_path)
    except OSError:
        return None
    try:
        send_message(client_socket, {"kind": kind})
        client_file = client_socket.makefile("rb")
        try:
            line_bytes = client_file.readline()
        finally:
            close_quietly(client_file)
    except OSError:
        return None
    finally:
        close_quietly(client_socket)
    return parse_json_bytes(line_bytes) if line_bytes else None


def probe_server(socket_path):
    response = ask_server(socket_path, "probe")
    if isinstance(response, dict) and isinstance(response.get("ready"), bool):
        return response["ready"]
    return None


def wait_until_gone(path, seconds):
    deadline = time.monotonic() + seconds
    while os.path.lexists(path) and time.monotonic() < deadline:
        time.sleep(0.05)
    return not os.path.lexists(path)


def wait_for_ready(socket_path, deadline):
    missing_count = 0
    while True:
        if time.monotonic() > deadline:
            return "timeout"
        probe_result = probe_server(socket_path)
        if probe_result is True:
            return "ready"
        if probe_result is False:
            missing_count = 0
        else:
            missing_count += 1
            if missing_count >= 10:
                return "died"
        time.sleep(0.05)


def stop_old_processes(folder, request):
    try:
        file_names = os.listdir(folder)
    except OSError:
        return
    prefix = request["id"] + "-"
    for file_name in file_names:
        if not file_name.startswith(prefix) or not file_name.endswith(".sock"):
            continue
        stamp_part = file_name[len(prefix):-len(".sock")]
        if stamp_part == request["stamp"]:
            continue
        old_socket_path = os.path.join(folder, file_name)
        if ask_server(old_socket_path, "stop") is not None:
            wait_until_gone(old_socket_path, 4)
        else:
            ignore_os_error(lambda: os.unlink(old_socket_path))


def ensure_server(folder, request, deadline):
    lock_descriptor = os.open(lock_path_for(folder, request["id"]), os.O_CREAT | os.O_RDWR, 0o600)
    try:
        fcntl.flock(lock_descriptor, fcntl.LOCK_EX)
        stop_old_processes(folder, request)
        socket_path = socket_path_for(folder, request)
        server_started = False
        while True:
            probe_result = probe_server(socket_path)
            if probe_result is True:
                return
            if probe_result is False:
                ready_result = wait_for_ready(socket_path, deadline)
                if ready_result == "ready":
                    return
                if ready_result == "timeout":
                    ask_server(socket_path, "stop")
                    wait_until_gone(socket_path, 2)
                    raise BridgeError("The server did not answer in time.")
                if server_started:
                    raise BridgeError(startup_error_message(folder, request["id"]))
                continue
            if shutil.which(request["command"]) is None:
                raise BridgeError("The program %s was not found." % request["command"])
            ignore_os_error(lambda: os.unlink(socket_path))
            spawn_background_process(folder, request)
            server_started = True
            ready_result = wait_for_ready(socket_path, deadline)
            if ready_result == "ready":
                return
            if ready_result == "timeout":
                ask_server(socket_path, "stop")
                wait_until_gone(socket_path, 2)
                raise BridgeError("The server did not answer in time.")
            raise BridgeError(startup_error_message(folder, request["id"]))
    finally:
        ignore_os_error(lambda: os.close(lock_descriptor))


def request_from_background(folder, request, kind, deadline):
    socket_path = socket_path_for(folder, request)
    remaining_seconds = deadline - time.monotonic()
    if remaining_seconds <= 0:
        raise BridgeError("The server did not answer in time.")
    message = {"kind": kind, "timeout": remaining_seconds}
    if kind == "call":
        message["tool"] = request["tool"]
        message["arguments"] = request["arguments"]
    try:
        client_socket = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        # The daemon owns the deadline. A short grace period lets the daemon answer first.
        client_socket.settimeout(remaining_seconds + 1.0)
        client_socket.connect(socket_path)
        send_message(client_socket, message)
        client_file = client_socket.makefile("rb")
        try:
            line_bytes = client_file.readline()
        finally:
            close_quietly(client_file)
    except OSError:
        line_bytes = None
    finally:
        close_quietly(client_socket)
    data = parse_json_bytes(line_bytes) if line_bytes else None
    if isinstance(data, dict):
        if "error" in data:
            raise BridgeError(str(data["error"]))
        return data
    if not wait_until_gone(socket_path, 0.5):
        raise BridgeError("The server stopped.")
    raise BridgeError(startup_error_message(folder, request["id"]))


def main():
    require(len(sys.argv) == 3, "The command line is bad.")
    kind = sys.argv[1]
    require(kind in ("list", "call"), "The command is bad.")
    request = read_request_file(sys.argv[2])
    require(kind != "call" or (isinstance(request["tool"], str) and bool(request["tool"])),
            "The request has a bad tool.")
    deadline = time.monotonic() + request["timeout"]
    try:
        folder = get_mcp_folder()
        ensure_server(folder, request, deadline)
        print(json.dumps(request_from_background(folder, request, kind, deadline)))
    except BridgeError as error:
        fail(str(error))
    except OSError:
        fail("The server stopped.")


main()
