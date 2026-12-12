#!/usr/bin/env python3
"""Build a Debian .deb without dpkg/deb tools.

Writes a valid v2 .deb: an `ar` archive holding debian-binary, control.tar.gz
and data.tar.gz. Fed by an already-populated FHS staging directory, so the
Linux packaging workflow works on RPM-based distros that have no dpkg.
"""

import argparse
import gzip
import hashlib
import io
import os
import tarfile
import time


def ar_member(name: str, payload: bytes) -> bytes:
    header = (
        name.ljust(16)
        + "0".ljust(12)       # mtime
        + "0".ljust(6)        # uid
        + "0".ljust(6)        # gid
        + "100644".ljust(8)   # mode
        + str(len(payload)).ljust(10)
        + "`\n"
    )
    assert len(header) == 60, f"bad ar header length for {name}"
    if len(payload) % 2:
        payload += b"\n"
    return header.encode("ascii") + payload


def tar_from_tree(root: str) -> bytes:
    buffer = io.BytesIO()
    raw = io.BytesIO()
    entries = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort()
        rel = os.path.relpath(dirpath, root)
        rel = "./" if rel == "." else "./" + rel.replace(os.sep, "/")
        entries.append((rel, dirpath, True))
        for filename in sorted(filenames):
            entries.append(("./" + os.path.relpath(os.path.join(dirpath, filename), root).replace(os.sep, "/"),
                            os.path.join(dirpath, filename), False))
    with gzip.GzipFile(fileobj=raw, mode="wb", mtime=0) as gz, \
         tarfile.open(fileobj=gz, mode="w") as archive:  # reproducible
        for arcname, path, is_dir in entries:
            info = archive.gettarinfo(path, arcname)
            info.uid = info.gid = 0
            info.uname = info.gname = "root"
            info.mtime = 0
            if is_dir:
                info.mode = 0o755
                info.type = tarfile.DIRTYPE
                info.size = 0
                archive.addfile(info)
                continue
            if os.path.islink(path):
                archive.addfile(info)
                continue
            if info.mode & 0o111 == 0:
                info.mode = 0o644
            with open(path, "rb") as handle:
                archive.addfile(info, handle)
    return raw.getvalue()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, help="FHS staging directory (contains usr/)")
    parser.add_argument("--output", required=True, help="target .deb path")
    parser.add_argument("--package", default="discimagestudio")
    parser.add_argument("--version", required=True, help="upstream version, e.g. 1.8.0")
    parser.add_argument("--revision", default="1", help="debian revision")
    parser.add_argument("--architecture", required=True, help="deb arch: amd64 | arm64")
    parser.add_argument("--description", required=True)
    parser.add_argument("--homepage", default="https://github.com/JiaFeiMiao-K-Cat/DiscImageStudio")
    parser.add_argument("--maintainer", default=os.environ.get("DEB_MAINTAINER", "DiscImageStudio Linux packaging <packaging@localhost>"))
    parser.add_argument("--recommends", default="wodim | cdrecord, cdrdao, growisofs")
    args = parser.parse_args()

    data = tar_from_tree(args.root)
    installed_size = sum(
        os.path.getsize(os.path.join(dirpath, name))
        for dirpath, _, names in os.walk(args.root)
        for name in names
        if not os.path.islink(os.path.join(dirpath, name))
    ) // 1024

    wrapped_desc = "\n".join(" " + line for line in args.description.splitlines())
    control = (
        f"Package: {args.package}\n"
        f"Version: {args.version}-{args.revision}\n"
        f"Architecture: {args.architecture}\n"
        f"Maintainer: {args.maintainer}\n"
        f"Installed-Size: {max(installed_size, 1)}\n"
        f"Section: utils\n"
        f"Priority: optional\n"
        f"Recommends: {args.recommends}\n"
        f"Homepage: {args.homepage}\n"
        "Description: visible image engraving for optical discs\n"
        f"{wrapped_desc}\n"
    ).encode("utf-8")

    md5_lines = []
    for dirpath, _, names in os.walk(args.root):
        for name in sorted(names):
            path = os.path.join(dirpath, name)
            rel = os.path.relpath(path, args.root).replace(os.sep, "/")
            digest = hashlib.md5(open(path, "rb").read()).hexdigest()
            md5_lines.append(f"{digest}  ./{rel}")
    md5sums = ("\n".join(sorted(md5_lines)) + "\n").encode("utf-8") if md5_lines else b""

    control_raw = io.BytesIO()
    with gzip.GzipFile(fileobj=control_raw, mode="wb", mtime=0) as gz, \
         tarfile.open(fileobj=gz, mode="w") as archive:
        for name, payload, mode in (("control", control, 0o644), ("md5sums", md5sums, 0o644)):
            info = tarfile.TarInfo("./" + name)
            info.size = len(payload)
            info.mode = mode
            info.uid = info.gid = 0
            info.uname = info.gname = "root"
            archive.addfile(info, io.BytesIO(payload))

    output = io.BytesIO()
    output.write(b"!<arch>\n")
    output.write(ar_member("debian-binary", b"2.0\n"))
    output.write(ar_member("control.tar.gz", control_raw.getvalue()))
    output.write(ar_member("data.tar.gz", data))
    with open(args.output, "wb") as handle:
        handle.write(output.getvalue())
    print(f"built {args.output} ({os.path.getsize(args.output)} bytes)")


if __name__ == "__main__":
    main()
