#!/usr/bin/env python3
"""Gate: what a code COMMENT points at must still exist -- and a comment may not point by line number.

    uv run python tools/check_comment_refs.py            # gate mode: exit 1 on any finding
    uv run python tools/check_comment_refs.py --list     # every finding, grouped by check
    uv run python tools/check_comment_refs.py --selftest # the negative controls only (every run does them first)

Rules: docs/comment-rules.md. Comments are not compiled, so nothing tells the author when what they describe moves.
Checks, over the comment text of every tracked code file in CODE_DIRS / CODE_FILES:

  LINE   an in-repo `File.ext:NNN` (or a bare `:NNN` that continues one, or stands alone = same file). Cite a function,
         a constant or a [TAG]. A line in ANOTHER codebase (the vendored OpenRGB, hidapi) stays allowed.
  REFS   a `name.md` no tracked file carries; `name.md §N` naming a heading that does not exist; a `[TAG-WITH-HYPHENS]`
         that no doc under docs/ records; "CLAUDE.md rule N" where CLAUDE.md has no such rule.
  CSDOC  two C# <summary> blocks stacked on one member: the first documents something else.
"""
from __future__ import annotations

import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import comment_lang  # noqa: E402  (XAML / Lua / PowerShell / Python comments, docstrings included)

CODE_DIRS = ("src/", "tests/", "tools/")
CODE_FILES = ("build.ps1", "vendor/update_vendors.ps1")
CODE_EXT = (".cs", ".py", ".axaml", ".csproj", ".manifest", ".ps1")
OTHER_REPOS = re.compile(r"(?i)\b(OpenRGB|hidapi|Avalonia|NAudio|Magick\.NET)\b")
LINE_HISTORY = re.compile(r"(?i)\b(?:(?:until|before|prior to)\s+(?:build|commit|v?\d{3,}\b|20\d\d)|used to|"
                          r"(?:cited|named|quoted) as|believ\w*)")

FILELINE = re.compile(r"\b([A-Za-z_][\w.-]*\.(?:cpp|h|cs|axaml|csproj|py|ps1|md))\s?:(\d{1,5})(?:\s*[-–]\s*\d{1,5})?\b")
ANYFILE = re.compile(r"\b([A-Za-z_][\w.-]*\.(?:cpp|h|hpp|cs|axaml|lua|py|CT|ps1|md|pas|inc|java|ini|txt))\b")
BARE = re.compile(r"(?:(?<=\()|(?<=\s)|(?<=,)|(?<=\[)|(?<=/)|(?<=<c>))(:\d{2,5})(?:\s*[-–]\s*\d{2,5})?\b")
MDREF = re.compile(r"\b([\w.-]+\.md)\b(?:\s*§\s*([0-9]+(?:\.[0-9a-z]+)*))?")
RULEREF = re.compile(r"\bCLAUDE\.md rule (\d+)")
TAG = re.compile(r"\[([A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+)\]")


def read(p):
    with open(p, "rb") as f:
        return f.read().decode("utf-8-sig", errors="replace").replace("\r\n", "\n")


def tracked():
    out = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, encoding="utf-8").stdout
    return [f for f in out.split("\n") if f]


def comment_text(path, lines):
    """Yield (lineno, comment text) -- line comments and block comments, per language."""
    ext = os.path.splitext(path)[1].lower()
    inblock = False
    for n, l in enumerate(lines, 1):
        if ext in (".cs",):
            if inblock:
                e = l.find("*/")
                yield n, (l if e < 0 else l[:e])
                inblock = e < 0
                continue
            i, j = l.find("//"), l.find("/*")
            if i >= 0 and (j < 0 or i < j) and l[:i].count('"') % 2 == 0:
                yield n, l[i + 2:]
            elif j >= 0 and l[:j].count('"') % 2 == 0:
                e = l.find("*/", j + 2)
                yield n, (l[j + 2:] if e < 0 else l[j + 2:e])
                inblock = e < 0
        else:
            break
    if ext not in (".cs",) and comment_lang.handles(path):
        yield from comment_lang.comments(path, "\n".join(lines))


