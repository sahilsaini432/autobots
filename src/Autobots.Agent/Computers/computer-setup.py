# Installs skills in the home folder of a Linux computer, so that Claude Code, the GitHub
# Copilot CLI and OpenCode all find them. A skill lives in ~/.agents/skills/<slug> with a
# SKILL.md file. Every folder in LINK_FOLDERS gets a relative symbolic link to that folder.
# The manifest ~/.autobots/setup.json lists the skills this script wrote. The script changes
# and removes only manifest items. A folder or a link that it did not make belongs to a
# person or to the bot: the script reports it as a conflict and keeps it.
#
# Usage: python3 -I -c <text of this file> <command> [args]
#
#   state
#       Prints one JSON object: {"skills": {"<slug>": "<id>"}}.
#   apply <spec path>
#       Reads a JSON file {"skills": [{"id": "...", "slug": "...", "package": "..."}]}.
#       The package is the path of a JSON array of files, or null when the skill stays.
#       Prints {"conflicts": ["<slug>", ...]} and exits with 0.
import base64
import fcntl
import json
import os
import re
import shutil
import sys

LINK_FOLDERS = (".claude/skills",)
SKILLS_DIR = ".agents/skills"
MANIFEST_PATH = ".autobots/setup.json"
LOCK_PATH = ".autobots/setup.lock"
SLUG_RE = re.compile(r"[a-z0-9]+(-[a-z0-9]+)*")
MAX_SLUG_LEN = 64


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


def read_manifest(home):
    # A manifest that is broken or has another shape counts as empty, so nothing of a person
    # is lost and existing folders become conflicts.
    try:
        with open(os.path.join(home, MANIFEST_PATH), encoding="utf-8") as f:
            data = json.load(f)
    except (OSError, ValueError):
        return {"skills": {}}
    skills = data.get("skills") if isinstance(data, dict) else None
    if not isinstance(skills, dict) or any(not isinstance(v, str) for v in skills.values()):
        return {"skills": {}}
    return {"skills": skills}


def save_manifest(home, skills):
    path = os.path.join(home, MANIFEST_PATH)
    tmp = "%s.tmp-%d" % (path, os.getpid())
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump({"skills": skills}, f)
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

    take_lock(home)
    # Delete temporary folders that an earlier run left behind.
    skills_root = os.path.join(home, SKILLS_DIR)
    if os.path.isdir(skills_root):
        for name in os.listdir(skills_root):
            match = re.fullmatch(r"\.(.+)\.tmp-[0-9]+", name)
            if match and SLUG_RE.fullmatch(match.group(1)):
                remove(os.path.join(skills_root, name))
    skills = read_manifest(home)["skills"]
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
        save_manifest(home, skills)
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
        save_manifest(home, skills)

    print(json.dumps({"conflicts": sorted(set(conflicts))}))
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