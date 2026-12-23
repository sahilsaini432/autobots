# Installs skills and MCP servers in the home folder of a Linux computer, so that
# Claude Code, the GitHub Copilot CLI and OpenCode all find them. A skill lives in
# ~/.agents/skills/<slug> with a SKILL.md file. Every folder in LINK_FOLDERS gets a
# relative symbolic link to that folder. The script writes MCP servers into
# .claude.json, .copilot/mcp-config.json and .config/opencode/opencode.json. The
# manifest ~/.autobots/setup.json lists the skills and servers this script wrote.
# The script changes and removes only manifest items. A folder, a link or an entry
# that it did not make belongs to a person or to the bot: the script reports it as
# a conflict and keeps it.
#
# Usage: python3 -I -c <text of this file> <command> [args]
#
#   state
#       Prints one JSON object: {"skills": {"<slug>": "<id>"}}.
#   apply <spec path>
#       Reads a JSON file {"skills": [{"id": "...", "slug": "...", "package": "..."}],
#       "servers": [{"slug": "...", "stamp": "...", "type": "http" | "stdio", ...}]}.
#       The package is the path of a JSON array of files, or null when the skill stays.
#       The "servers" list is optional. Prints
#       {"conflicts": [...], "serverConflicts": [...], "unreadable": [...]} and
#       exits with 0.
import base64
import fcntl
import json
import os
import re
import shutil
import stat
import subprocess
import sys

LINK_FOLDERS = (".claude/skills",)
SKILLS_DIR = ".agents/skills"
MANIFEST_PATH = ".autobots/setup.json"
LOCK_PATH = ".autobots/setup.lock"
SLUG_RE = re.compile(r"[a-z0-9]+(-[a-z0-9]+)*")
MAX_SLUG_LEN = 64
VAR_RE = re.compile(r"[A-Z_][A-Z0-9_]*")


def fail(message):
    print(message, file=sys.stderr)
    sys.exit(1)


def home_dir():
    home = os.environ.get("HOME")
    if not home:
        fail("HOME is not set")
    return home


def check_slug(slug):
    if not isinstance(slug, str) or not 0 < len(slug) <= MAX_SLUG_LEN or not SLUG_RE.fullmatch(slug):
        fail("invalid slug: %r" % (slug,))
    return slug


def check_path(path):
    if not isinstance(path, str) or not path or "\x00" in path or os.path.isabs(path):
        fail("invalid file path: %r" % (path,))
    for part in path.split("/"):
        if not part or part == "..":
            fail("invalid file path: %r" % (path,))
    return path


def check_var_name(value):
    if not isinstance(value, str) or not VAR_RE.fullmatch(value):
        fail("invalid environment variable name: %r" % (value,))
    return value


def check_name_map(value, field):
    if value is None:
        return {}
    if not isinstance(value, dict):
        fail("bad server %s" % field)
    for name, var in value.items():
        if not isinstance(name, str) or not name:
            fail("bad server %s name: %r" % (field, name))
        check_var_name(var)
    return dict(value)


def validate_server(entry):
    if not isinstance(entry, dict):
        fail("bad server entry")
    slug = check_slug(entry.get("slug"))
    stamp = entry.get("stamp")
    if not isinstance(stamp, str) or not stamp:
        fail("bad server stamp: %r" % (stamp,))
    kind = entry.get("type")
    if kind == "http":
        url = entry.get("url")
        if not isinstance(url, str) or not url:
            fail("bad server url: %r" % (url,))
        return {"slug": slug, "stamp": stamp, "type": "http", "url": url,
                "headers": check_name_map(entry.get("headers"), "headers")}
    if kind == "stdio":
        command = entry.get("command")
        if not isinstance(command, str) or not command:
            fail("bad server command: %r" % (command,))
        args = entry.get("args", [])
        if not isinstance(args, list) or any(not isinstance(a, str) for a in args):
            fail("bad server args: %r" % (args,))
        return {"slug": slug, "stamp": stamp, "type": "stdio", "command": command,
                "args": list(args), "env": check_name_map(entry.get("env"), "env")}
    fail("bad server type: %r" % (kind,))


def find_key_map(data, key):
    if not isinstance(data, dict):
        return None
    if key not in data:
        data[key] = {}
    if not isinstance(data[key], dict):
        return None
    return data[key]


def find_claude_map(data):
    return find_key_map(data, "mcpServers")


def find_copilot_map(data):
    return find_key_map(data, "mcpServers")


