"""
The LaTeX used in the chapters, turned into real equations: OMML for Word, editable there, and plain runs with
italics, subscripts and superscripts for formulas inside a sentence or a table, where the line has to be able to break.

Only the commands the chapters use are supported. An unknown one is an error, so that it can't end up in the printed note.
"""

from __future__ import annotations

import re
from xml.sax.saxutils import escape

OPERATORS = {
    "cdot": "·", "times": "×", "le": "≤", "ge": "≥", "approx": "≈", "in": "∈",
}
SYMBOLS = {"alpha": "α", "beta": "β", "Delta": "Δ"}
SPACES = {"qquad": "\u2003\u2003", "quad": "\u2003", ";": "\u2005", ",": "\u2009"}
FUNCTIONS = {"max", "min", "log"}
ACCENTS = {"bar": "\u0304", "hat": "\u0302"}

TOKEN = re.compile(r"\\[A-Za-z]+|\\.|\d+(?:,\d+)?|\s+|.", re.S)

# A node is a tuple: (kind, ...). Kinds: row, var, text, num, op, fn, space, frac, sqrt, script, sum, accent, fence, cases.


class _Parser:
    def __init__(self, source: str):
        self.source = source
        self.tokens = [t for t in TOKEN.findall(source) if not t.isspace()]
        # Spaces matter only inside \text{…}, so that is taken from the source with its spaces.
        self.texts = iter(re.findall(r"\\(?:text|mathrm)\{([^}]*)\}", source))
        self.pos = 0

    def error(self, what: str) -> ValueError:
        return ValueError(f"{what} in the formula: {self.source}")

    def peek(self) -> str:
        return self.tokens[self.pos] if self.pos < len(self.tokens) else ""

    def take(self) -> str:
        if self.pos >= len(self.tokens):
            raise self.error("Unexpected end")
        self.pos += 1
        return self.tokens[self.pos - 1]

    def expect(self, token: str) -> None:
        if self.take() != token:
            raise self.error(f"Expected {token}")

    def row(self, *stops: str) -> tuple:
        items: list[tuple] = []
        while self.pos < len(self.tokens) and self.peek() not in stops:
            items.append(self.scripted())
        return ("row", _with_sum_bodies(items))

    def group(self) -> tuple:
        if self.peek() != "{":
            return self.atom()
        self.take()
        inner = self.row("}")
        self.expect("}")
        return inner

    def scripted(self) -> tuple:
        base = self.atom()
        sub = sup = None
        while self.peek() in ("_", "^"):
            if self.take() == "_":
                sub = self.group()
            else:
                sup = self.group()
        if base == ("op", "Σ"):
            return ("sum", sub, sup, None)
        return ("script", base, sub, sup) if sub or sup else base

    def atom(self) -> tuple:
        tok = self.take()
        if tok == "{":
            self.pos -= 1
            return self.group()
        if not tok.startswith("\\"):
            if tok[0].isdigit():
                return ("num", tok)
            if tok.isalpha():
                if not tok.isascii():
                    raise self.error(f"Text outside \\text: {tok}")
                return ("var", tok)
            return ("op", "−" if tok == "-" else tok)
        name = tok[1:]
        if name in ("text", "mathrm"):
            self.expect("{")
            while self.take() != "}":
                pass
            return ("text", next(self.texts))
        if name == "frac":
            return ("frac", self.group(), self.group())
        if name == "sqrt":
            return ("sqrt", self.group())
        if name in ACCENTS:
            return ("accent", ACCENTS[name], self.group())
        if name == "sum":
            return ("op", "Σ")
        if name == "left":
            opening = self.take()
            inner = self.row("\\right")
            self.expect("\\right")
            return ("fence", opening, self.take(), inner)
        if name == "big":
            return self.atom()
        if name == "begin":
            return self.cases()
        if name == "dots":
            return ("op", "…")
        if name in "{}%":
            return ("op", name)
        if name in SPACES:
            return ("space", SPACES[name])
        if name in OPERATORS:
            return ("op", OPERATORS[name])
        if name in SYMBOLS:
            return ("var", SYMBOLS[name])
        if name in FUNCTIONS:
            return ("fn", name)
        raise self.error(f"Unsupported command {tok}")

    def environment(self) -> None:
        for tok in "{cases}":
            self.expect(tok)

    def cases(self) -> tuple:
        self.environment()
        rows = [[]]
        while True:
            rows[-1].append(self.row("&", "\\\\", "\\end"))
            stop = self.take()
            if stop == "\\\\":
                rows.append([])
            elif stop == "\\end":
                self.environment()
                return ("cases", rows)


def _with_sum_bodies(items: list[tuple]) -> list[tuple]:
    """Gives each sum the factors after it: Word shows an empty box for a sum with nothing in it."""
    out: list[tuple] = []
    depth = 0
    for item in items:
        inside = out and out[-1][0] == "sum"
        ends = item[0] in ("space", "sum") or (item[0] == "op" and item[1] in "+−=≤≥,;)]")
        if inside and (depth or not ends):
            out[-1][3].append(item)
            symbol = item[1] if item[0] == "op" else item[1][1] if item[0] == "script" and item[1][0] == "op" else ""
            depth += {"(": 1, ")": -1}.get(symbol, 0)
        elif item[0] == "sum":
            out.append(("sum", item[1], item[2], []))
        else:
            out.append(item)
    return out


def parse(source: str) -> tuple:
    parser = _Parser(source)
    tree = parser.row()
    if parser.pos != len(parser.tokens):
        raise parser.error(f"Unexpected {parser.peek()}")
    return tree


# --- Runs inside a sentence -------------------------------------------------

BINARY = set("+−=<>·×≤≥≈∈/")


