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

    def run_script(self, *args):
        env = dict(os.environ, HOME=self.home)
        return subprocess.run(
            [sys.executable, "-I", "-c", SCRIPT_TEXT] + list(args),
            env=env, capture_output=True, text=True)

    def write_spec(self, skills, name="spec.json"):
        path = os.path.join(self.home, name)
        with open(path, "w", encoding="utf-8") as f:
            json.dump({"skills": skills}, f)
        return path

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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})

        skill = self.skill_dir("pdf-report")
        with open(os.path.join(skill, "SKILL.md"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "# Skill\n")
        with open(os.path.join(skill, "data", "bytes.bin"), "rb") as f:
            self.assertEqual(f.read(), raw)
        with open(os.path.join(skill, "run.sh"), encoding="utf-8") as f:
            self.assertEqual(f.read(), "#!/bin/sh\necho hi\n")
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(skill, "SKILL.md")).st_mode), 0o644)
        self.assertEqual(stat.S_IMODE(os.stat(os.path.join(skill, "run.sh")).st_mode), 0o755)
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}})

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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})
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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})
        with open(old, encoding="utf-8") as f:
            self.assertEqual(f.read(), "# New\n")
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0194bbb"}})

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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})
        self.assertTrue(os.path.isfile(os.path.join(self.skill_dir("pdf-report"), "SKILL.md")))
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}})

    def test_apply_removes_temporary_folders_that_an_earlier_run_left(self):
        leftover = os.path.join(self.home, ".agents", "skills", ".demo.tmp-123")
        self.write_text(os.path.join(leftover, "x"), "stale")
        person = self.write_text(
            os.path.join(self.home, ".agents", "skills", ".mine", "MINE.txt"), "mine")
        proc = self.install(slug="demo", sid="1")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})
        self.assertFalse(os.path.exists(leftover))
        self.assertTrue(os.path.isfile(person))

    def test_removal_deletes_folder_and_link(self):
        self.assertEqual(self.install().returncode, 0)
        proc = self.run_script("apply", self.write_spec([]))
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": []})
        self.assertFalse(os.path.exists(self.skill_dir("pdf-report")))
        self.assertFalse(os.path.lexists(self.link_path("pdf-report")))
        self.assertEqual(self.manifest(), {"skills": {}})

    def test_person_folder_with_same_slug_stays_and_is_conflict(self):
        marker = self.write_text(os.path.join(self.skill_dir("greeter"), "MINE.txt"), "mine")
        package = self.write_package([{"path": "SKILL.md", "content": "# Bot\n"}],
                                     name="conflict.json")
        spec = self.write_spec([{"id": "0195ccc", "slug": "greeter", "package": package}])
        proc = self.run_script("apply", spec)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"]})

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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"]})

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
        self.assertEqual(json.loads(proc.stdout), {"conflicts": ["greeter"]})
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
        self.assertEqual(self.manifest(), {"skills": {"pdf-report": "0193aaa"}})


if __name__ == "__main__":
    unittest.main()