def find_opencode_map(data):
    if not isinstance(data, dict):
        return None
    if "mcp" not in data:
        data["mcp"] = {"servers": {}}
        return data["mcp"]["servers"]
    mcp = data["mcp"]
    if not isinstance(mcp, dict):
        return None
    if "servers" in mcp:
        if not isinstance(mcp["servers"], dict):
            return None
        return mcp["servers"]
    if mcp:
        # Old form: the servers sit directly in "mcp". Keep that form.
        return mcp
    mcp["servers"] = {}
    return mcp["servers"]


def make_claude_entry(server):
    if server["type"] == "http":
        entry = {"type": "http", "url": server["url"]}
        if server["headers"]:
            entry["headers"] = {name: "${%s:-}" % value for name, value in server["headers"].items()}
        return entry
    entry = {"type": "stdio", "command": server["command"], "args": list(server["args"])}
    if server["env"]:
        entry["env"] = {name: "${%s:-}" % value for name, value in server["env"].items()}
    return entry


def make_copilot_entry(server):
    if server["type"] == "http":
        entry = {"type": "http", "url": server["url"]}
        if server["headers"]:
            entry["headers"] = {name: "${%s}" % value for name, value in server["headers"].items()}
        entry["tools"] = ["*"]
        return entry
    entry = {"type": "local", "command": server["command"], "args": list(server["args"])}
    if server["env"]:
        entry["env"] = {name: "${%s}" % value for name, value in server["env"].items()}
    entry["tools"] = ["*"]
    return entry


def make_opencode_entry(server):
    if server["type"] == "http":
        entry = {"type": "remote", "url": server["url"]}
        if server["headers"]:
            entry["headers"] = {name: "{env:%s}" % value for name, value in server["headers"].items()}
        return entry
    entry = {"type": "local", "command": [server["command"]] + list(server["args"])}
    if server["env"]:
        entry["environment"] = {name: "{env:%s}" % value for name, value in server["env"].items()}
    return entry


# One row per CLI: id, path below the home folder, map finder, entry maker.
CLI_ROWS = (
    ("claude", ".claude.json", find_claude_map, make_claude_entry),
    ("copilot", ".copilot/mcp-config.json", find_copilot_map, make_copilot_entry),
    ("opencode", ".config/opencode/opencode.json", find_opencode_map, make_opencode_entry),
)


def empty_servers_manifest():
    return {cli_id: {} for cli_id, _path, _find, _make in CLI_ROWS}


def parse_servers_manifest(value):
    result = empty_servers_manifest()
    if not isinstance(value, dict):
        return result
    for cli_id in result:
        part = value.get(cli_id)
        if isinstance(part, dict) and all(isinstance(v, str) for v in part.values()):
            result[cli_id] = dict(part)
    return result


def read_manifest(home):
    # A manifest that is broken or has another shape counts as empty, so nothing of a person
    # is lost and existing folders become conflicts. A bad servers value counts as empty.
    try:
        with open(os.path.join(home, MANIFEST_PATH), encoding="utf-8") as f:
            data = json.load(f)
    except (OSError, ValueError):
        return {"skills": {}, "servers": empty_servers_manifest()}
    if not isinstance(data, dict):
        return {"skills": {}, "servers": empty_servers_manifest()}
    skills = data.get("skills")
    if not isinstance(skills, dict) or any(not isinstance(v, str) for v in skills.values()):
        skills = {}
    return {"skills": dict(skills), "servers": parse_servers_manifest(data.get("servers"))}


def save_manifest(home, skills, servers):
    path = os.path.join(home, MANIFEST_PATH)
    parent = os.path.dirname(path)
    if parent:
        os.makedirs(parent, exist_ok=True)
    tmp = "%s.tmp-%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump({"skills": skills, "servers": servers}, f)
    os.replace(tmp, path)


def take_lock(home):
    os.makedirs(os.path.join(home, ".autobots"), exist_ok=True)
    fd = os.open(os.path.join(home, LOCK_PATH), os.O_CREAT | os.O_RDWR, 0o644)
    fcntl.flock(fd, fcntl.LOCK_EX)


def remove(path):
    # Removes a file, a real folder or a symbolic link. Never follows a link.
    if os.path.islink(path):
        os.unlink(path)
    elif os.path.isdir(path):
        shutil.rmtree(path)
    elif os.path.exists(path):
        os.unlink(path)


def write_file(path, data):
    parent = os.path.dirname(path)
    if parent:
        os.makedirs(parent, exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)
    os.chmod(path, 0o755 if data.startswith(b"#!") else 0o644)


