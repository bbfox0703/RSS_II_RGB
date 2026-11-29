#!/usr/bin/env python3
"""Does docs/audit-control.md track every audit finding, once, with a valid state?

    uv run python tools/check_audit_control.py   # exit 1 on any problem; prints the open counts per group

The finding ids come from the overview tables of docs/code-audit-*.md. An X-NN row is an issue added later and has
no report behind it.
"""
from __future__ import annotations

import pathlib
import re
import sys
from collections import Counter

ROOT = pathlib.Path(__file__).resolve().parents[1]
TABLE = ROOT / "docs" / "audit-control.md"
STATES = {"Open", "In progress", "Fixed", "Won't fix", "Rejected"}
CHECKS = {"Code", "Code+HW", "Partial", "Unverified"}
FINDING = re.compile(r"^\| ([A-F])[-‑](\d\d) \| \**(High|Medium|Low|Nit)\b", re.M)
ROW = re.compile(r"^\| ([A-FX]-\d\d) \| (\w+) \| (.*?) \| ([^|]*?) \| ([^|]*?) \| ([^|]*?) \| ?([^|]*?) ?\|$", re.M)


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    want = {}
    for p in sorted((ROOT / "docs").glob("code-audit-*-[a-z].md")):
        want |= {f"{m[1]}-{m[2]}": m[3] for m in FINDING.finditer(p.read_text(encoding="utf-8"))}
    text = TABLE.read_text(encoding="utf-8")
    bad, seen, open_by_group = [], Counter(), Counter()
    for m in ROW.finditer(text):
        ident, sev, _title, check, state, commit, note = (g.strip() for g in m.groups())
        seen[ident] += 1
        if ident in want and sev != want[ident]:
            bad.append(f"{ident}: severity {sev}, the report says {want[ident]}")
        if check not in CHECKS:
            bad.append(f"{ident}: unknown check state {check!r}")
        if state not in STATES:
            bad.append(f"{ident}: unknown state {state!r}")
        if state == "Fixed" and not (commit or "[" in note):
            bad.append(f"{ident}: Fixed without a commit or a [TAG]")
        if state in ("Won't fix", "Rejected") and not note:
            bad.append(f"{ident}: {state} without a reason")
        if state in ("Open", "In progress"):
            head = re.findall(r"^## (G\d+)", text[:m.start()], re.M)
            open_by_group[head[-1] if head else "?"] += 1
    bad += [f"{i}: no row" for i in sorted(set(want) - set(seen))]
    bad += [f"{i}: {n} rows" for i, n in seen.items() if n > 1]
    bad += [f"{i}: no such finding in the reports" for i in seen if i[0] != "X" and i not in want]
    if not want:
        bad.append("no finding was read from docs/code-audit-*.md")
    if bad:
        print("CHECK FAILED:")
        print("\n".join("    " + b for b in bad))
        return 1
    print(f"CHECK OK: {len(seen)} items, {sum(open_by_group.values())} open "
          f"({', '.join(f'{g} {n}' for g, n in open_by_group.items())})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
