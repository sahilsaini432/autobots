# Bridge to a local MCP server in a Linux computer.
# Usage: python3 -I -c <text of this file> <command> <request path>
import fcntl, json, os, re, shutil, signal, socket, subprocess, sys, threading, time
JD, JL, M, TH, PP, K, PIPE, SL, LX, AF, SS, ENV = json.dumps, json.loads, time.monotonic, threading.Thread, subprocess.Popen, os.killpg, subprocess.PIPE, time.sleep, os.path.lexists, socket.AF_UNIX, socket.SOCK_STREAM, os.environ
R = re.compile(r"[0-9a-f-]{1,64}")
T = re.compile(r"[0-9a-f]{1,64}")
class X(Exception):
    pass
def E(o):
    return (JD(o) + "\n").encode()
def S(c, o):
    c.sendall(E(o))
def F(m):
    print(JD({"error": m}))
    sys.exit(1)
def C(c, m):
    if not c:
        F(m)
def P(f, r, s):
    return os.path.join(f, r + s)
def safe(fn):
    try:
        fn()
    except OSError:
        pass
def parse(b):
    try:
        return JL(b.decode("utf-8", errors="replace"))
    except ValueError:
        return None
def req_read(p):
    try:
        text = open(p, encoding="utf-8").read()
    except OSError:
        F("The request file does not exist.")
    safe(lambda: os.unlink(p))
    d = parse(text.encode())
    C(isinstance(d, dict), "The request file is not valid JSON.")
    rid, stamp = d.get("id"), d.get("stamp")
    C(isinstance(rid, str) and bool(R.fullmatch(rid)) and isinstance(stamp, str)
      and bool(T.fullmatch(stamp)), "The request has a bad id or stamp.")
    cmd, args = d.get("command"), d.get("args")
    C(isinstance(cmd, str) and bool(cmd) and isinstance(args, list)
      and all(isinstance(v, str) for v in args), "The request has bad arguments.")
    timeout = d.get("timeout", 120)
    arguments = d.get("arguments", {})
    C(not isinstance(timeout, bool) and isinstance(timeout, (int, float)) and timeout > 0
      and isinstance(arguments, dict), "The request has bad arguments.")
    return {"id": rid, "stamp": stamp, "command": cmd, "args": args,
            "timeout": float(timeout), "tool": d.get("tool"), "arguments": arguments}
def get_dir():
    folder = ENV.get("AUTOBOTS_MCP_DIR") or "/tmp/autobots/mcp"
    if not os.path.exists(folder):
        os.makedirs(folder, mode=0o700, exist_ok=True)
        os.chmod(folder, 0o700)
        return folder
    C(os.path.isdir(folder), "The MCP path is not a folder.")
    C(os.stat(folder).st_uid == os.getuid(), "The MCP folder has another owner.")
    safe(lambda: os.chmod(folder, 0o700))
    return folder
def s_err(folder, rid):
    try:
        tail = open(P(folder, rid, ".log"), "rb").read().decode("utf-8", errors="replace")[-2000:]
    except OSError:
        tail = ""
    return "The server stopped at its start." + ("\n" + tail if tail else "")