def to_runs(source: str) -> list[tuple[str, bool, str]]:
    """Returns (text, italic, position), where the position is "", "sub" or "sup"."""
    runs: list[tuple[str, bool, str]] = []

    def add(text: str, italic: bool = False, position: str = "") -> None:
        if runs and runs[-1][1:] == (italic, position):
            runs[-1] = (runs[-1][0] + text, italic, position)
        else:
            runs.append((text, italic, position))

    def walk(node: tuple | None, position: str = "") -> None:
        if node is None:
            return
        kind = node[0]
        if kind == "row":
            previous = None
            for item in node[1]:
                symbol = item[1] if item[0] == "op" else ""
                sign = symbol and symbol in "+−" and (previous is None or (previous[0] == "op" and previous[1] in "([=;,·"))
                if symbol in BINARY and symbol and not position and not sign:
                    add(f" {symbol} ")
                elif symbol and symbol in ",;" and not position:
                    add(f"{symbol} ")
                else:
                    if previous and previous[0] in ("num", "fn") and item[0] in ("var", "fn") and not position:
                        add("\u00a0" if item[0] == "var" and previous[0] == "fn" else "")
                    if item[0] == "fn" and previous and previous[0] == "var":
                        add("\u00a0")
                    walk(item, position)
                previous = item
        elif kind == "var":
            add(node[1], True, position)
        elif kind in ("text", "num", "op", "fn", "space"):
            add(node[1], False, position)
        elif kind == "accent":
            add(node[2][1][0][1] + node[1], True, position)
        elif kind == "script":
            walk(node[1], position)
            walk(node[2], "sub")
            walk(node[3], "sup")
        elif kind == "sum" and node[1] is None and node[2] is None:
            add("Σ\u00a0", False, position)
            walk(("row", node[3]), position)
        else:
            raise ValueError(f"A formula with {kind} needs a line of its own: {source}")

    walk(parse(source))
    return runs


# --- Word (OMML) ------------------------------------------------------------

_WORD_FONT = '<w:rFonts w:ascii="Cambria Math" w:hAnsi="Cambria Math"/><w:sz w:val="24"/><w:szCs w:val="24"/>'


def to_omml(source: str) -> str:
    control = f"<m:ctrlPr><w:rPr>{_WORD_FONT}</w:rPr></m:ctrlPr>"

    def run(text: str, upright: bool) -> str:
        style = "<m:rPr><m:nor/></m:rPr>" if upright else ""
        return f'<m:r>{style}<w:rPr>{_WORD_FONT}</w:rPr><m:t xml:space="preserve">{escape(text)}</m:t></m:r>'

    def walk(node: tuple | None) -> str:
        if node is None:
            return ""
        kind = node[0]
        if kind == "row":
            return "".join(walk(item) for item in node[1])
        if kind in ("var", "num", "op"):
            return run(node[1], False)
        if kind in ("text", "space"):
            return run(node[1], True)
        if kind == "fn":
            return run(node[1] + "\u2009", True)
        if kind == "frac":
            return f"<m:f><m:fPr>{control}</m:fPr><m:num>{walk(node[1])}</m:num><m:den>{walk(node[2])}</m:den></m:f>"
        if kind == "sqrt":
            return f'<m:rad><m:radPr><m:degHide m:val="1"/>{control}</m:radPr><m:deg/><m:e>{walk(node[1])}</m:e></m:rad>'
        if kind == "accent":
            if node[1] == ACCENTS["bar"]:
                return f'<m:bar><m:barPr><m:pos m:val="top"/>{control}</m:barPr><m:e>{walk(node[2])}</m:e></m:bar>'
            return f'<m:acc><m:accPr><m:chr m:val="{node[1]}"/>{control}</m:accPr><m:e>{walk(node[2])}</m:e></m:acc>'
        if kind == "script":
            base, sub, sup = walk(node[1]), walk(node[2]), walk(node[3])
            tag = "sSubSup" if sub and sup else "sSub" if sub else "sSup"
            return (
                f"<m:{tag}><m:{tag}Pr>{control}</m:{tag}Pr><m:e>{base}</m:e>"
                + (f"<m:sub>{sub}</m:sub>" if sub else "") + (f"<m:sup>{sup}</m:sup>" if sup else "") + f"</m:{tag}>"
            )
        if kind == "sum":
            hidden = "".join(f'<m:{side}Hide m:val="1"/>' for side, part in (("sub", node[1]), ("sup", node[2])) if part is None)
            return (
                f'<m:nary><m:naryPr><m:chr m:val="∑"/><m:limLoc m:val="undOvr"/>{hidden}{control}</m:naryPr>'
                f"<m:sub>{walk(node[1])}</m:sub><m:sup>{walk(node[2])}</m:sup><m:e>{walk(('row', node[3]))}</m:e></m:nary>"
            )
        if kind == "fence":
            return (
                f'<m:d><m:dPr><m:begChr m:val="{node[1]}"/><m:endChr m:val="{node[2]}"/>{control}</m:dPr>'
                f"<m:e>{walk(node[3])}</m:e></m:d>"
            )
        if kind == "cases":
            lines = "".join("<m:mr>" + "".join(f"<m:e>{walk(cell)}</m:e>" for cell in line) + "</m:mr>" for line in node[1])
            columns = len(node[1][0])
            return (
                f'<m:d><m:dPr><m:begChr m:val="{{"/><m:endChr m:val=""/>{control}</m:dPr><m:e><m:m><m:mPr><m:mcs><m:mc><m:mcPr>'
                f'<m:count m:val="{columns}"/><m:mcJc m:val="left"/></m:mcPr></m:mc></m:mcs>{control}</m:mPr>{lines}</m:m></m:e></m:d>'
            )
        raise ValueError(kind)

    return f"<m:oMath>{walk(parse(source))}</m:oMath>"
