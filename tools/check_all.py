#!/usr/bin/env python3
"""Run every gate in tools/.

    uv run python tools/check_all.py   # exit 1 if any gate fails

A gate is a tools/check_*.py file; a new one is picked up by its name.
"""
from __future__ import annotations

import pathlib
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    gates = [p for p in sorted(HERE.glob("check_*.py")) if p.name != "check_all.py"]
    failed = []
    for gate in gates:
        print(f"== {gate.name}", flush=True)
        if subprocess.run([sys.executable, str(gate)]).returncode != 0:
            failed.append(gate.name)
    print(f"{len(gates)} gates, {len(failed)} failed" + (": " + ", ".join(failed) if failed else ""))
    return 1 if failed or not gates else 0


if __name__ == "__main__":
    sys.exit(main())
