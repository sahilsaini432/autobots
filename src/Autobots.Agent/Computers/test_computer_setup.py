# Tests for computer-setup.py. Each test uses a new temporary home folder and starts the
# script as a subprocess, in the same way as the .NET code: python3 -I -c <text> <command>.
# Run: python3 test_computer_setup.py
# Run from the repo root on each system with Docker. On Windows, use Git Bash, because
# fcntl does not work there:
#   tar -cf - -C src/Autobots.Agent/Computers computer-setup.py test_computer_setup.py | docker run --rm -i -e LD_PRELOAD= --entrypoint sh <computer image> -c "mkdir /tmp/t && cd /tmp/t && tar -xf - && python3 test_computer_setup.py"
import base64
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest

SCRIPT_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "computer-setup.py")
with open(SCRIPT_PATH, encoding="utf-8") as f:
    SCRIPT_TEXT = f.read()


def read_json(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


class ComputerSetupTest(unittest.TestCase):
    def setUp(self):
        self.home = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.home, ignore_errors=True)

    def run_script(self, *args, **kwargs):
        env = dict(os.environ, HOME=self.home, **kwargs.pop("env", {}))
        return subprocess.run(
            [sys.executable, "-I", "-c", SCRIPT_TEXT] + list(args),
            env=env, capture_output=True, text=True)

    def write_spec(self, skills, servers=None, name="spec.json"):
        path = os.path.join(self.home, name)
        with open(path, "w", encoding="utf-8") as f:
            spec = {"skills": skills}
            if servers is not None:
                spec["servers"] = servers
            json.dump(spec, f)
        return path

    def write_server_spec(self, servers, skills=(), name="spec-servers.json"):
        return self.write_spec(list(skills), servers=servers, name=name)

    def config_path(self, rel):
        return os.path.join(self.home, *rel.split("/"))

    def read_config(self, rel):
        return read_json(self.config_path(rel))

    def config_mtime_ns(self, rel):
        return os.stat(self.config_path(rel)).st_mtime_ns

    def http_server(self, slug="context7", stamp="ab12"):
        return {"slug": slug, "stamp": stamp, "type": "http",
                "url": "https://mcp.example.com/mcp",
                "headers": {"Authorization": "AUTOBOTS_MCP_CONTEXT7_AUTHORIZATION"}}

    def stdio_server(self, slug="files", stamp="cd34"):
        return {"slug": slug, "stamp": stamp, "type": "stdio", "command": "npx",
                "args": ["-y", "pkg"], "env": {"API_KEY": "AUTOBOTS_MCP_FILES_API_KEY"}}

    def load_namespace(self):
        text = SCRIPT_TEXT.rstrip()
        if text.endswith("main()"):
            text = text.rsplit("main()", 1)[0]
        namespace = {}
        exec(compile(text, SCRIPT_PATH, "exec"), namespace)
        return namespace

    def write_proc(self, root, pid, cmdline):
        folder = os.path.join(root, str(pid))
        os.makedirs(folder)
        with open(os.path.join(folder, "cmdline"), "wb") as f:
            f.write(b"\x00".join(part.encode("utf-8") for part in cmdline) + b"\x00")

    def write_package(self, files, name="package.json"):
        path = os.path.join(self.home, name)
        with open(path, "w", encoding="utf-8") as f:
            json.dump(files, f)
        return path

    def write_text(self, path, text):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def skill_dir(self, slug):
        return os.path.join(self.home, ".agents", "skills", slug)

    def link_path(self, slug):
        return os.path.join(self.home, ".claude", "skills", slug)

    def manifest(self):
        path = os.path.join(self.home, ".autobots", "setup.json")
        if not os.path.exists(path):
            return None
        return read_json(path)

    def install(self, slug="pdf-report", sid="0193aaa", extra_files=()):
        files = [
            {"path": "SKILL.md", "content": "# Skill\n"},
            {"path": "notes.txt", "content": "plain"},
        ] + list(extra_files)
        package = self.write_package(files, name="package-%s.json" % slug)
        spec = self.write_spec([{"id": sid, "slug": slug, "package": package}])
        return self.run_script("apply", spec)

    def test_installs_text_base64_and_executable_files(self):
        raw = b"\x00\x01\x02binary"
        package = self.write_package([
            {"path": "SKILL.md", "content": "# Skill\n"},
            {"path": "data/bytes.bin", "content": base64.b64encode(raw).decode("ascii"),
             "encoding": "base64"},
            {"path": "run.sh", "content": "#!/bin/sh\necho hi\n"},
            {"path": "notes.txt", "content": "plain"},
        ])
        spec = self.write_spec([{"id": "0193aaa", "slug": "pdf-report", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})

        skill = self.skill_dir("pdf-report")
        with open(os.path.join(skill, "SKILL.md"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "# Skill\n")
        with open(os.path.join(skill, "data", "bytes.bin"), "rb") as f:
            self.assertEqual(f.read(), raw)
        with open(os.path.join(skill, "run.sh"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "#!/bin/sh\necho hi\n")
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(skill, "SKILL.md")).st_mode), 0o644)
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(skill, "run.sh")).st_mode), 0o755)
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}, "servers": {"claude": {}, "copilot": {}, "opencode": {}}})

        # A successful apply deletes the package and the spec files.
        self.assertFalse(os.path.exists(package))
        self.assertFalse(os.path.exists(spec))

    def test_creates_link_to_skill_folder(self):
        proc = self.install()
        self.assertEqual(proc.returncode, 0, proc.stderr)
        link = self.link_path("pdf-report")
        self.assertTrue(os.path.islink(link))
        self.assertEqual(os.readlink(link), "../../.agents/skills/pdf-report")
        self.assertTrue(os.path.isfile(os.path.join(link, "SKILL.md")))

    def test_state_lists_only_manifest_skills_with_skill_md(self):
        proc = self.run_script("state")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"skills": {}})

        self.assertEqual(self.install().returncode, 0)
        proc = self.run_script("state")
        self.assertEqual(json.loads(proc.stdout), {"skills": {"pdf-report": "0193aaa"}})

        # A manifest entry whose folder is gone does not appear in the state.
        shutil.rmtree(self.skill_dir("pdf-report"))
        proc = self.run_script("state")
        self.assertEqual(json.loads(proc.stdout), {"skills": {}})

    def test_second_apply_with_null_package_changes_nothing(self):
        self.assertEqual(self.install().returncode, 0)
        skill_md = os.path.join(self.skill_dir("pdf-report"), "SKILL.md")
        with open(skill_md, encoding="utf-8") as f:
            before = f.read()
        manifest_before = self.manifest()

        package = self.write_package([], name="empty.json")
        spec = self.write_spec([{"id": "0193aaa", "slug": "pdf-report", "package": None}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})
        with open(skill_md, encoding="utf-8") as f:
            self.assertEqual(f.read(), before)
        self.assertEqual(self.manifest(), manifest_before)
        self.assertTrue(os.path.islink(self.link_path("pdf-report")))

    def test_update_with_new_id_replaces_folder(self):
        self.assertEqual(self.install(sid="0193aaa").returncode, 0)
        old = os.path.join(self.skill_dir("pdf-report"), "SKILL.md")
        self.write_text(old, "# Old\n")

        package = self.write_package([{"path": "SKILL.md", "content": "# New\n"}],
                                     name="update.json")
        spec = self.write_spec([{"id": "0194bbb", "slug": "pdf-report", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})
        with open(old, encoding="utf-8") as f:
            self.assertEqual(f.read(), "# New\n")
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0194bbb"}, "servers": {"claude": {}, "copilot": {}, "opencode": {}}})

    def test_manifest_entry_without_folder_reinstalls_without_conflict(self):
        # A stop after the manifest save but before the rename leaves an entry
        # without a folder. The next apply installs the skill again.
        os.makedirs(os.path.join(self.home, ".autobots"))
        with open(os.path.join(self.home, ".autobots", "setup.json"), "w", encoding="utf-8") as f:
            json.dump({"skills": {"pdf-report": "0193aaa"}}, f)
        proc = self.run_script("state")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"skills": {}})

        proc = self.install()
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})
        self.assertTrue(os.path.isfile(os.path.join(self.skill_dir("pdf-report"), "SKILL.md")))
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}, "servers": {"claude": {}, "copilot": {}, "opencode": {}}})

    def test_apply_removes_temporary_folders_that_an_earlier_run_left(self):
        leftover = os.path.join(self.home, ".agents", "skills", ".demo.tmp-123")
        self.write_text(os.path.join(leftover, "x"), "stale")
        person = self.write_text(
            os.path.join(self.home, ".agents", "skills", ".mine", "MINE.txt"), "mine")
        proc = self.install(slug="demo", sid="1")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})
        self.assertFalse(os.path.exists(leftover))
        self.assertTrue(os.path.isfile(person))

    def test_removal_deletes_folder_and_link(self):
        self.assertEqual(self.install().returncode, 0)
        proc = self.run_script("apply", self.write_spec([]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": [], "serverConflicts": [], "unreadable": []})
        self.assertFalse(os.path.exists(self.skill_dir("pdf-report")))
        self.assertFalse(os.path.lexists(self.link_path("pdf-report")))
        self.assertEqual(self.manifest(), {"skills": {}, "servers": {"claude": {}, "copilot": {}, "opencode": {}}})

    def test_person_folder_with_same_slug_stays_and_is_conflict(self):
        marker = self.write_text(os.path.join(self.skill_dir("greeter"), "MINE.txt"), "mine")
        package = self.write_package([{"path": "SKILL.md", "content": "# Bot\n"}],
                                     name="conflict.json")
        spec = self.write_spec([{"id": "0195ccc", "slug": "greeter", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"], "serverConflicts": [], "unreadable": []})

        with open(marker, encoding="utf-8") as f:
            self.assertEqual(f.read(), "mine")
        self.assertFalse(os.path.exists(os.path.join(self.skill_dir("greeter"), "SKILL.md")))
        self.assertIsNone(self.manifest())

    def test_person_file_in_link_folder_stays_and_is_conflict(self):
        marker = self.write_text(self.link_path("greeter"), "mine")
        package = self.write_package([{"path": "SKILL.md", "content": "# Bot\n"}],
                                     name="link-conflict.json")
        spec = self.write_spec([{"id": "0195ccc", "slug": "greeter", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"], "serverConflicts": [], "unreadable": []})

        self.assertTrue(os.path.isfile(os.path.join(self.skill_dir("greeter"), "SKILL.md")))
        with open(marker, encoding="utf-8") as f:
            self.assertEqual(f.read(), "mine")

    def test_removal_does_not_touch_a_replaced_link(self):
        self.assertEqual(self.install().returncode, 0)
        link = self.link_path("pdf-report")
        os.unlink(link)
        os.symlink("/tmp", link)
        proc = self.run_script("apply", self.write_spec([]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertFalse(os.path.exists(self.skill_dir("pdf-report")))
        self.assertTrue(os.path.islink(link))
        self.assertEqual(os.readlink(link), "/tmp")

    def test_path_with_dotdot_is_refused(self):
        outside = os.path.join(self.home, "..", "escape.txt")
        if os.path.exists(outside):
            self.skipTest("cannot test outside writes")
        package = self.write_package([{"path": "../escape.txt", "content": "x"}],
                                     name="bad-path.json")
        spec = self.write_spec([{"id": "0196ddd", "slug": "esc", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 1)
        self.assertNotEqual(proc.stderr, "")
        self.assertFalse(os.path.exists(outside))
        self.assertFalse(os.path.exists(self.skill_dir("esc")))

    def test_invalid_slug_is_refused(self):
        for slug in ("Bad Slug", "-lead", "a" * 65):
            package = self.write_package([{"path": "SKILL.md", "content": "x"}],
                                         name="bad-slug.json")
            spec = self.write_spec([{"id": "1", "slug": slug, "package": package}])
            proc = self.run_script("apply", spec)
            self.assertEqual(proc.returncode, 1, slug)
            self.assertNotEqual(proc.stderr, "")
        self.assertFalse(os.path.exists(os.path.join(self.home, ".agents")))

    def test_broken_manifest_counts_as_empty(self):
        os.makedirs(os.path.join(self.home, ".autobots"))
        marker = self.write_text(os.path.join(self.skill_dir("greeter"), "MINE.txt"), "mine")
        with open(os.path.join(self.home, ".autobots", "setup.json"), "w") as f:
            f.write("not json {")
        proc = self.run_script("state")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"skills": {}})

        package = self.write_package([{"path": "SKILL.md", "content": "# Bot\n"}],
                                     name="broken.json")
        spec = self.write_spec([{"id": "1", "slug": "greeter", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"], "serverConflicts": [], "unreadable": []})
        with open(marker, encoding="utf-8") as f:
            self.assertEqual(f.read(), "mine")

    def test_null_package_for_unknown_skill_fails(self):
        spec = self.write_spec([{"id": "1", "slug": "greeter", "package": None}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 1)
        self.assertNotEqual(proc.stderr, "")
        self.assertFalse(os.path.exists(self.skill_dir("greeter")))

    def test_null_package_for_other_id_fails(self):
        self.assertEqual(self.install(sid="0193aaa").returncode, 0)
        spec = self.write_spec([{"id": "0199zzz", "slug": "pdf-report", "package": None}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 1)
        self.assertNotEqual(proc.stderr, "")
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}, "servers": {"claude": {}, "copilot": {}, "opencode": {}}})

    def test_servers_write_exact_entries_in_three_files(self):
        proc = self.run_script("apply", self.write_server_spec([self.http_server(), self.stdio_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout),
                         {"conflicts": [], "serverConflicts": [], "unreadable": []})
        self.assertEqual(self.read_config(".claude.json"), {"mcpServers": {
            "context7": {"type": "http", "url": "https://mcp.example.com/mcp",
                         "headers": {"Authorization": "${AUTOBOTS_MCP_CONTEXT7_AUTHORIZATION:-}"}},
            "files": {"type": "stdio", "command": "npx", "args": ["-y", "pkg"],
                      "env": {"API_KEY": "${AUTOBOTS_MCP_FILES_API_KEY:-}"}}}})
        self.assertEqual(self.read_config(".copilot/mcp-config.json"), {"mcpServers": {
            "context7": {"type": "http", "url": "https://mcp.example.com/mcp",
                         "headers": {"Authorization": "${AUTOBOTS_MCP_CONTEXT7_AUTHORIZATION}"},
                         "tools": ["*"]},
            "files": {"type": "local", "command": "npx", "args": ["-y", "pkg"],
                      "env": {"API_KEY": "${AUTOBOTS_MCP_FILES_API_KEY}"}, "tools": ["*"]}}})
        self.assertEqual(self.read_config(".config/opencode/opencode.json"),
                         {"mcp": {"servers": {
                             "context7": {"type": "remote", "url": "https://mcp.example.com/mcp",
                                          "headers": {"Authorization": "{env:AUTOBOTS_MCP_CONTEXT7_AUTHORIZATION}"}},
                             "files": {"type": "local", "command": ["npx", "-y", "pkg"],
                                       "environment": {"API_KEY": "{env:AUTOBOTS_MCP_FILES_API_KEY}"}}}}})
        self.assertEqual(self.manifest()["servers"], {
            "claude": {"context7": "ab12", "files": "cd34"},
            "copilot": {"context7": "ab12", "files": "cd34"},
            "opencode": {"context7": "ab12", "files": "cd34"}})
        self.assertEqual(stat.S_IMODE(os.stat(self.config_path(".claude.json")).st_mode), 0o600)
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(self.home, ".copilot")).st_mode), 0o700)
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(self.home, ".config", "opencode")).st_mode), 0o700)

    def test_servers_keep_person_keys_entries_and_omit_empty_maps(self):
        self.write_text(self.config_path(".claude.json"),
                        json.dumps({"other": 1, "mcpServers": {"mine": {"type": "http", "url": "https://mine.example"}}, "z": 2}))
        plain_http = {"slug": "plain", "stamp": "e1", "type": "http", "url": "https://plain.example"}
        plain_stdio = {"slug": "plain2", "stamp": "e2", "type": "stdio", "command": "run"}
        proc = self.run_script("apply", self.write_server_spec([plain_http, plain_stdio]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        config = self.read_config(".claude.json")
        self.assertEqual(list(config), ["other", "mcpServers", "z"])
        self.assertEqual(config["mcpServers"]["mine"], {"type": "http", "url": "https://mine.example"})
        self.assertEqual(config["mcpServers"]["plain"], {"type": "http", "url": "https://plain.example"})
        self.assertEqual(config["mcpServers"]["plain2"],
                         {"type": "stdio", "command": "run", "args": []})
        self.assertEqual(self.read_config(".config/opencode/opencode.json")["mcp"]["servers"]["plain2"],
                         {"type": "local", "command": ["run"]})

    def test_second_server_apply_changes_no_file(self):
        self.assertEqual(self.run_script(
            "apply", self.write_server_spec([self.http_server(), self.stdio_server()])).returncode, 0)
        paths = [".claude.json", ".copilot/mcp-config.json", ".config/opencode/opencode.json"]
        before = {rel: self.config_mtime_ns(rel) for rel in paths}
        proc = self.run_script("apply", self.write_server_spec([self.http_server(), self.stdio_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout),
                         {"conflicts": [], "serverConflicts": [], "unreadable": []})
        self.assertEqual({rel: self.config_mtime_ns(rel) for rel in paths}, before)

    def test_changed_stamp_updates_manifest(self):
        self.assertEqual(self.run_script(
            "apply", self.write_server_spec([self.http_server(stamp="ab12")])).returncode, 0)
        proc = self.run_script("apply", self.write_server_spec([self.http_server(stamp="ff99")]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.manifest()["servers"]["claude"], {"context7": "ff99"})
        self.assertEqual(self.manifest()["servers"]["opencode"], {"context7": "ff99"})

    def test_removed_server_leaves_only_person_entries(self):
        self.write_text(self.config_path(".claude.json"),
                        json.dumps({"mcpServers": {"mine": {"type": "http", "url": "https://mine.example"}}}))
        self.assertEqual(self.run_script(
            "apply", self.write_server_spec([self.http_server()])).returncode, 0)
        proc = self.run_script("apply", self.write_server_spec([]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.read_config(".claude.json"),
                         {"mcpServers": {"mine": {"type": "http", "url": "https://mine.example"}}})
        self.assertEqual(self.read_config(".copilot/mcp-config.json"), {"mcpServers": {}})
        self.assertEqual(self.read_config(".config/opencode/opencode.json"),
                         {"mcp": {"servers": {}}})
        self.assertEqual(self.manifest()["servers"],
                         {"claude": {}, "copilot": {}, "opencode": {}})

    def test_server_conflict_in_one_file_and_other_files_written(self):
        self.write_text(self.config_path(".claude.json"),
                        json.dumps({"mcpServers": {"context7": {"type": "http", "url": "https://mine.example"}}}))
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout),
                         {"conflicts": [], "serverConflicts": ["context7"], "unreadable": []})
        self.assertEqual(self.read_config(".claude.json")["mcpServers"]["context7"],
                         {"type": "http", "url": "https://mine.example"})
        self.assertIn("context7", self.read_config(".copilot/mcp-config.json")["mcpServers"])
        self.assertIn("context7", self.read_config(".config/opencode/opencode.json")["mcp"]["servers"])
        self.assertEqual(self.manifest()["servers"]["claude"], {})
        self.assertEqual(self.manifest()["servers"]["copilot"], {"context7": "ab12"})

    def test_invalid_json_server_file_stays_and_is_reported(self):
        path = self.config_path(".claude.json")
        self.write_text(path, "not json {")
        with open(path, "rb") as f:
            before = f.read()
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout),
                         {"conflicts": [], "serverConflicts": [], "unreadable": ["~/.claude.json"]})
        with open(path, "rb") as f:
            self.assertEqual(f.read(), before)
        self.assertIn("context7", self.read_config(".copilot/mcp-config.json")["mcpServers"])

    def test_wrong_type_server_map_is_unreadable(self):
        path = self.config_path(".copilot/mcp-config.json")
        self.write_text(path, json.dumps({"mcpServers": ["nope"]}))
        with open(path, "rb") as f:
            before = f.read()
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout)["unreadable"], ["~/.copilot/mcp-config.json"])
        with open(path, "rb") as f:
            self.assertEqual(f.read(), before)
        self.assertIn("context7", self.read_config(".claude.json")["mcpServers"])

    def test_opencode_old_form_uses_mcp_as_map(self):
        self.write_text(self.config_path(".config/opencode/opencode.json"),
                        json.dumps({"other": 1, "mcp": {"mine": {"type": "remote", "url": "https://mine.example"}}}))
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        config = self.read_config(".config/opencode/opencode.json")
        self.assertEqual(list(config), ["other", "mcp"])
        self.assertNotIn("servers", config["mcp"])
        self.assertEqual(config["mcp"]["mine"], {"type": "remote", "url": "https://mine.example"})
        self.assertEqual(config["mcp"]["context7"]["type"], "remote")

    def test_server_file_mode_and_symlink_stay(self):
        path = self.config_path(".claude.json")
        self.write_text(path, json.dumps({"mcpServers": {}}))
        os.chmod(path, 0o640)
        self.assertEqual(self.run_script(
            "apply", self.write_server_spec([self.http_server()])).returncode, 0)
        self.assertEqual(stat.S_IMODE(os.stat(path).st_mode), 0o640)
        target = os.path.join(self.home, "real-claude.json")
        self.write_text(target, json.dumps({"mcpServers": {}}))
        os.chmod(target, 0o640)
        os.unlink(path)
        os.symlink(target, path)
        self.assertEqual(self.run_script(
            "apply", self.write_server_spec([self.stdio_server()])).returncode, 0)
        self.assertTrue(os.path.islink(path))
        self.assertEqual(os.readlink(path), target)
        self.assertIn("files", self.read_config(".claude.json")["mcpServers"])
        self.assertEqual(stat.S_IMODE(os.stat(target).st_mode), 0o640)

    def test_old_manifest_with_only_skills_works_for_servers(self):
        os.makedirs(os.path.join(self.home, ".autobots"))
        with open(os.path.join(self.home, ".autobots", "setup.json"), "w", encoding="utf-8") as f:
            json.dump({"skills": {}}, f)
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertIn("context7", self.read_config(".claude.json")["mcpServers"])
        self.assertEqual(self.manifest()["servers"]["claude"], {"context7": "ab12"})

    def test_bad_variable_name_fails_and_changes_nothing(self):
        bad = self.http_server()
        bad["headers"] = {"Authorization": "not-a-var-name"}
        package = self.write_package([{"path": "SKILL.md", "content": "# Skill\n"}], name="bad-var.json")
        spec = self.write_spec([{"id": "1", "slug": "demo", "package": package}], servers=[bad])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 1)
        self.assertNotEqual(proc.stderr, "")
        self.assertFalse(os.path.exists(self.config_path(".claude.json")))
        self.assertFalse(os.path.exists(self.skill_dir("demo")))
        self.assertIsNone(self.manifest())
        self.assertTrue(os.path.exists(package))

    def test_opencode_service_decision_with_temp_proc(self):
        namespace = self.load_namespace()
        should_stop = namespace["should_stop_opencode_service"]
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, ignore_errors=True)
        self.assertFalse(should_stop(root))
        self.assertFalse(should_stop(os.path.join(root, "missing")))
        self.write_proc(root, 101, ["/usr/bin/opencode", "serve", "--service"])
        self.assertTrue(should_stop(root))
        self.write_proc(root, 102, ["python3", "-c", "pass"])
        self.assertTrue(should_stop(root))
        self.write_proc(root, 103, ["opencode", "chat"])
        self.assertFalse(should_stop(root))
        other = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, other, ignore_errors=True)
        self.write_proc(other, 201, ["opencode", "chat"])
        self.assertFalse(should_stop(other))
        self.write_proc(other, 202, ["opencode2", "serve", "--service"])
        self.assertFalse(should_stop(other))

    def test_apply_stops_lone_opencode_service(self):
        bin_dir = os.path.join(self.home, "bin")
        os.makedirs(bin_dir)
        log = os.path.join(self.home, "opencode.log")
        fake = self.write_text(os.path.join(bin_dir, "opencode"),
                               "#!/bin/sh\necho \"$@\" >> " + log + "\n")
        os.chmod(fake, 0o755)
        proc_root = os.path.join(self.home, "proc")
        self.write_proc(proc_root, 101, ["opencode", "serve", "--service"])
        env = {"PATH": bin_dir + os.pathsep + os.environ.get("PATH", ""),
               "AUTOBOTS_PROC_ROOT": proc_root}
        proc = self.run_script("apply", self.write_server_spec([self.http_server()]), env=env)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        with open(log, encoding="utf-8") as f:
            self.assertEqual(f.read(), "service stop\n")


if __name__ == "__main__":
    unittest.main()
