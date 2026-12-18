# A shell on a pseudo-terminal behind a Unix socket. The screen gateway (websockify) carries the
# WebSocket of the browser to this socket. Each connection gets its own shell.
#
# Usage: python3 -I terminal-server.py SOCKET_PATH WORKING_DIRECTORY
#
# Frames from the browser: [kind: u8][length: u32 big endian][payload].
#   kind 0: input bytes for the shell.
#   kind 1: resize, payload is cols u16 and rows u16 (big endian).
# Output of the shell goes to the browser as raw bytes.
import fcntl
import os
import pty
import select
import signal
import socket
import struct
import sys
import termios

MAX_PAYLOAD = 1 << 20


def serve_connection(conn, cwd):
    pid, master = pty.fork()
    if pid == 0:
        try:
            os.chdir(cwd)
        except OSError:
            os.chdir(os.path.expanduser("~") if os.path.isdir(os.path.expanduser("~")) else "/")
        env = dict(os.environ, TERM="xterm-256color")
        shell = os.environ.get("SHELL") or "/bin/bash"
        if not os.path.exists(shell):
            shell = "/bin/sh"
        os.execve(shell, [shell, "-l"], env)

    buffer = b""
    try:
        while True:
            readable, _, _ = select.select([conn, master], [], [])
            if master in readable:
                try:
                    data = os.read(master, 65536)
                except OSError:
                    data = b""
                if not data:
                    break
                conn.sendall(data)
            if conn in readable:
                data = conn.recv(65536)
                if not data:
                    break
                buffer += data
                while len(buffer) >= 5:
                    kind = buffer[0]
                    length = struct.unpack(">I", buffer[1:5])[0]
                    if length > MAX_PAYLOAD:
                        return
                    if len(buffer) < 5 + length:
                        break
                    payload = buffer[5:5 + length]
                    buffer = buffer[5 + length:]
                    if kind == 0:
                        os.write(master, payload)
                    elif kind == 1 and length == 4:
                        cols, rows = struct.unpack(">HH", payload)
                        fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))
    except OSError:
        pass
    finally:
        try:
            os.kill(pid, signal.SIGHUP)
        except OSError:
            pass
        try:
            os.waitpid(pid, 0)
        except OSError:
            pass
        conn.close()
        os.close(master)


def main():
    path, cwd = sys.argv[1], sys.argv[2]
    # Finished handlers are reaped by the system.
    signal.signal(signal.SIGCHLD, signal.SIG_IGN)
    if os.path.exists(path):
        os.unlink(path)
    server = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    server.bind(path)
    os.chmod(path, 0o600)
    server.listen(8)
    while True:
        conn, _ = server.accept()
        if os.fork() == 0:
            server.close()
            signal.signal(signal.SIGCHLD, signal.SIG_DFL)
            try:
                serve_connection(conn, cwd)
            finally:
                os._exit(0)
        conn.close()


main()
