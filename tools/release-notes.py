#!/usr/bin/env python3
"""
Writes the text of a GitHub release from CHANGELOG.md.

Until 1.2.8 the release page only showed what GitHub generates by itself:
the title of the pull request and a "Full Changelog" link. What actually
changed was in CHANGELOG.md, one click away. Now the release text is the
version's section of CHANGELOG.md, followed by the download with its
checksum. GitHub's generated list (pull requests, comparison link) is still
appended by the release workflow.

The section is the one headed "## [<version>] - <date>". Without it - or
without content - the script fails, so a release cannot go out without its
notes.

A pre-release ("1.3.5-beta.1") gets a note on top that it is a test version,
and the closing sentence says how the update works for it: it is not offered
to the programs out there, but is offered the final version itself.

Usage (normally from the release workflow, .github/workflows/release.yml):

  python tools/release-notes.py \\
      --version 1.3.0 \\
      --repo Tinnitus97/Windows.DaSi.Tool \\
      --tag 1.3.0 \\
      [--sha256 3f8a...] \\
      [--changelog CHANGELOG.md] \\
      [--out release-notes.md]

Without --out the text goes to standard output.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent


def section(changelog: str, version: str) -> tuple[str, str] | None:
    """(date, body) of the version's section - None if there is none."""
    lines = changelog.splitlines()
    heading = re.compile(r"^##\s+\[" + re.escape(version) + r"\](?:\s*-\s*(?P<date>\S+))?\s*$")
    start = next((i for i, line in enumerate(lines) if heading.match(line)), None)
    if start is None:
        return None
    date = heading.match(lines[start]).group("date") or ""
    body: list[str] = []
    for line in lines[start + 1:]:
        # The next version, or the link list at the end of the file.
        if line.startswith("## ") or re.match(r"^\[[^\]]+\]:\s*https?://", line):
            break
        body.append(line)
    # The separator "---" between two versions and empty lines at the edges.
    while body and body[-1].strip() in ("", "---"):
        body.pop()
    while body and not body[0].strip():
        body.pop(0)
    return date, "\n".join(body)


def unwrap(markdown: str) -> str:
    """
    Joins the lines CHANGELOG.md wraps at about 85 characters.

    A release page renders every line break as a forced break (unlike a
    Markdown file), so the wrapped text would appear chopped up. Headings,
    list items, tables, quotes and code blocks keep their own lines; only
    continuation lines are joined.
    """
    out: list[str] = []
    in_code = False
    starts_block = re.compile(r"^(\s*([-*+]|\d+\.)\s|#|\||>|\s*```)")
    for line in markdown.splitlines():
        if line.lstrip().startswith("```"):
            in_code = not in_code
            out.append(line)
            continue
        joinable = (not in_code and out and out[-1].strip() and not out[-1].lstrip().startswith(("#", "|", "```"))
                    and line.strip() and not starts_block.match(line) and line.strip() != "---")
        if joinable:
            out[-1] = out[-1].rstrip() + " " + line.strip()
        else:
            out.append(line)
    return "\n".join(out)


def german_date(iso: str) -> str:
    """2026-11-29 -> 29.11.2026 (anything else stays as it is)."""
    m = re.fullmatch(r"(\d{4})-(\d{2})-(\d{2})", iso)
    return f"{m.group(3)}.{m.group(2)}.{m.group(1)}" if m else iso


def is_prerelease(version: str) -> bool:
    """1.3.5-beta.1, 1.3.5-rc.2 ... - a number with a suffix."""
    return re.fullmatch(r"\d+(\.\d+){2,3}-(alpha|beta|rc)\.?\d+", version, re.IGNORECASE) is not None


def notes(changelog: str, version: str, repo: str, tag: str, sha256: str | None) -> str:
    found = section(changelog, version)
    if found is None:
        raise ValueError(f'CHANGELOG.md has no section "## [{version}] - <date>".')
    date, body = found
    if not body.strip():
        raise ValueError(f'The section "## [{version}]" in CHANGELOG.md is empty.')

    download = f"https://github.com/{repo}/releases/download/{tag}"
    prerelease = is_prerelease(version)
    parts = []
    if prerelease:
        parts.append("> **Vorabversion zum Testen.** Sie enthält, was für die nächste Version fertig ist. Alle "
                     "automatischen Prüfungen sind bestanden, trotzdem kann sie noch Fehler haben – für wichtige "
                     "Umzüge lieber die letzte fertige Version nehmen. Rückmeldungen sind willkommen.\n")
    if date:
        parts.append(f"*Veröffentlicht am {german_date(date)}*\n")
    parts.append(unwrap(body))
    parts.append("\n---\n")
    parts.append("### Herunterladen\n")
    parts.append(f"- [`WindowsDaSiTool.exe`]({download}/WindowsDaSiTool.exe) – das ganze Programm in einer Datei, "
                 "ohne Installation, für Windows 10 und 11 (64 Bit). Fragt beim Start nach Administratorrechten.")
    parts.append(f"- [`SHA256SUMS.txt`]({download}/SHA256SUMS.txt) – die Prüfsumme dazu.")
    if sha256:
        parts.append(f"\nSHA-256 der EXE: `{sha256}`")
    if prerelease:
        parts.append("\nBereits eingesetzte Programme bekommen diese Vorabversion **nicht** als Update angeboten – "
                     "sie wird nur von Hand heruntergeladen. Sobald die fertige Version erscheint, meldet die "
                     "Vorabversion sie beim Start und tauscht sich auf Wunsch selbst aus.")
    else:
        parts.append("\nEin bereits eingesetztes Windows DaSi Tool meldet die neue Version beim Start und tauscht sich "
                     "auf Wunsch selbst aus.")
    parts.append(f"\nAlle Versionen im Überblick: [CHANGELOG.md](https://github.com/{repo}/blob/{tag}/CHANGELOG.md)")
    return "\n".join(parts).rstrip() + "\n"


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description="Release text from CHANGELOG.md")
    p.add_argument("--version", required=True)
    p.add_argument("--repo", required=True)
    p.add_argument("--tag", required=True)
    p.add_argument("--sha256")
    p.add_argument("--changelog", default=str(REPO_ROOT / "CHANGELOG.md"))
    p.add_argument("--out")
    args = p.parse_args(argv)

    try:
        text = notes(Path(args.changelog).read_text(encoding="utf-8"), args.version, args.repo, args.tag, args.sha256)
    except (OSError, ValueError) as e:
        print(f"::error::{e}", file=sys.stderr)
        return 1

    if args.out:
        Path(args.out).write_text(text, encoding="utf-8")
        print(f"Release notes written: {args.out} ({len(text.splitlines())} lines)")
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stdout.write(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