def headings(text):
    return set(re.findall(r"^#{1,6}\s+§?\s*([0-9]+(?:\.[0-9a-z]+)*)[.)\s]", text, re.M))


def claude_rules(root):
    """The numbers of CLAUDE.md's mandatory rules."""
    text = read(os.path.join(root, "CLAUDE.md"))
    m = re.search(r"^## Mandatory rules\n(.*?)(?=^## )", text, re.M | re.S)
    return {int(x) for x in re.findall(r"^(\d+)\.", m.group(1), re.M)} if m else set()


def scan_line(path, n, c, ctx, prior=""):
    """Every finding on one comment line: (check, path, n, detail). `prior` = the whole comment block above this line, so a
    bare `:NNN` continuing a file named on an earlier line (an engine header, say) is judged by THAT file."""
    out = []
    by_base, md_by_base, doc_text, heads, rules = ctx
    # LINE takes the NARROW history test: "before" / "until" alone is ordinary prose ("assigned at :572 BEFORE
    # create_directories"), and the broad one let any such line carry a line number past the gate.
    line_history = bool(LINE_HISTORY.search(c))
    # --- LINE: in-repo file:line, plus bare :NNN that continues an in-repo ref or stands alone (same file)
    last_is_repo = None
    spans = []
    for m in FILELINE.finditer(c):
        base = m.group(1).lower()
        spans.append((m.start(), m.end(), base in by_base))
        if base in by_base and not base.endswith(".md") and not line_history:
            out.append(("LINE", path, n, m.group(0)))
    for m in BARE.finditer(c):
        if any(s <= m.start() < e for s, e, _ in spans):
            continue
        prev = [(s, e, inrepo) for s, e, inrepo in spans if e <= m.start()]
        prior_file = [f for f in ANYFILE.finditer(c[:m.start()])]
        if prev:
            inrepo = prev[-1][2]
        elif prior_file:
            inrepo = prior_file[-1].group(1).lower() in by_base
        else:
            above = list(ANYFILE.finditer(prior))
            inrepo = above[-1].group(1).lower() in by_base if above else True   # none anywhere = this file
        if inrepo and not line_history:
            out.append(("LINE", path, n, m.group(1)))
    # --- REFS
    other_repo = bool(OTHER_REPOS.search(c))
    for m in MDREF.finditer(c):
        name, sec = m.group(1), m.group(2)
        key = name.lower()
        if key not in md_by_base:
            if not other_repo:
                out.append(("REFS", path, n, f"{name}: no tracked file of that name"))
        elif sec and sec not in heads.get(md_by_base[key], set()):
            out.append(("REFS", path, n, f"{name} §{sec}: no such heading"))
    for m in RULEREF.finditer(c):
        if int(m.group(1)) not in rules:
            out.append(("REFS", path, n, f"CLAUDE.md rule {m.group(1)}: no such rule"))
    for m in TAG.finditer(c):
        t = m.group(1)
        if len(t) < 6 or not re.search(r"[A-Z]{2}", t):
            continue
        if t not in doc_text:
            out.append(("REFS", path, n, f"[{t}]: no doc under docs/ records it"))
    return out


