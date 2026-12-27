"""A small reader for the subset of Calcpad expressions that Konstrui traces use.

Phase 0 tooling only, not product code. It parses a formula once and can then
evaluate it with units (pint), print it as Calcpad text, and draw it as Word
math (OMML) the way Calcpad for Word does: the formula, the values put in,
and the result.

Supported: numbers, names (f_y, W_pl,y, K′, γ_M0), + - * / ^, unary minus,
comparisons (≤ ≥ < > ≡ ≠), parentheses, π, and the functions listed in FUNCS.
Arguments are separated by ';' as in Calcpad.
"""
from __future__ import annotations

import math
import re
from dataclasses import dataclass
from xml.sax.saxutils import escape

import pint

ureg = pint.UnitRegistry()
ureg.define("kNm = kilonewton * meter")
Q = ureg.Quantity

# --- tokens ---------------------------------------------------------------

NAME_START = r"A-Za-zΑ-Ωα-ωϕϑΦΔ"
TOKEN = re.compile(
    rf"\s*(?:(?P<num>\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)"
    rf"|(?P<name>[{NAME_START}][{NAME_START}0-9_,′]*)"
    rf"|(?P<op>≤|≥|≡|≠|<|>|[-+*/^();]))"
)


def tokens(src: str):
    pos = 0
    out = []
    src = src.rstrip()
    while pos < len(src):
        m = TOKEN.match(src, pos)
        if not m or m.end() == pos:
            raise SyntaxError(f"cannot read {src[pos:]!r} in {src!r}")
        kind = m.lastgroup
        out.append((kind, m.group(kind)))
        pos = m.end()
    return out


# --- syntax tree ----------------------------------------------------------

@dataclass
class Num:
    value: float
    text: str
    unit: str = ""


@dataclass
class Var:
    name: str


@dataclass
class Bin:
    op: str
    a: object
    b: object


@dataclass
class Neg:
    a: object


@dataclass
class Paren:
    a: object


@dataclass
class Call:
    fn: str
    args: list


UNITS = {"MPa", "GPa", "kPa", "mm", "cm", "m", "kN", "kNm", "N"}
FUNCS = {"and", "or", "sqrt", "sqr", "min", "max", "abs", "if", "exp", "ln", "log", "sin", "cos", "tan"}
COMPARE = {"≤", "≥", "<", ">", "≡", "≠"}


class Parser:
    def __init__(self, src: str):
        self.src = src
        self.t = tokens(src)
        self.i = 0

    def peek(self):
        return self.t[self.i] if self.i < len(self.t) else (None, None)

    def take(self, value=None):
        tok = self.peek()
        if value is not None and tok[1] != value:
            raise SyntaxError(f"expected {value!r} in {self.src!r}")
        self.i += 1
        return tok

    def parse(self):
        e = self.compare()
        if self.i != len(self.t):
            raise SyntaxError(f"unexpected {self.peek()[1]!r} in {self.src!r}")
        return e

    def compare(self):
        a = self.additive()
        while self.peek()[1] in COMPARE:
            op = self.take()[1]
            a = Bin(op, a, self.additive())
        return a

    def additive(self):
        a = self.term()
        while self.peek()[1] in ("+", "-"):
            op = self.take()[1]
            a = Bin(op, a, self.term())
        return a

    def term(self):
        a = self.unary()
        while self.peek()[1] in ("*", "/"):
            op = self.take()[1]
            a = Bin(op, a, self.unary())
        return a

    def unary(self):
        if self.peek()[1] == "-":
            self.take()
            return Neg(self.unary())
        return self.power()

    def power(self):
        a = self.atom()
        if self.peek()[1] == "^":
            self.take()
            # Calcpad binds a leading minus in an exponent to the exponent: 10^-6
            b = self.unary()
            a = Bin("^", a, b)
        return a

    def atom(self):
        kind, val = self.take()
        if kind == "num":
            nxt = self.peek()
            if nxt[0] == "name" and nxt[1] in UNITS:
                self.take()
                return Num(float(val), val, nxt[1])
            return Num(float(val), val)
        if kind == "name":
            if val in FUNCS and self.peek()[1] == "(":
                self.take("(")
                args = [self.compare()]
                while self.peek()[1] == ";":
                    self.take()
                    args.append(self.compare())
                self.take(")")
                return Call(val, args)
            return Var(val)
        if val == "(":
            e = self.compare()
            self.take(")")
            return Paren(e)
        raise SyntaxError(f"unexpected {val!r} in {self.src!r}")


def parse(src: str):
    return Parser(src).parse()