def read_package(path):
    with open(path, encoding="utf-8") as f:
        entries = json.load(f)
    if not isinstance(entries, list):
        fail("bad package: %s" % path)
    files = []
    for entry in entries:
        if not isinstance(entry, dict) or not isinstance(entry.get("path"), str):
            fail("bad package entry in %s" % path)
        check_path(entry["path"])
        content = entry.get("content")
        if not isinstance(content, str):
            fail("bad package entry in %s" % path)
        if entry.get("encoding") == "base64":
            data = base64.b64decode(content)
        else:
            data = content.encode("utf-8")
        files.append((entry["path"], data))
    return files


def ensure_link(home, slug):
    # Makes the link of a managed skill. Keeps a link with the correct target. Reports a
    # conflict for any other file, folder or link. The skill in .agents/skills stays.
    final = os.path.join(home, SKILLS_DIR, slug)
    conflicts = []
    for folder in LINK_FOLDERS:
        link = os.path.join(home, folder, slug)
        target = os.path.relpath(final, os.path.dirname(link))
        if not os.path.lexists(link):
            os.makedirs(os.path.dirname(link), exist_ok=True)
            os.symlink(target, link)
        elif not (os.path.islink(link) and os.readlink(link) == target):
            conflicts.append(slug)
    return conflicts


def write_config(path, data):
    target = os.path.realpath(path) if os.path.islink(path) else path
    parent = os.path.dirname(target)
    if parent and not os.path.isdir(parent):
        os.makedirs(parent, mode=0o700, exist_ok=True)
    mode = 0o600
    try:
        mode = stat.S_IMODE(os.stat(target).st_mode)
    except OSError:
        pass
    tmp = "%s.tmp-%d" % (target, os.getpid())
    with open(tmp, "wb") as f:
        f.write((json.dumps(data, indent=2, ensure_ascii=False) + "\n").encode("utf-8"))
    os.chmod(tmp, mode)
    os.replace(tmp, target)


def apply_servers(home, wanted, skills, servers):
    server_conflicts = []
    unreadable = []
    opencode_changed = False
    wanted_by_slug = {}
    for server in wanted:
        wanted_by_slug[server["slug"]] = server
    for cli_id, rel_path, find_map, make_entry in CLI_ROWS:
        path = os.path.join(home, *rel_path.split("/"))
        manifest_for_cli = servers.get(cli_id, {})
        servers[cli_id] = manifest_for_cli
        if os.path.lexists(path):
            try:
                with open(path, encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, ValueError):
                unreadable.append("~/" + rel_path)
                continue
            if not isinstance(data, dict):
                unreadable.append("~/" + rel_path)
                continue
            server_map = find_map(data)
            if server_map is None:
                unreadable.append("~/" + rel_path)
                continue
        else:
            data = {}
            server_map = find_map(data)
        manifest_updates = []
        map_updates = []
        for slug, server in wanted_by_slug.items():
            desired = make_entry(server)
            in_map = slug in server_map
            in_manifest = slug in manifest_for_cli
            if in_map and not in_manifest:
                server_conflicts.append(slug)
            elif not in_manifest:
                manifest_updates.append(slug)
                map_updates.append((slug, desired))
                if cli_id == "opencode":
                    opencode_changed = True
            elif manifest_for_cli[slug] != server["stamp"]:
                manifest_updates.append(slug)
                if cli_id == "opencode":
                    opencode_changed = True
                if server_map.get(slug) != desired:
                    map_updates.append((slug, desired))
            elif server_map.get(slug) != desired:
                map_updates.append((slug, desired))
                if cli_id == "opencode":
                    opencode_changed = True
        removals = [slug for slug in manifest_for_cli if slug not in wanted_by_slug]
        if removals and cli_id == "opencode":
            opencode_changed = True
        if manifest_updates:
            for slug in manifest_updates:
                manifest_for_cli[slug] = wanted_by_slug[slug]["stamp"]
            save_manifest(home, skills, servers)
        map_changed = False
        for slug, desired in map_updates:
            if server_map.get(slug) != desired:
                server_map[slug] = desired
                map_changed = True
        for slug in removals:
            if slug in server_map:
                del server_map[slug]
                map_changed = True
        if map_changed:
            write_config(path, data)
        if removals:
            for slug in removals:
                manifest_for_cli.pop(slug, None)
            save_manifest(home, skills, servers)
    return server_conflicts, unreadable, opencode_changed


def should_stop_opencode_service(proc_root):
    try:
        names = os.listdir(proc_root)
    except OSError:
        return False
    count = 0
    service = False
    for name in names:
        if not name.isdigit():
            continue
        try:
            with open(os.path.join(proc_root, name, "cmdline"), "rb") as f:
                raw = f.read()
        except OSError:
            continue
        parts = [part.decode("utf-8", "replace") for part in raw.split(b"\x00") if part]
        if not parts or os.path.basename(parts[0]) != "opencode":
            continue
        count += 1
        if parts[1:] == ["serve", "--service"]:
            service = True
    return count == 1 and service


