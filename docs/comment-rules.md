# Code comment rules

Adapted from UE5CEDumper's working-lessons §8. Comments are not compiled: what rots first is the comment that restates
the code, and above all the one that lists or counts things in another file. Applies to C#, XAML, MSBuild, PowerShell
and Python.

## 1. Rules

1. **Say WHY, and state the invariant.** Do not restate what the next line visibly does.
2. **Do not enumerate** callers, fields, layers, keys or states. State the rule, or name the one symbol that owns the
   list.
3. **No uniqueness or role claims** ("the only caller", "used only for", "both X and Y") unless an assert or a gate
   enforces them.
4. **No plan-phase wording** (a milestone or phase number, TODO, "for now", "reserved for"). Reword it in the change
   that ships the phase. Planned work belongs in `audit-control.md` or an issue.
   Gate: `check_comment_history`.
5. **No line numbers into this repo.** Cite a function, a constant or a `[TAG]`. A line in another codebase (the
   vendored OpenRGB) is fine; name that codebase beside it. Gate: `check_comment_refs` (LINE).
6. **A number the code depends on becomes an assert** or a test. Otherwise reword so the comment does not count.
7. **No history.** No fix narrative, no "used to", no audit finding id, no measurement, no bug cause. At most a `[TAG]`
   and its date, which `dev-log.md` resolves. A member's summary says its contract: what it takes, returns and refuses.
   Gates: `check_comment_history`, `check_comment_refs` (REFS).
8. **One `<summary>` per C# member.** Inserting a type between a doc block and its member re-attaches the doc.
   Gate: `check_comment_refs` (CSDOC).

Not gated, so checked by the author: rules 1, 2, 3 and 6. `comment_impact.py` stars the comments that break 2 or 3.

## 2. At change time

```sh
uv run python tools/comment_impact.py --staged   # before a commit that adds or removes a caller, field or enum value
uv run python tools/check_all.py                 # every gate
```

`check_comment_history` is a per-file ratchet over `tools/comment_history_baseline.json`: a count may not grow, and a
cut lowers the baseline (`--update`). **Boy-scout rule:** fix a stale comment you read in a file you are already
touching; the comments that predate these rules are not rewritten in bulk.