def names(node) -> list[str]:
    """Names used by an expression, in order of first use, without π."""
    out: list[str] = []

    def walk(n):
        if isinstance(n, Var):
            if n.name != "π" and n.name not in out:
                out.append(n.name)
        elif isinstance(n, Bin):
            walk(n.a)
            walk(n.b)
        elif isinstance(n, (Neg, Paren)):
            walk(n.a)
        elif isinstance(n, Call):
            for a in n.args:
                walk(a)

    walk(node)
    return out


# --- units ----------------------------------------------------------------

def unit_of(text: str):
    """A Calcpad unit string as a pint unit ('' is a plain number)."""
    if not text:
        return ureg.dimensionless
    return ureg.parse_units(text.replace("^", "**"))


def quantity(value: float, unit: str):
    return Q(value, unit_of(unit))


# --- evaluation -----------------------------------------------------------

def _plain(x):
    if isinstance(x, pint.Quantity):
        if x.dimensionless:
            return float(x.to(ureg.dimensionless).magnitude)
        raise ValueError(f"{x} should be a plain number here")
    return float(x)


def evaluate(node, env: dict):
    """Evaluates with units; env maps names to pint quantities. Comparisons give 1 or 0."""
    if isinstance(node, Num):
        return quantity(node.value, node.unit) if node.unit else node.value
    if isinstance(node, Var):
        if node.name == "π":
            return math.pi
        if node.name not in env:
            raise NameError(f"{node.name} is not defined")
        return env[node.name]
    if isinstance(node, Paren):
        return evaluate(node.a, env)
    if isinstance(node, Neg):
        return -evaluate(node.a, env)
    if isinstance(node, Bin):
        a, b = evaluate(node.a, env), evaluate(node.b, env)
        if node.op == "+":
            return a + b
        if node.op == "-":
            return a - b
        if node.op == "*":
            return a * b
        if node.op == "/":
            return a / b
        if node.op == "^":
            return a ** _plain(b)
        x, y = _compare_pair(a, b)
        return float({"≤": x <= y + 1e-12 * abs(y), "≥": x >= y - 1e-12 * abs(y), "<": x < y,
                      ">": x > y, "≡": x == y, "≠": x != y}[node.op])
    if isinstance(node, Call):
        args = [evaluate(a, env) for a in node.args]
        fn = node.fn
        if fn in ("sqrt", "sqr"):
            return args[0] ** 0.5
        if fn == "abs":
            return abs(args[0])
        if fn in ("min", "max"):
            pairs = [_compare_pair(args[0], a)[1] for a in args]
            first = _compare_pair(args[0], args[0])[0]
            vals = [first] + pairs[1:]
            k = vals.index(min(vals) if fn == "min" else max(vals))
            return args[k]
        if fn == "and":
            return float(all(_plain(a) for a in args))
        if fn == "or":
            return float(any(_plain(a) for a in args))
        if fn == "if":
            return args[1] if _plain(args[0]) else args[2]
        x = _plain(args[0])
        return {"exp": math.exp, "ln": math.log, "log": math.log10, "sin": math.sin,
                "cos": math.cos, "tan": math.tan}[fn](x)
    raise TypeError(node)


def _compare_pair(a, b):
    """Two values as plain numbers in the same unit, so they can be compared."""
    qa = a if isinstance(a, pint.Quantity) else Q(a, ureg.dimensionless)
    qb = b if isinstance(b, pint.Quantity) else Q(b, ureg.dimensionless)
    qb = qb.to(qa.units)
    return float(qa.magnitude), float(qb.magnitude)


def to_unit(value, unit: str) -> float:
    """A computed value as a plain number in the Calcpad unit asked for."""
    q = value if isinstance(value, pint.Quantity) else Q(value, ureg.dimensionless)
    return float(q.to(unit_of(unit)).magnitude)


# --- Calcpad text ---------------------------------------------------------

PREC = {"≤": 0, "≥": 0, "<": 0, ">": 0, "≡": 0, "≠": 0, "+": 1, "-": 1, "*": 2, "/": 2, "^": 3}


def text(node) -> str:
    if isinstance(node, Num):
        return node.text + node.unit
    if isinstance(node, Var):
        return node.name
    if isinstance(node, Paren):
        return f"({text(node.a)})"
    if isinstance(node, Neg):
        return f"-{text(node.a)}"
    if isinstance(node, Bin):
        sp = " " if PREC[node.op] <= 1 else ""
        return f"{text(node.a)}{sp}{node.op}{sp}{text(node.b)}"
    if isinstance(node, Call):
        return f"{node.fn}({'; '.join(text(a) for a in node.args)})"
    raise TypeError(node)


# --- numbers and units for display ---------------------------------------

