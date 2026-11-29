#!/usr/bin/env python3
"""
Updates update.json - the one file the program checks at startup.

Windows DaSi Tool consists of a single EXE. Accordingly, update.json has
exactly one section: "program". Nothing more is needed.

The file is fetched through raw.githubusercontent.com and NOT through the
GitHub API (api.github.com): without sign-in, the API allows only 60
requests per hour and IP address. In a company all computers sit behind the
same address - it would stop after 60 program starts.
raw.githubusercontent serves through a content delivery network and has no
such limit.

Usage (normally from the release workflow, .github/workflows/release.yml):

  python tools/write-update-json.py \\
      --repo Tinnitus97/Windows.DaSi.Tool \\
      --tag v1.1.0 \\
      --version 1.1.0 \\
      --sha256 3f8a... \\
      [--file WindowsDaSiTool.exe] \\
      [--date 2026-08-17]

Without --date, today's date is used. --file is only needed if the EXE in
the release should ever have a different name.
"""

from __future__ import annotations

import argparse
import json
import re
from datetime import date
from pathlib import Path

TARGET = Path("update.json")

VERSION_NUMBER = re.compile(r"^\d+(\.\d+){1,3}$")
CHECKSUM = re.compile(r"^[0-9a-f]{64}$")


def main() -> int:
    p = argparse.ArgumentParser(description="Write update.json for Windows DaSi Tool")
    p.add_argument("--repo", required=True, help="e.g. Tinnitus97/Windows.DaSi.Tool")
    p.add_argument("--tag", required=True, help="tag of the release, e.g. v1.1.0")
    p.add_argument("--version", required=True, help="number without v, e.g. 1.1.0")
    p.add_argument("--sha256", required=True, help="SHA256 of the EXE, 64 characters")
    p.add_argument("--file", default="WindowsDaSiTool.exe", help="name of the EXE attached to the release")
    p.add_argument("--date", default="", help="release date YYYY-MM-DD, otherwise today")

    args = p.parse_args()

    if not VERSION_NUMBER.match(args.version):
        p.error(f"--version does not look like a version number: {args.version!r}")

    checksum = args.sha256.strip().lower()
    if not CHECKSUM.match(checksum):
        p.error("--sha256 must consist of exactly 64 characters 0-9/a-f")

    if args.date and not re.match(r"^\d{4}-\d{2}-\d{2}$", args.date):
        p.error("--date must have the form YYYY-MM-DD")

    base = f"https://github.com/{args.repo}/releases"

    content = {
        "schema": 1,
        "program": {
            "version": args.version,
            "released": args.date or date.today().isoformat(),
            "url": f"{base}/download/{args.tag}/{args.file}",
            "sha256": checksum,
            "notes": f"{base}/tag/{args.tag}",
        },
    }

    TARGET.write_text(json.dumps(content, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(TARGET.read_text(encoding="utf-8"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
