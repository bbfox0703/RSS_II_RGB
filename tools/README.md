# tools

Python runs through uv: `uv run python tools/<script>.py`. Never call a global `python`, `python3`, `py` or `pip`.
A one-off package: `uv run --with <pkg> python <script>`; a package a tracked script imports: `uv add <pkg>`.

| File | What it does |
| --- | --- |
| `check_all.py` | Runs every gate (`check_*.py`). |
| `check_audit_control.py` | Every audit finding has one row with a valid state in `docs/audit-control.md`. |
| `check_comment_history.py` | Ratchet: no new history or plan wording in comments. Baseline: `comment_history_baseline.json`. |
| `check_comment_refs.py` | No in-repo line numbers; every `.md`, `§`, CLAUDE.md rule and `[TAG]` a comment names resolves. |
| `check_text_integrity.py` | No control byte in a tracked text file. |
| `comment_impact.py` | Aid, not a gate: which comments elsewhere name a symbol the diff touches. |
| `comment_lang.py` | Comment scanners shared by the gates. |
| `package.ps1` | Adds the licences to a published folder and checks it. `licenses/`: texts that packages do not carry. |
| `ScopeIIProbe/` | Hardware probe kept as a protocol reference. |

Rules: [`docs/comment-rules.md`](../docs/comment-rules.md).
