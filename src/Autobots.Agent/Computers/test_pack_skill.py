# Tests for pack-skill.py. Each test uses a new temporary folder and starts the
# script as a subprocess, in the same way as the .NET code: python3 -I -c <text>.
# Run: python3 test_pack_skill.py
# Run from the repo root on each system with Docker. On Windows, use Git Bash:
#   tar -cf - -C src/Autobots.Agent/Computers pack-skill.py test_pack_skill.py | docker run --rm -i -e LD_PRELOAD= --entrypoint sh <computer image> -c "mkdir /tmp/t && cd /tmp/t && tar -xf - && python3 test_pack_skill.py"
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

SCRIPT_PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "pack-skill.py")
with open(SCRIPT_PATH, encoding="utf-8") as f:
    SCRIPT_TEXT = f.read()


class PackSkillTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.root = os.path.join(self.tmp, "skill")
        os.makedirs(self.root)
        self.out = os.path.join(self.tmp, "skill.zip")

    def run_script(self, root, out, max_file=100, max_total=1000):
        return subprocess.run(
            [sys.executable, "-I", "-c", SCRIPT_TEXT, root, out, str(max_file), str(max_total)],
            capture_output=True, text=True)

    def write_text(self, path, text):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def zip_entries(self, path):
        with zipfile.ZipFile(path) as z:
            return {name: z.read(name).decode("utf-8") for name in z.namelist()}

    def test_folder_with_a_subfolder(self):
        self.write_text(os.path.join(self.root, "SKILL.md"), "Skill.")
        self.write_text(os.path.join(self.root, "top.txt"), "Top.")
        self.write_text(os.path.join(self.root, "sub", "notes.txt"), "Notes.")
        proc = self.run_script(self.root, self.out)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.zip_entries(self.out), {
            "SKILL.md": "Skill.",
            "sub/notes.txt": "Notes.",
            "top.txt": "Top.",
        })

    def test_missing_parent_of_the_zip_is_made(self):
        self.write_text(os.path.join(self.root, "SKILL.md"), "Skill.")
        out = os.path.join(self.tmp, "missing", "deep", "skill.zip")
        proc = self.run_script(self.root, out)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.zip_entries(out), {"SKILL.md": "Skill."})

    def test_links_are_left_out(self):
        self.write_text(os.path.join(self.root, "SKILL.md"), "Skill.")
        self.write_text(os.path.join(self.root, "sub", "notes.txt"), "Notes.")
        os.symlink(os.path.join(self.root, "SKILL.md"), os.path.join(self.root, "link.txt"))
        os.symlink(os.path.join(self.root, "sub"), os.path.join(self.root, "linkdir"))
        proc = self.run_script(self.root, self.out)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.zip_entries(self.out), {
            "SKILL.md": "Skill.",
            "sub/notes.txt": "Notes.",
        })

    def test_git_and_other_skip_folders_are_left_out(self):
        self.write_text(os.path.join(self.root, "SKILL.md"), "Skill.")
        self.write_text(os.path.join(self.root, "keep.txt"), "Keep.")
        self.write_text(os.path.join(self.root, ".git", "config"), "git.")
        self.write_text(os.path.join(self.root, "sub", ".git", "config"), "git.")
        self.write_text(os.path.join(self.root, "node_modules", "pkg", "index.js"), "js.")
        self.write_text(os.path.join(self.root, "__pycache__", "x.pyc"), "pyc.")
        proc = self.run_script(self.root, self.out)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(self.zip_entries(self.out), {
            "SKILL.md": "Skill.",
            "keep.txt": "Keep.",
        })

    def test_a_file_that_is_too_large_fails_without_a_trace(self):
        self.write_text(os.path.join(self.root, "big.txt"), "x" * 11)
        proc = self.run_script(self.root, self.out, max_file=10)
        self.assertEqual(proc.returncode, 1)
        self.assertIn("A file in the folder is too large.", proc.stderr)
        self.assertNotIn("Traceback", proc.stderr)

    def test_a_missing_folder_fails_without_a_trace(self):
        missing = os.path.join(self.tmp, "no-such-folder")
        proc = self.run_script(missing, self.out)
        self.assertEqual(proc.returncode, 1)
        self.assertEqual(proc.stderr.strip(), "The folder %s does not exist." % missing)
        self.assertNotIn("Traceback", proc.stderr)


if __name__ == "__main__":
    unittest.main()