SUPER = str.maketrans("0123456789-", "⁰¹²³⁴⁵⁶⁷⁸⁹⁻")


def show_unit(unit: str) -> str:
    return re.sub(r"\^(-?\d+)", lambda m: m.group(1).translate(SUPER), unit).replace("*", "·")


def show_number(x: float, decimals: int = 3) -> str:
    """Like Calcpad: up to `decimals` places, trailing zeros dropped; small numbers keep 3 figures."""
    if x == 0:
        return "0"
    ax = abs(x)
    places = decimals
    if ax < 1:
        places = max(decimals, 2 - int(math.floor(math.log10(ax))))
    s = f"{x:.{places}f}".rstrip("0").rstrip(".")
    return s.replace("-", "−")


# --- Word math (OMML) -----------------------------------------------------

FONT = '<w:rPr><w:rFonts w:ascii="Cambria Math" w:hAnsi="Cambria Math"/>{extra}</w:rPr>'
VAR_COLOUR = '<w:color w:val="0066DD"/>'


def _r(t: str, colour: bool = False, plain: bool = False) -> str:
    extra = VAR_COLOUR if colour else ""
    sty = "<m:rPr><m:sty m:val=\"p\"/></m:rPr>" if plain else ""
    return f'<m:r>{sty}{FONT.format(extra=extra)}<m:t xml:space="preserve">{escape(t)}</m:t></m:r>'


def _var(name: str) -> str:
    base, _, sub = name.partition("_")
    if not sub:
        return _r(base, colour=True)
    ctrl = f'<m:ctrlPr>{FONT.format(extra="")}</m:ctrlPr>'
    return (f'<m:sSub><m:sSubPr>{ctrl}</m:sSubPr><m:e>{_r(base, colour=True)}</m:e>'
            f'<m:sub><m:argPr><m:argSz m:val="-1"/></m:argPr>{_r(sub)}</m:sub></m:sSub>')


def _num(value: float, unit: str, decimals: int = 3) -> str:
    """A number, with its unit upright after it."""
    return _r(show_number(value, decimals)) + (_r(" " + show_unit(unit), plain=True) if unit else "")


def _paren(inner: str) -> str:
    ctrl = f'<m:ctrlPr>{FONT.format(extra="")}</m:ctrlPr>'
    return f'<m:d><m:dPr>{ctrl}</m:dPr><m:e>{inner}</m:e></m:d>'


def _strip(n):
    return n.a if isinstance(n, Paren) else n


def omml(node, values: dict | None = None, decimals: int = 3) -> str:
    """Word math for an expression; with values, each name is replaced by its value and unit."""

    def go(n) -> str:
        if isinstance(n, Num):
            return _num(n.value, n.unit, decimals)
        if isinstance(n, Var):
            if n.name == "π":
                return _r("π")
            if values is not None:
                v, u = values[n.name]
                return _num(v, u, decimals)
            return _var(n.name)
        if isinstance(n, Paren):
            return _paren(go(n.a))
        if isinstance(n, Neg):
            return _r("−") + go(n.a)
        if isinstance(n, Bin):
            if n.op == "/":
                ctrl = f'<m:ctrlPr>{FONT.format(extra="")}</m:ctrlPr>'
                return (f'<m:f><m:fPr>{ctrl}</m:fPr><m:num>{go(_strip(n.a))}</m:num>'
                        f'<m:den>{go(_strip(n.b))}</m:den></m:f>')
            if n.op == "^":
                ctrl = f'<m:ctrlPr>{FONT.format(extra="")}</m:ctrlPr>'
                base = go(n.a)
                if values is not None and isinstance(n.a, Var) and n.a.name != "π":
                    base = _paren(base)
                return (f'<m:sSup><m:sSupPr>{ctrl}</m:sSupPr><m:e>{base}</m:e>'
                        f'<m:sup>{go(_strip(n.b))}</m:sup></m:sSup>')
            op = {"*": "·", "-": " − ", "+": " + "}.get(n.op, f" {n.op} ")
            return go(n.a) + _r(op) + go(n.b)
        if isinstance(n, Call):
            if n.fn in ("sqrt", "sqr"):
                ctrl = f'<m:ctrlPr>{FONT.format(extra="")}</m:ctrlPr>'
                return (f'<m:rad><m:radPr><m:degHide m:val="1"/>{ctrl}</m:radPr><m:deg/>'
                        f'<m:e>{go(_strip(n.args[0]))}</m:e></m:rad>')
            inner = _r("; ").join(go(a) for a in n.args)
            return _r(n.fn, plain=True) + _paren(inner)
        raise TypeError(n)

    return go(node)
