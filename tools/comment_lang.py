#!/usr/bin/env python3
"""Comment scanners for the languages beside C#: XAML / MSBuild XML, PowerShell, Python.

comments(path, text) -> [(line number, comment text)], one entry per comment LINE. A Python docstring counts as a
comment. Scanners, not parsers, except for Python, where the standard tokenizer and ast do the work.
"""
from __future__ import annotations

import ast
import io
import re
import tokenize

XML_EXTS = (".axaml", ".xaml", ".csproj", ".props", ".targets", ".slnx", ".manifest")
PS1_EXTS = (".ps1", ".psm1")
PY_EXTS = (".py",)
EXTS = XML_EXTS + PS1_EXTS + PY_EXTS


def handles(path: str) -> bool:
    return path.lower().endswith(EXTS)


# ---- XAML / XML: <!-- ... --> --------------------------------------------------------------------------------------

_XML_COMMENT = re.compile(r"<!--(.*?)-->", re.S)


def xml_comments(text: str) -> list[tuple[int, str]]:
    out = []
    for m in _XML_COMMENT.finditer(text):
        first = text.count("\n", 0, m.start(1)) + 1
        for k, line in enumerate(m.group(1).split("\n")):
            out.append((first + k, line))
    return out


# ---- PowerShell: # line, <# #> blocks --------------------------------------------------------------------------------

def _ps1_scan(text: str):
    i, n, line = 0, len(text), 1
    buf = []
    while i < n:
        c = text[i]
        if c == "\n":
            buf.append(c)
            line += 1
            i += 1
            continue
        if c in "\"'":                                   # a string (here-strings and escapes are treated as code)
            j = text.find(c, i + 1)
            j = n if j < 0 else j + 1
            chunk = text[i:j]
            buf.append(chunk)
            line += chunk.count("\n")
            i = j
            continue
        if text.startswith("<#", i):
            yield ("code", "".join(buf))
            buf = []
            j = text.find("#>", i + 2)
            j = n if j < 0 else j + 2
            body = text[i + 2:j - 2]
            for k, part in enumerate(body.split("\n")):
                yield ("comment", line + k, part)
            line += text[i:j].count("\n")
            i = j
            continue
        if c == "#":
            yield ("code", "".join(buf))
            buf = []
            j = text.find("\n", i)
            j = n if j < 0 else j
            yield ("comment", line, text[i + 1:j])
            i = j
            continue
        buf.append(c)
        i += 1
    yield ("code", "".join(buf))


def ps1_comments(text: str) -> list[tuple[int, str]]:
    return [(p[1], p[2]) for p in _ps1_scan(text) if p[0] == "comment"]


# ---- Python: # comments and docstrings (module, class, function) ----------------------------------------------------

def _docstring_nodes(tree: ast.AST):
    for node in ast.walk(tree):
        if isinstance(node, (ast.Module, ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)):
            body = getattr(node, "body", [])
            if body and isinstance(body[0], ast.Expr) and isinstance(body[0].value, ast.Constant) \
                    and isinstance(body[0].value.value, str):
                yield body[0]


def py_comments(text: str) -> list[tuple[int, str]]:
    out: list[tuple[int, str]] = []
    try:
        for tok in tokenize.generate_tokens(io.StringIO(text).readline):
            if tok.type == tokenize.COMMENT:
                out.append((tok.start[0], tok.string[1:]))
    except (tokenize.TokenError, IndentationError, SyntaxError):
        pass
    try:
        tree = ast.parse(text)
    except SyntaxError:
        return sorted(out)
    for expr in _docstring_nodes(tree):
        for k, part in enumerate(expr.value.value.split("\n")):
            out.append((expr.lineno + k, part))
    return sorted(out)


# ---- dispatch -------------------------------------------------------------------------------------------------------

def comments(path: str, text: str) -> list[tuple[int, str]]:
    p = path.lower()
    if p.endswith(XML_EXTS):
        return xml_comments(text)
    if p.endswith(PS1_EXTS):
        return ps1_comments(text)
    if p.endswith(PY_EXTS):
        return py_comments(text)
    raise ValueError(f"no comment scanner for {path}")


# The scanners' own controls; check_comment_history runs them before it scans.
SELFTEST = [
    ("a.axaml", '<Grid>\n  <!-- a\n  b -->\n  <TextBlock Text="x"/>\n</Grid>', [(2, " a"), (3, "  b ")]),
    ("a.ps1", "$a = 'x # not' # real\n<# one\ntwo #>", [(1, " real"), (2, " one"), (3, "two ")]),
    ("a.py", '"""doc"""\nx = "# not"  # real\ndef f():\n    """fdoc"""\n',
     [(1, "doc"), (2, " real"), (4, "fdoc")]),
]


def selftest() -> list[str]:
    bad = []
    for path, src, want in SELFTEST:
        got = comments(path, src)
        if got != want:
            bad.append(f"{path}: comments {got!r}, expected {want!r}")
    return bad


if __name__ == "__main__":
    problems = selftest()
    print("\n".join(problems) if problems else "comment_lang self-test: ok")
    raise SystemExit(1 if problems else 0)