def run(root):
    files = tracked()
    by_base = {}
    for f in files:
        by_base.setdefault(os.path.basename(f).lower(), []).append(f)
    md_by_base = {os.path.basename(f).lower(): f for f in files if f.endswith(".md")}
    doc_text = "\n".join(read(os.path.join(root, f)) for f in files
                         if f.startswith("docs/") and f.endswith(".md"))
    heads = {f: headings(read(os.path.join(root, f))) for f in files if f.endswith(".md")}
    ctx = (by_base, md_by_base, doc_text, heads, claude_rules(root))
    findings = []
    for f in files:
        if not ((f.startswith(CODE_DIRS) and f.endswith(CODE_EXT)) or f in CODE_FILES) or f == "tools/check_comment_refs.py":
            continue
        lines = read(os.path.join(root, f)).split("\n")
        above, last_n = [], -1
        for n, c in comment_text(f, lines):
            if n != last_n + 1:
                above = []
            findings += scan_line(f, n, c, ctx, " ".join(above))
            above.append(c); last_n = n
        if f.endswith(".cs"):
            prev = None
            for n, l in enumerate(lines, 1):
                s = l.strip()
                if not s:
                    continue
                if csdoc_stacked(prev, s):
                    findings.append(("CSDOC", f, n, "a second <summary> block right after one: the first documents another member"))
                prev = s
    return findings


def csdoc_stacked(prev, line):
    """Two C# doc blocks stacked on one member: a /// line that ends a <summary> -- on its own line or after the text
    -- directly followed by a /// line that opens another."""
    return (prev is not None and prev.startswith("///") and prev.endswith("</summary>")
            and line.startswith("///") and line[3:].lstrip().startswith("<summary>"))


def selftest():
    ctx = ({"compositor.cs": ["src/Compositor.cs"], "notes.md": ["docs/notes.md"]},
           {"notes.md": "docs/notes.md", "claude.md": "CLAUDE.md"}, "[REAL-TAG-2026-01-01]", {"docs/notes.md": {"3"}}, {1, 2})
    cases = [
        ("Compositor.cs:78 is where it happens", "LINE", True),
        ("see the jump at :528 below", "LINE", True),
        ("RGBController_AsusTUFKeyboard.cpp:120 in OpenRGB", "LINE", False),
        ("the 4:1 ratio", "LINE", False),
        ("see missing-notes.md for the list", "REFS", True),
        ("see notes.md §3", "REFS", False),
        ("see notes.md §9", "REFS", True),
        ("closed by [REAL-TAG-2026-01-01]", "REFS", False),
        ("closed by [GHOST-TAG-2026-01-01]", "REFS", True),
        ("(CLAUDE.md rule 2)", "REFS", False),
        ("(CLAUDE.md rule 9)", "REFS", True),
    ]
    bad = 0
    for text, check, want in cases:
        got = any(k == check for k, *_ in scan_line("src/X.cs", 1, text, ctx))
        if got != want:
            bad += 1
            print(f"SELFTEST FAILED: {check} on {text!r}: expected {want}, got {got}")
    for prev, line, want in [("/// </summary>", "/// <summary>", True),
                             ("/// <summary>Says what it does.</summary>", "/// <summary>The next one.", True),
                             ("/// <summary>One line.</summary>", "public int X { get; }", False),
                             ("/// </summary>", "/// <remarks>", False),
                             ("/// the text, still inside", "/// <summary>", False)]:
        if csdoc_stacked(prev, line) != want:
            bad += 1
            print(f"SELFTEST FAILED: CSDOC on {prev!r} then {line!r}: expected {want}")
    return bad


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if selftest():
        print("check_comment_refs: its own negative controls fail -- the verdict below would lie.")
        return 2
    if "--selftest" in sys.argv:
        print("selftest OK")
        return 0
    findings = run(ROOT)
    by = {}
    for k, f, n, d in findings:
        by.setdefault(k, []).append((f, n, d))
    if "--list" in sys.argv or findings:
        for k in ("LINE", "REFS", "CSDOC"):
            v = by.get(k, [])
            print(f"== {k}: {len(v)}")
            for f, n, d in (v if "--list" in sys.argv else v[:15]):
                print(f"   {f}:{n}  {d}")
    if findings:
        print(f"CHECK FAILED: {len(findings)} comment reference(s) point at nothing, or by line number. "
              "See docs/comment-rules.md; cite a function / constant / [TAG] instead of a line.")
        return 1
    print("CHECK OK: no in-repo line numbers; every .md / § / rule / [TAG] resolves")
    return 0


if __name__ == "__main__":
    sys.exit(main())