class D:
    def __init__(self, f, q):
        self.q, self.rid, self.st = q, q["id"], q["stamp"]
        self.p, self.lg = P(f, self.rid, "-" + self.st + ".sock"), P(f, self.rid, ".log")
        self.wl, self.w, self.n = threading.Lock(), {}, 1
        self.rdy, self.stop, self.sv = False, False, None
        self.li, self.lf, self.act, self.last = None, None, 0, M()
    def write(self, o):
        with self.wl:
            self.sv.stdin.write(E(o))
            self.sv.stdin.flush()
    def notify(self, m, pr):
        safe(lambda: self.write({"jsonrpc": "2.0", "method": m, "params": pr}))
    def rpc(self, m, pr, dl):
        i = self.n
        self.n += 1
        h, ev = {"result": None, "error": None}, threading.Event()
        w, sv = self.w, self.sv
        w[i] = (ev, h)
        safe(lambda: self.write({"jsonrpc": "2.0", "id": i, "method": m, "params": pr}))
        while not ev.wait(.05):
            if self.stop or sv.poll() is not None:
                w.pop(i, None)
                raise X("The server stopped.")
            if dl is not None and M() > dl:
                w.pop(i, None)
                if m == "tools/call":
                    self.notify("notifications/cancelled", {"requestId": i})
                raise X("The server did not answer in time.")
        w.pop(i, None)
        if h["error"] is not None:
            raise X(h["error"])
        return h["result"]
    def reader(self):
        for line in self.sv.stdout:
            msg = parse(line)
            if not isinstance(msg, dict) or "id" not in msg:
                continue
            if "method" in msg:
                rep = ({"jsonrpc": "2.0", "id": msg["id"], "result": {}}
                       if msg["method"] == "ping" else
                       {"jsonrpc": "2.0", "id": msg["id"],
                        "error": {"code": -32601, "message": "The method does not exist."}})
                safe(lambda: self.write(rep))
                continue
            item = self.w.get(msg["id"])
            if item is not None:
                ev, h = item
                if isinstance(msg.get("error"), dict):
                    h["error"] = msg["error"].get("message") or "The server returned an error."
                else:
                    h["result"] = msg.get("result")
                ev.set()
        self.stop = True
        for ev, h in list(self.w.values()):
            h["error"] = "The server stopped."
            ev.set()
    def op(self, msg, dl):
        if msg.get("kind") == "list":
            tools, cur = [], None
            for _ in range(50):
                res = self.rpc("tools/list", {"cursor": cur} if cur else {}, dl)
                if not isinstance(res, dict):
                    raise X("The server returned a bad result.")
                if isinstance(res.get("tools"), list):
                    tools.extend(v for v in res["tools"] if isinstance(v, dict))
                cur = res.get("nextCursor")
                if not cur:
                    break
            return {"tools": tools}
        res = self.rpc("tools/call", {"name": msg.get("tool"),
                                      "arguments": msg.get("arguments") or {}}, dl)
        if not isinstance(res, dict):
            raise X("The server returned a bad result.")
        content = res.get("content") if isinstance(res.get("content"), list) else []
        out, used, cut = [], 0, False
        for b in content:
            if not isinstance(b, dict):
                continue
            if b.get("type") == "text" and isinstance(b.get("text"), str):
                if cut:
                    continue
                t = b["text"]
                if used + len(t) <= 200000:
                    out.append(b)
                    used += len(t)
                else:
                    out.append({**b, "text": t[:max(200000 - used - 5, 0)] + "[cut]"})
                    cut = True
            elif "type" in b:
                out.append({"type": b["type"]})
        return {"content": out,
                "isError": res.get("isError") is True}
    def handle(self, c):
        try:
            msg = parse(c.makefile("rb").readline())
            if not isinstance(msg, dict):
                return
            self.last = M()
            k = msg.get("kind")
            if k == "probe":
                S(c, {"ready": self.rdy})
                return
            if k == "stop":
                self.stop = True
                safe(lambda: S(c, {"ok": True}))
                return
            if k not in ("list", "call"):
                S(c, {"error": "The kind is bad."})
                return
            dl = M() + float(msg.get("timeout") or 10)
            while not self.rdy and not self.stop and M() <= dl:
                SL(.02)
            if self.stop or not self.rdy:
                S(c, {"error": "The server stopped." if self.stop else "The server did not answer in time."})
                return
            self.act += 1
            try:
                data = self.op(msg, dl)
            except X as e:
                data = {"error": str(e)}
            finally:
                self.act -= 1
            self.last = M()
            S(c, data)
        finally:
            safe(c.close)
    def accept(self):
        while not self.stop:
            try:
                c, _ = self.li.accept()
            except OSError:
                break
            TH(target=self.handle, args=(c,), daemon=True).start()
    def shutdown(self):
        self.stop = True
        sv = self.sv
        if sv is not None and sv.poll() is None:
            safe(lambda: K(sv.pid, signal.SIGTERM))
            end = M() + 3
            while sv.poll() is None and M() < end:
                SL(.05)
            if sv.poll() is None:
                safe(lambda: K(sv.pid, signal.SIGKILL))
                safe(lambda: sv.wait(timeout=1))
        for o in (self.li, self.lf):
            safe(lambda o=o: o.close() if o else None)
        safe(lambda: os.unlink(self.p))
    def start(self):
        os.umask(0o077)
        safe(lambda: os.unlink(self.p))
        self.li = socket.socket(AF, SS)
        self.li.bind(self.p)
        self.li.listen(16)
        self.lf = open(self.lg, "wb")
        os.chmod(self.lg, 0o600)
        try:
            self.sv = PP([self.q["command"]] + list(self.q["args"]),
                cwd=ENV.get("HOME") or "/", stdin=PIPE,
                stdout=PIPE, stderr=self.lf,
                start_new_session=True)
        except (OSError, ValueError):
            self.shutdown()
            os._exit(1)
        for fn in (self.reader, self.accept):
            TH(target=fn, daemon=True).start()
        try:
            self.rpc("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                    "clientInfo": {"name": "Autobots", "version": "1.0"}}, None)
        except X:
            self.shutdown()
            os._exit(1)
        self.notify("notifications/initialized", {})
        self.rdy = True
        self.last = M()
        try:
            idle = float(ENV.get("AUTOBOTS_MCP_IDLE") or 600)
        except ValueError:
            idle = 600
        idle = idle if idle > 0 else 600
        while not self.stop and not (self.act == 0 and M() - self.last > idle):
            SL(.1)
        self.shutdown()
        os._exit(0)
def spawn(f, q):
    pid = os.fork()
    if pid != 0:
        os.waitpid(pid, 0)
        return
    os.setsid()
    if os.fork() != 0:
        os._exit(0)
    dn = os.open("/dev/null", os.O_RDWR)
    for fd in (0, 1, 2):
        os.dup2(dn, fd)
    os.closerange(3, 4096)
    try:
        D(f, q).start()
    except Exception:
        pass
    os._exit(1)
def ask(p, kind):
    try:
        c = socket.socket(AF, SS)
        c.settimeout(1)
        c.connect(p)
    except OSError:
        return None
    S(c, {"kind": kind})
    d = parse(c.makefile("rb").readline())
    c.close()
    return d
def probe(p):
    d = ask(p, "probe")
    return d["ready"] if isinstance(d, dict) and isinstance(d.get("ready"), bool) else None
def gone(p, secs):
    end = M() + secs
    while LX(p) and M() < end:
        SL(.05)
    return not LX(p)
def wait_rdy(p, dl):
    missing = 0
    while True:
        if M() > dl:
            return "timeout"
        if probe(p) is True:
            return "ready"
        missing = missing + 1 if not LX(p) else 0
        if missing >= 10:
            return "died"
        SL(.05)
def ensure(f, q, dl):
    fd = os.open(P(f, q["id"], ".lock"), os.O_CREAT | os.O_RDWR, 0o600)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX)
        names = os.listdir(f)
        for name in names:
            if (name.startswith(q["id"] + "-") and name.endswith(".sock")
                    and name[len(q["id"]) + 1:-5] != q["stamp"]):
                other = P(f, "", name)
                if ask(other, "stop") is not None:
                    gone(other, 4)
                else:
                    safe(lambda: os.unlink(other))
        p = P(f, q["id"], "-" + q["stamp"] + ".sock")
        started = False
        def to():
            ask(p, "stop")
            gone(p, 2)
            raise X("The server did not answer in time.")
        while True:
            state = probe(p)
            if state is True:
                return
            if state is False:
                res = wait_rdy(p, dl)
                if res == "ready":
                    return
                if res == "timeout":
                    to()
                if started:
                    raise X(s_err(f, q["id"]))
                continue
            C(shutil.which(q["command"]) is not None,
              f"The program {q['command']} was not found.")
            safe(lambda: os.unlink(p))
            spawn(f, q)
            started = True
            res = wait_rdy(p, dl)
            if res == "ready":
                return
            if res == "timeout":
                to()
            raise X(s_err(f, q["id"]))
    finally:
        safe(lambda: os.close(fd))