def stop_opencode_service(proc_root="/proc"):
    # Stops the OpenCode service only when one service process runs alone.
    # Ignores all failures.
    try:
        if should_stop_opencode_service(proc_root):
            subprocess.run(["opencode", "service", "stop"], timeout=10,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    except Exception:
        pass


def cmd_state(home):
    skills = {}
    for slug, sid in read_manifest(home)["skills"].items():
        if os.path.isfile(os.path.join(home, SKILLS_DIR, slug, "SKILL.md")):
            skills[slug] = sid
    print(json.dumps({"skills": skills}))


def cmd_apply(home, spec_path):
    try:
        with open(spec_path, encoding="utf-8") as f:
            spec = json.load(f)
    except (OSError, ValueError):
        fail("cannot read spec: %s" % spec_path)
    if not isinstance(spec, dict) or not isinstance(spec.get("skills"), list):
        fail("bad spec")
    raw_servers = spec.get("servers", [])
    if not isinstance(raw_servers, list):
        fail("bad spec")
    # Check every server before the script changes anything.
    wanted_servers = [validate_server(entry) for entry in raw_servers]

    take_lock(home)
    # Delete temporary folders that an earlier run left behind.
    skills_root = os.path.join(home, SKILLS_DIR)
    if os.path.isdir(skills_root):
        for name in os.listdir(skills_root):
            match = re.fullmatch(r"\.(.+)\.tmp-[0-9]+", name)
            if match and SLUG_RE.fullmatch(match.group(1)):
                remove(os.path.join(skills_root, name))
    manifest = read_manifest(home)
    skills = manifest["skills"]
    servers = manifest["servers"]
    conflicts = []
    wanted = set()
    packages = []
    managed = []

    for entry in spec["skills"]:
        if not isinstance(entry, dict):
            fail("bad spec entry")
        slug = check_slug(entry.get("slug"))
        wanted.add(slug)
        final = os.path.join(home, SKILLS_DIR, slug)
        package = entry.get("package")
        if package is None:
            # The caller says the computer has this skill already. Keep it, or ask for a
            # resend.
            if skills.get(slug) != entry.get("id"):
                fail("skill %s is not installed with this id" % slug)
            managed.append(slug)
            continue

        packages.append(package)
        files = read_package(package)
        # Write into a temporary folder first, so a half-written skill is never visible.
        tmp = os.path.join(home, SKILLS_DIR, ".%s.tmp-%d" % (slug, os.getpid()))
        if os.path.lexists(tmp):
            remove(tmp)
        os.makedirs(tmp)
        for rel, data in files:
            write_file(os.path.join(tmp, rel), data)
        if os.path.lexists(final):
            if slug not in skills:
                # The folder is not in the manifest, so it is not ours. Keep it.
                remove(tmp)
                conflicts.append(slug)
                continue
            remove(final)
        # Save the manifest before the rename. A stop between these two steps leaves
        # no folder, and the caller sends the skill again.
        skills[slug] = entry.get("id")
        save_manifest(home, skills, servers)
        os.rename(tmp, final)
        managed.append(slug)

    for slug in managed:
        conflicts.extend(ensure_link(home, slug))

    # Remove what the manifest lists but the spec does not want.
    for slug in list(skills):
        if slug in wanted:
            continue
        final = os.path.join(home, SKILLS_DIR, slug)
        real = os.path.realpath(final)
        remove(final)
        for folder in LINK_FOLDERS:
            link = os.path.join(home, folder, slug)
            if os.path.islink(link) and os.path.realpath(link) == real:
                os.unlink(link)
        del skills[slug]
        save_manifest(home, skills, servers)

    server_conflicts, unreadable, opencode_changed = apply_servers(
        home, wanted_servers, skills, servers)
    if opencode_changed:
        stop_opencode_service(os.environ.get("AUTOBOTS_PROC_ROOT") or "/proc")

    print(json.dumps({"conflicts": sorted(set(conflicts)),
                      "serverConflicts": sorted(set(server_conflicts)),
                      "unreadable": sorted(set(unreadable))}))
    for path in packages + [spec_path]:
        try:
            os.unlink(path)
        except OSError:
            pass


def main():
    if len(sys.argv) < 2:
        fail("usage: state | apply <spec path>")
    command = sys.argv[1]
    home = home_dir()
    if command == "state":
        cmd_state(home)
    elif command == "apply":
        if len(sys.argv) != 3:
            fail("apply needs a spec path")
        cmd_apply(home, sys.argv[2])
    else:
        fail("unknown command: %s" % command)


main()
