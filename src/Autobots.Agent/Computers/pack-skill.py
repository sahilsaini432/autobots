# Packs one folder into a zip file for install_skill.
# Usage: python3 -I -c <text of this file> <folder> <zip> <max file bytes> <max total bytes>
# The folder is relative to the home folder of the computer, or an absolute path.
# The script makes the parent folder of the zip file. It leaves out links and the
# folders .git, node_modules and __pycache__. It prints one error line and exits
# with 1 on a failure.
import os
import sys
import zipfile

SKIP_FOLDERS = {".git", "node_modules", "__pycache__"}


def fail(message):
    print(message, file=sys.stderr)
    sys.exit(1)


def pack(root, out, max_file, max_total):
    if not os.path.exists(root):
        fail("The folder %s does not exist." % root)
    if not os.path.isdir(root):
        fail("The folder %s is not a folder." % root)
    parent = os.path.dirname(out)
    if parent:
        os.makedirs(parent, exist_ok=True)
    total = 0
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for dirpath, dirnames, filenames in os.walk(root):
            dirnames[:] = [d for d in dirnames if d not in SKIP_FOLDERS and not os.path.islink(os.path.join(dirpath, d))]
            for name in sorted(filenames):
                path = os.path.join(dirpath, name)
                if os.path.islink(path) or not os.path.isfile(path):
                    continue
                size = os.path.getsize(path)
                if size > max_file:
                    fail("A file in the folder is too large.")
                total += size
                if total > max_total:
                    fail("The folder is too large.")
                z.write(path, os.path.relpath(path, root))


def main():
    if len(sys.argv) != 5:
        fail("usage: pack-skill <folder> <zip> <max file bytes> <max total bytes>")
    try:
        max_file = int(sys.argv[3])
        max_total = int(sys.argv[4])
    except ValueError:
        fail("The limits must be numbers.")
    try:
        pack(sys.argv[1], sys.argv[2], max_file, max_total)
    except Exception as exc:
        print(str(exc) or "Cannot pack the folder.", file=sys.stderr)
        sys.exit(1)


main()