def client(f, q, kind, dl):
    p = P(f, q["id"], "-" + q["stamp"] + ".sock")
    left = dl - M()
    if left <= 0:
        raise X("The server did not answer in time.")
    msg = {"kind": kind, "timeout": left}
    if kind == "call":
        msg["tool"], msg["arguments"] = q["tool"], q["arguments"]
    try:
        c = socket.socket(AF, SS)
        c.settimeout(left)
        c.connect(p)
        S(c, msg)
        line = c.makefile("rb").readline()
        c.close()
    except OSError:
        line = None
    data = parse(line) if line else None
    if isinstance(data, dict):
        if "error" in data:
            raise X(str(data["error"]))
        return data
    if not gone(p, 0.5):
        raise X("The server stopped.")
    raise X(s_err(f, q["id"]))
def main():
    C(len(sys.argv) == 3, "The command line is bad.")
    kind = sys.argv[1]
    C(kind in ("list", "call"), "The command is bad.")
    q = req_read(sys.argv[2])
    C(kind != "call" or (isinstance(q["tool"], str) and bool(q["tool"])),
      "The request has a bad tool.")
    dl = M() + q["timeout"]
    try:
        f = get_dir()
        ensure(f, q, dl)
        print(JD(client(f, q, kind, dl)))
    except X as e:
        F(str(e))
    except OSError:
        F("The server stopped.")
main()
