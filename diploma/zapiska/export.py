#!/usr/bin/env python3
"""
Build formatted .docx and .pdf outputs for the Plate diploma thesis
from the Markdown chapters in diploma/zapiska/.

Zero external Python dependencies: writes native OOXML (.docx) directly
and renders print-ready A4 PDF via headless Chromium when available.
"""

from __future__ import annotations

import argparse
import base64
import glob
import html
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from xml.sax.saxutils import escape as xml_escape

ZAPISKA_DIR = Path(__file__).resolve().parent
DIPLOMA_DIR = ZAPISKA_DIR.parent
DEFAULT_OUT_DIR = DIPLOMA_DIR / "dist"

CHAPTER_ORDER = [
    "00-uvod.md",
    "01-glava-parva.md",
    "02-glava-vtora.md",
    "03-glava-treta.md",
    "04-zaklyuchenie.md",
    "05-literatura.md",
    "06-prilozheniya.md",
]

W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
R_NS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
WP_NS = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
A_NS = "http://schemas.openxmlformats.org/drawingml/2006/main"
PIC_NS = "http://schemas.openxmlformats.org/drawingml/2006/picture"


# --- Math LaTeX -> crisp Unicode conversion ---------------------------------

SUB_MAP = str.maketrans("0123456789+-=()aeijkmntxy", "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎ₐₑᵢⱼₖₘₙₜₓᵧ")
SUP_MAP = str.maketrans("0123456789+-=()in", "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁱⁿ")

LATEX_SYMBOLS = [
    (r"\\text\{([^}]*)\}", r"\1"),
    (r"\\mathrm\{([^}]*)\}", r"\1"),
    (r"\\bar\{x\}", "x̄"),
    (r"\\bar\{y\}", "ȳ"),
    (r"\\bar\{E\}", "Ē"),
    (r"\\hat\{y\}", "ŷ"),
    (r"\\sum_\{([^}]*)\}\^\{([^}]*)\}", lambda m: f"Σ({m.group(1)}..{m.group(2)})"),
    (r"\\sum_\{([^}]*)\}", lambda m: f"Σ({m.group(1)})"),
    (r"\\sum", "Σ"),
    (r"\\alpha", "α"),
    (r"\\beta", "β"),
    (r"\\Delta", "Δ"),
    (r"\\cdot", "·"),
    (r"\\times", "×"),
    (r"\\le", "≤"),
    (r"\\ge", "≥"),
    (r"\\approx", "≈"),
    (r"\\in", "∈"),
    (r"\\dots", "…"),
    (r"\\qquad", "   "),
    (r"\\quad", "  "),
    (r"\\;", " "),
    (r"\\%", "%"),
    (r"\\left", ""),
    (r"\\right", ""),
    (r"\\big", ""),
    (r"\\\{", "{"),
    (r"\\\}", "}"),
]


def _read_braced(s: str, start: int) -> tuple[str, int] | None:
    if start >= len(s) or s[start] != "{":
        return None
    depth = 0
    for idx in range(start, len(s)):
        if s[idx] == "{":
            depth += 1
        elif s[idx] == "}":
            depth -= 1
            if depth == 0:
                return s[start + 1 : idx], idx + 1
    return None


def _replace_fracs(expr: str) -> str:
    while "\\frac{" in expr:
        pos = expr.find("\\frac{")
        num = _read_braced(expr, pos + 5)
        if not num:
            break
        den = _read_braced(expr, num[1])
        if not den:
            break
        n_txt, d_txt = _replace_fracs(num[0]).strip(), _replace_fracs(den[0]).strip()
        n_wrap = f"({n_txt})" if any(op in n_txt for op in (" + ", " - ", " − ", " ")) else n_txt
        d_wrap = f"({d_txt})" if any(op in d_txt for op in (" + ", " - ", " − ", " ")) else d_txt
        expr = expr[:pos] + f"{n_wrap} / {d_wrap}" + expr[den[1] :]
    return expr


def _replace_sqrt(expr: str) -> str:
    while "\\sqrt{" in expr:
        pos = expr.find("\\sqrt{")
        arg = _read_braced(expr, pos + 5)
        if not arg:
            break
        inner = _replace_sqrt(arg[0]).strip()
        expr = expr[:pos] + f"√({inner})" + expr[arg[1] :]
    return expr


def latex_to_unicode(expr: str) -> str:
    s = expr.strip()
    if "\\begin{cases}" in s:
        inner = re.sub(r"\\begin\{cases\}|\\end\{cases\}", "", s)
        parts = [p.strip().replace("&", " ") for p in inner.split(r"\\") if p.strip()]
        s = "{ " + " ;  ".join(parts) + " }"
    for pat, repl in LATEX_SYMBOLS:
        s = re.sub(pat, repl, s)
    s = _replace_fracs(s)
    s = _replace_sqrt(s)
    # Superscripts & subscripts
    s = re.sub(r"\^\{([^}]+)\}", lambda m: m.group(1).translate(SUP_MAP) if all(c in "0123456789+-=()in" for c in m.group(1)) else f"^({m.group(1)})", s)
    s = re.sub(r"\^([0-9in])", lambda m: m.group(1).translate(SUP_MAP), s)
    s = re.sub(r"_\{([^}]+)\}", lambda m: m.group(1).translate(SUB_MAP) if all(c in "0123456789+-=()aeijkmntxy" for c in m.group(1)) else f"_{m.group(1)}", s)
    s = re.sub(r"_([0-9aeijkmntxy])", lambda m: m.group(1).translate(SUB_MAP), s)
    s = s.replace("\\max", "max").replace(" - ", " − ")
    s = re.sub(r"\s{2,}", "  ", s)
    return s.strip()


# --- Markdown parser into structured blocks ---------------------------------

@dataclass
class Block:
    kind: str  # h1, h2, h3, p, bullet, numlist, table_label, table_title, table, html_table, formula, figure, caption, code
    text: str = ""
    rows: list[list[str]] = field(default_factory=list)
    meta: dict = field(default_factory=dict)


@dataclass
class DocumentData:
    blocks: list[Block] = field(default_factory=list)
    footnotes: list[str] = field(default_factory=list)  # 1-indexed via list index + 1


# The reminder in the introduction that stands for the statement about the tools used. It is replaced by "toolsStatement"
# from the title page config, because the statement is for the printed note and not for the repository.
TOOLS_REMINDER = re.compile(r"\*\(Бележка преди печат:.*?\)\*", re.S)


def parse_chapters(paths: list[Path], tools_statement: str = "") -> DocumentData:
    doc = DocumentData()

    for path in paths:
        raw = path.read_text(encoding="utf-8")
        if tools_statement:
            raw = TOOLS_REMINDER.sub(lambda _: tools_statement, raw)
        # Extract chapter-local footnotes
        local_fn: dict[str, str] = {}
        body = raw
        fn_split = re.split(r"(?m)^## Бележки под линия\s*$", raw, maxsplit=1)
        if len(fn_split) == 2:
            body, fn_part = fn_split
            for line in fn_part.splitlines():
                m = re.match(r"^\[\^(\d+)\]:\s*(.+)$", line.strip())
                if m:
                    local_fn[m.group(1)] = m.group(2).strip()

        # Remap footnote markers [^k] in body to global sequential numbers
        local_to_global: dict[str, int] = {}

        def remap_fn(match: re.Match) -> str:
            key = match.group(1)
            if key not in local_to_global:
                text = local_fn.get(key, f"Бележка {key}")
                doc.footnotes.append(text)
                local_to_global[key] = len(doc.footnotes)
            return f"[[FN:{local_to_global[key]}]]"

        body = re.sub(r"\[\^(\d+)\]", remap_fn, body)

        lines = body.splitlines()
        i = 0
        n = len(lines)
        while i < n:
            line = lines[i]
            stripped = line.strip()

            if not stripped or stripped == "---":
                i += 1
                continue

            # Headings
            if stripped.startswith("# "):
                h1_text = stripped[2:].strip()
                app_m = re.match(r"^(ПРИЛОЖЕНИЕ\s+\d+)\.\s*(.+)$", h1_text)
                if app_m:
                    doc.blocks.append(Block("appendix", app_m.group(2).strip(), meta={"label": app_m.group(1)}))
                else:
                    doc.blocks.append(Block("h1", h1_text))
                i += 1
                continue
            if stripped.startswith("## "):
                doc.blocks.append(Block("h2", stripped[3:].strip()))
                i += 1
                continue
            if stripped.startswith("### "):
                doc.blocks.append(Block("h3", stripped[4:].strip()))
                i += 1
                continue

            # Display formula $$ ... \tag{N} $$
            if stripped.startswith("$$"):
                formula_lines = [stripped]
                if not (stripped.endswith("$$") and len(stripped) > 2):
                    i += 1
                    while i < n:
                        formula_lines.append(lines[i])
                        if lines[i].strip().endswith("$$"):
                            break
                        i += 1
                raw_formula = " ".join(formula_lines).strip()
                raw_formula = raw_formula.removeprefix("$$").removesuffix("$$").strip()
                tag = ""
                tm = re.search(r"\\tag\{([^}]+)\}", raw_formula)
                if tm:
                    tag = tm.group(1).strip()
                    raw_formula = re.sub(r"\\tag\{[^}]+\}", "", raw_formula).strip()
                doc.blocks.append(Block("formula", latex_to_unicode(raw_formula), meta={"tag": tag}))
                i += 1
                continue

            # Fenced code block
            if stripped.startswith("```"):
                code_lines = []
                i += 1
                while i < n and not lines[i].strip().startswith("```"):
                    code_lines.append(lines[i])
                    i += 1
                doc.blocks.append(Block("code", "\n".join(code_lines)))
                i += 1
                continue

            # HTML table (e.g. Table 4 side-by-side code comparison)
            if stripped.startswith("<table>"):
                html_lines = [line]
                while i + 1 < n and "</table>" not in lines[i]:
                    i += 1
                    html_lines.append(lines[i])
                tbl_html = "\n".join(html_lines)
                headers = [html.unescape(re.sub(r"<[^>]+>", "", h)).strip() for h in re.findall(r"<th>(.*?)</th>", tbl_html, flags=re.S)]
                cells = [html.unescape(re.sub(r"<[^>]+>", "", c)).strip() for c in re.findall(r"<td>(.*?)</td>", tbl_html, flags=re.S)]
                doc.blocks.append(Block("html_table", rows=[headers, cells]))
                i += 1
                continue

            # Table label (**Таблица N**) followed by table title (**...**)
            if re.match(r"^\*\*Таблица\s+\d+\*\*$", stripped):
                doc.blocks.append(Block("table_label", stripped.strip("*")))
                i += 1
                if i < n and lines[i].strip().startswith("**") and lines[i].strip().endswith("**"):
                    doc.blocks.append(Block("table_title", lines[i].strip().strip("*")))
                    i += 1
                continue

            # Markdown pipe table
            if stripped.startswith("|") and i + 1 < n and re.match(r"^\|[\s:|\-]+\|$", lines[i + 1].strip()):
                rows = []
                header = [c.strip() for c in stripped.strip("|").split("|")]
                aligns = []
                for sep in lines[i + 1].strip().strip("|").split("|"):
                    sep = sep.strip()
                    if sep.startswith(":") and sep.endswith(":"):
                        aligns.append("center")
                    elif sep.endswith(":"):
                        aligns.append("right")
                    else:
                        aligns.append("left")
                rows.append(header)
                i += 2
                while i < n and lines[i].strip().startswith("|"):
                    row = [c.strip() for c in lines[i].strip().strip("|").split("|")]
                    rows.append(row)
                    i += 1
                doc.blocks.append(Block("table", rows=rows, meta={"aligns": aligns}))
                continue

            # Image ![alt](relpath)
            img_m = re.match(r"^!\[([^\]]*)\]\(([^)]+)\)$", stripped)
            if img_m:
                alt, rel = img_m.group(1), img_m.group(2)
                resolved = (path.parent / rel).resolve()
                doc.blocks.append(Block("figure", alt, meta={"path": resolved, "rel": rel}))
                i += 1
                continue

            # Figure caption (*Фиг. N. ...*)
            if re.match(r"^\*Фиг\.\s+\d+\..+\*$", stripped):
                doc.blocks.append(Block("caption", stripped.strip("*")))
                i += 1
                continue

            # Bullet list item
            if stripped.startswith("- "):
                doc.blocks.append(Block("bullet", stripped[2:].strip()))
                i += 1
                continue

            # Numbered list item
            num_m = re.match(r"^(\d+)\.\s+(.+)$", stripped)
            if num_m:
                doc.blocks.append(Block("numlist", num_m.group(2).strip(), meta={"num": num_m.group(1)}))
                i += 1
                continue

            # Regular paragraph (merge consecutive non-special lines)
            para_lines = [stripped]
            while i + 1 < n:
                nxt = lines[i + 1].strip()
                if (
                    not nxt
                    or nxt == "---"
                    or nxt.startswith(("#", "- ", "|", "$$", "```", "![", "<table>", "**Таблица "))
                    or re.match(r"^\d+\.\s+", nxt)
                    or re.match(r"^\*Фиг\.\s+\d+\.", nxt)
                ):
                    break
                para_lines.append(nxt)
                i += 1
            doc.blocks.append(Block("p", " ".join(para_lines)))
            i += 1

    return doc


# --- Inline tokenizer (bold, italic, code, inline math, footnote) -----------

TOKEN_RE = re.compile(
    r"(\[\[FN:\d+\]\]|\*\*[^*]+\*\*|\*[^*]+\*|`[^`]+`|\$[^$]+\$)"
)


def tokenize_inline(text: str) -> list[tuple[str, str]]:
    tokens: list[tuple[str, str]] = []
    pos = 0
    for m in TOKEN_RE.finditer(text):
        if m.start() > pos:
            tokens.append(("text", text[pos:m.start()]))
        tok = m.group(0)
        if tok.startswith("[[FN:"):
            tokens.append(("fn", tok[5:-2]))
        elif tok.startswith("**"):
            tokens.append(("bold", tok[2:-2]))
        elif tok.startswith("*"):
            tokens.append(("italic", tok[1:-1]))
        elif tok.startswith("`"):
            tokens.append(("code", tok[1:-1]))
        elif tok.startswith("$"):
            tokens.append(("math", latex_to_unicode(tok[1:-1])))
        pos = m.end()
    if pos < len(text):
        tokens.append(("text", text[pos:]))
    return tokens


# --- PNG image resolution & dimension helper --------------------------------

def resolve_figure_png(fig_path: Path) -> Path | None:
    if fig_path.suffix.lower() == ".png" and fig_path.exists():
        return fig_path
    if fig_path.suffix.lower() == ".mmd":
        rendered = fig_path.parent / "rendered" / (fig_path.stem + ".png")
        if rendered.exists():
            return rendered
    return None


def png_dimensions(png_path: Path) -> tuple[int, int]:
    data = png_path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        return (1200, 800)
    w, h = struct.unpack(">II", data[16:24])
    return (w, h)


# --- Native OOXML (.docx) writer --------------------------------------------

def cm_to_twips(cm: float) -> int:
    return int(round(cm * 566.929))


def cm_to_emu(cm: float) -> int:
    return int(round(cm * 360000))


def build_runs_xml(text: str, *, base_size: int = 24, base_bold: bool = False, base_italic: bool = False, font: str = "Times New Roman") -> str:
    out = []
    prev_was_fn = False
    for kind, val in tokenize_inline(text):
        if kind == "fn":
            if prev_was_fn:
                out.append(
                    f'<w:r><w:rPr><w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:cs="{font}"/><w:sz w:val="20"/><w:vertAlign w:val="superscript"/></w:rPr><w:t xml:space="preserve">,</w:t></w:r>'
                )
            out.append(
                f'<w:r><w:rPr><w:rStyle w:val="FootnoteReference"/><w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:cs="{font}"/><w:vertAlign w:val="superscript"/></w:rPr>'
                f'<w:footnoteReference w:id="{val}"/></w:r>'
            )
            prev_was_fn = True
            continue
        prev_was_fn = False
        bold = base_bold or (kind == "bold")
        italic = base_italic or (kind == "italic")
        r_font = "Courier New" if kind == "code" else font
        r_size = max(18, base_size - 2) if kind == "code" else base_size
        # Nested inline tokens inside bold (e.g., **текст `code`**)
        if kind == "bold" and ("`" in val or "$" in val or "[[FN:" in val):
            out.append(build_runs_xml(val, base_size=base_size, base_bold=True, base_italic=base_italic, font=font))
            continue
        rpr = f'<w:rFonts w:ascii="{r_font}" w:hAnsi="{r_font}" w:cs="{r_font}"/><w:color w:val="000000"/><w:sz w:val="{r_size}"/><w:szCs w:val="{r_size}"/>'
        if bold:
            rpr += "<w:b/><w:bCs/>"
        if italic:
            rpr += "<w:i/><w:iCs/>"
        out.append(f'<w:r><w:rPr>{rpr}</w:rPr><w:t xml:space="preserve">{xml_escape(val)}</w:t></w:r>')
    return "".join(out)


def build_docx(doc: DocumentData, title_cfg: dict, out_docx: Path) -> None:
    media_files: list[tuple[str, bytes]] = []  # (filename_in_media, bytes)
    rel_entries: list[tuple[str, str, str]] = []  # (rId, type, target)
    next_rid = 10
    next_docpr = 1

    def add_image(png_path: Path) -> tuple[str, int, int]:
        nonlocal next_rid
        rid = f"rId{next_rid}"
        next_rid += 1
        media_name = f"image{next_rid}.png"
        media_files.append((media_name, png_path.read_bytes()))
        rel_entries.append((rid, "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", f"media/{media_name}"))
        w_px, h_px = png_dimensions(png_path)
        max_w_cm, max_h_cm = 14.5, 17.5
        # Scale proportionally to fit page content box (15 cm wide)
        aspect = h_px / max(1, w_px)
        w_cm = min(max_w_cm, max(7.5, w_px / 96.0 * 2.54))
        h_cm = w_cm * aspect
        if h_cm > max_h_cm:
            h_cm = max_h_cm
            w_cm = h_cm / max(0.01, aspect)
        return rid, cm_to_emu(w_cm), cm_to_emu(h_cm)

    body_parts: list[str] = []

    # ---- SECTION 1: Exact Title Page (matching Приложение 1 PDF) ----
    def tp_para(text: str, *, size_pt: float = 12, bold: bool = False, align: str = "center", space_before: int = 0, space_after: int = 0, indent_cm: float = 0.0) -> str:
        sz = int(round(size_pt * 2))
        ind = f'<w:ind w:left="{cm_to_twips(indent_cm)}"/>' if indent_cm > 0 else ""
        rpr = f'<w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:color w:val="000000"/><w:sz w:val="{sz}"/><w:szCs w:val="{sz}"/>'
        if bold:
            rpr += "<w:b/><w:bCs/>"
        return (
            f'<w:p><w:pPr><w:jc w:val="{align}"/><w:spacing w:before="{space_before}" w:after="{space_after}" w:line="300" w:lineRule="auto"/>{ind}</w:pPr>'
            f'<w:r><w:rPr>{rpr}</w:rPr><w:t xml:space="preserve">{xml_escape(text)}</w:t></w:r></w:p>'
        )

    body_parts.append(tp_para(title_cfg["school"].upper(), size_pt=13.5, bold=True, space_before=240, space_after=180))
    body_parts.append(tp_para(title_cfg["city"], size_pt=12, space_after=1400))
    body_parts.append(tp_para("ДИПЛОМЕН ПРОЕКТ", size_pt=24, bold=True, space_after=180))
    body_parts.append(tp_para("за придобиване на трета степен на професионална квалификация", size_pt=12, space_after=60))
    body_parts.append(tp_para("по професия код 481030 „Приложен програмист“", size_pt=12, space_after=60))
    body_parts.append(tp_para("специалност код 4810301 „Приложно програмиране“", size_pt=12, space_after=900))
    body_parts.append(tp_para("Тема:", size_pt=13, bold=True, space_after=120))
    body_parts.append(tp_para("СИСТЕМА ЗА ПРОСЛЕДЯВАНЕ НА ТРЕНИРОВКИ И ХРАНЕНЕ С ИНТЕЛИГЕНТЕН АНАЛИЗ", size_pt=14, bold=True, space_after=2100))
    body_parts.append(tp_para(f'Ученик: {title_cfg["student"]}', size_pt=12, align="left", indent_cm=0.8, space_after=160))
    body_parts.append(tp_para(f'Ръководител-консултант: {title_cfg["supervisor"]}', size_pt=12, align="left", indent_cm=0.8, space_after=2200))
    body_parts.append(tp_para(title_cfg["city"], size_pt=12, space_after=40))
    body_parts.append(tp_para(title_cfg["year"], size_pt=12, space_after=0))

    # Section break after Title Page (border ONLY on section 1, no page number)
    body_parts.append(
        '<w:p><w:pPr><w:sectPr>'
        '<w:pgSz w:w="11906" w:h="16838"/>'
        f'<w:pgMar w:top="{cm_to_twips(2.5)}" w:right="{cm_to_twips(2.5)}" w:bottom="{cm_to_twips(2.5)}" w:left="{cm_to_twips(3.5)}" w:header="708" w:footer="708" w:gutter="0"/>'
        '<w:pgBorders w:offsetFrom="text">'
        '<w:top w:val="single" w:sz="8" w:space="18" w:color="000000"/>'
        '<w:left w:val="single" w:sz="8" w:space="18" w:color="000000"/>'
        '<w:bottom w:val="single" w:sz="8" w:space="18" w:color="000000"/>'
        '<w:right w:val="single" w:sz="8" w:space="18" w:color="000000"/>'
        '</w:pgBorders>'
        '</w:sectPr></w:pPr></w:p>'
    )

    # ---- SECTION 2: Automatic Table of Contents (no page number) ----
    body_parts.append(
        '<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="0" w:after="240" w:line="360" w:lineRule="auto"/></w:pPr>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:b/><w:bCs/><w:color w:val="000000"/><w:sz w:val="28"/><w:szCs w:val="28"/></w:rPr>'
        '<w:t>СЪДЪРЖАНИЕ</w:t></w:r></w:p>'
    )
    body_parts.append(
        '<w:p><w:pPr><w:spacing w:before="0" w:after="120" w:line="360" w:lineRule="auto"/></w:pPr>'
        '<w:r><w:fldChar w:fldCharType="begin"/></w:r>'
        '<w:r><w:instrText xml:space="preserve"> TOC \\o "1-3" \\h \\z \\u </w:instrText></w:r>'
        '<w:r><w:fldChar w:fldCharType="separate"/></w:r>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:i/><w:sz w:val="22"/></w:rPr>'
        '<w:t>Актуализирайте полето в Word (десен бутон → Update Field), за да се попълнят номерата на страниците.</w:t></w:r>'
        '<w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>'
    )
    body_parts.append(
        '<w:p><w:pPr><w:sectPr>'
        '<w:pgSz w:w="11906" w:h="16838"/>'
        f'<w:pgMar w:top="{cm_to_twips(2.5)}" w:right="{cm_to_twips(2.5)}" w:bottom="{cm_to_twips(2.5)}" w:left="{cm_to_twips(3.5)}" w:header="708" w:footer="708" w:gutter="0"/>'
        '</w:sectPr></w:pPr></w:p>'
    )

    # ---- SECTION 3: Chapters & Content (numbered starting from 1) ----
    first_h1 = True
    for blk in doc.blocks:
        if blk.kind == "h1":
            pb = "" if first_h1 else "<w:pageBreakBefore/>"
            first_h1 = False
            body_parts.append(
                f'<w:p><w:pPr><w:pStyle w:val="Heading1"/>{pb}<w:jc w:val="center"/><w:spacing w:before="0" w:after="240" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text.upper(), base_size=28, base_bold=True)}</w:p>'
            )
        elif blk.kind == "appendix":
            pb = "" if first_h1 else "<w:pageBreakBefore/>"
            first_h1 = False
            label = blk.meta.get("label", "ПРИЛОЖЕНИЕ")
            body_parts.append(
                f'<w:p><w:pPr>{pb}<w:jc w:val="right"/><w:keepNext/><w:spacing w:before="0" w:after="60" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(label, base_size=24, base_bold=True)}</w:p>'
            )
            body_parts.append(
                '<w:p><w:pPr><w:pStyle w:val="Heading1"/><w:jc w:val="center"/><w:spacing w:before="0" w:after="200" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text.upper(), base_size=28, base_bold=True)}</w:p>'
            )
        elif blk.kind == "h2":
            body_parts.append(
                '<w:p><w:pPr><w:pStyle w:val="Heading2"/><w:keepNext/><w:spacing w:before="280" w:after="120" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text, base_size=28, base_bold=True)}</w:p>'
            )
        elif blk.kind == "h3":
            body_parts.append(
                '<w:p><w:pPr><w:pStyle w:val="Heading3"/><w:keepNext/><w:spacing w:before="200" w:after="80" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text, base_size=24, base_bold=True)}</w:p>'
            )
        elif blk.kind == "p":
            body_parts.append(
                f'<w:p><w:pPr><w:jc w:val="both"/><w:ind w:firstLine="{cm_to_twips(1.25)}"/><w:spacing w:before="0" w:after="120" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text)}</w:p>'
            )
        elif blk.kind == "bullet":
            body_parts.append(
                f'<w:p><w:pPr><w:jc w:val="both"/><w:ind w:left="{cm_to_twips(1.25)}" w:hanging="{cm_to_twips(0.5)}"/><w:spacing w:before="0" w:after="80" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml("•  " + blk.text)}</w:p>'
            )
        elif blk.kind == "numlist":
            num = blk.meta.get("num", "1")
            body_parts.append(
                f'<w:p><w:pPr><w:jc w:val="both"/><w:ind w:left="{cm_to_twips(1.25)}" w:hanging="{cm_to_twips(0.6)}"/><w:spacing w:before="0" w:after="80" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(f"{num}. " + blk.text)}</w:p>'
            )
        elif blk.kind == "table_label":
            body_parts.append(
                '<w:p><w:pPr><w:jc w:val="right"/><w:keepNext/><w:spacing w:before="200" w:after="40" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text, base_size=24, base_bold=True)}</w:p>'
            )
        elif blk.kind == "table_title":
            body_parts.append(
                '<w:p><w:pPr><w:jc w:val="center"/><w:keepNext/><w:spacing w:before="0" w:after="100" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text, base_size=24, base_bold=True)}</w:p>'
            )
        elif blk.kind == "table":
            aligns = blk.meta.get("aligns", [])
            ncols = len(blk.rows[0]) if blk.rows else 1
            col_w = int(8504 / max(1, ncols))  # ~15 cm content width in twips
            tbl_xml = [
                '<w:tbl><w:tblPr>'
                '<w:tblW w:w="8504" w:type="dxa"/>'
                '<w:tblBorders>'
                '<w:top w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:left w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:bottom w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:right w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:insideH w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:insideV w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '</w:tblBorders>'
                '<w:tblCellMar><w:top w:w="60" w:type="dxa"/><w:left w:w="90" w:type="dxa"/><w:bottom w:w="60" w:type="dxa"/><w:right w:w="90" w:type="dxa"/></w:tblCellMar>'
                '</w:tblPr>'
            ]
            for r_idx, row in enumerate(blk.rows):
                is_hdr = r_idx == 0
                tr_pr = "<w:trPr><w:cantSplit/>" + ("<w:tblHeader/>" if is_hdr else "") + "</w:trPr>"
                row_xml = [f"<w:tr>{tr_pr}"]
                for c_idx in range(ncols):
                    cell_txt = row[c_idx] if c_idx < len(row) else ""
                    jc = "center" if is_hdr else (aligns[c_idx] if c_idx < len(aligns) else "left")
                    shd = '<w:shd w:val="clear" w:color="auto" w:fill="DCE6F1"/>' if is_hdr else ""
                    cell_size = 20 if ncols >= 6 else 22
                    row_xml.append(
                        f'<w:tc><w:tcPr><w:tcW w:w="{col_w}" w:type="dxa"/>{shd}</w:tcPr>'
                        f'<w:p><w:pPr><w:jc w:val="{jc}"/><w:spacing w:before="0" w:after="0" w:line="260" w:lineRule="auto"/></w:pPr>'
                        f'{build_runs_xml(cell_txt, base_size=cell_size, base_bold=is_hdr)}</w:p></w:tc>'
                    )
                row_xml.append("</w:tr>")
                tbl_xml.append("".join(row_xml))
            tbl_xml.append("</w:tbl>")
            body_parts.append("".join(tbl_xml))
            body_parts.append('<w:p><w:pPr><w:spacing w:before="0" w:after="100" w:line="240" w:lineRule="auto"/></w:pPr></w:p>')
        elif blk.kind == "html_table":
            headers, cells = blk.rows[0], blk.rows[1]
            ncols = max(1, len(headers))
            col_w = int(8504 / ncols)
            tbl_xml = [
                '<w:tbl><w:tblPr><w:tblW w:w="8504" w:type="dxa"/>'
                '<w:tblBorders>'
                '<w:top w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:left w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:bottom w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:right w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:insideH w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '<w:insideV w:val="single" w:sz="4" w:space="0" w:color="000000"/>'
                '</w:tblBorders>'
                '<w:tblCellMar><w:top w:w="70" w:type="dxa"/><w:left w:w="100" w:type="dxa"/><w:bottom w:w="70" w:type="dxa"/><w:right w:w="100" w:type="dxa"/></w:tblCellMar>'
                '</w:tblPr>'
            ]
            # Header
            hdr_xml = ['<w:tr><w:trPr><w:cantSplit/><w:tblHeader/></w:trPr>']
            for h_txt in headers:
                hdr_xml.append(
                    f'<w:tc><w:tcPr><w:tcW w:w="{col_w}" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="DCE6F1"/></w:tcPr>'
                    f'<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="0" w:after="0" w:line="260" w:lineRule="auto"/></w:pPr>'
                    f'{build_runs_xml(h_txt, base_size=22, base_bold=True)}</w:p></w:tc>'
                )
            hdr_xml.append("</w:tr>")
            tbl_xml.append("".join(hdr_xml))
            # Code row
            code_row = ['<w:tr><w:trPr><w:cantSplit/></w:trPr>']
            for c_txt in cells:
                paras = []
                for cline in c_txt.splitlines():
                    paras.append(
                        '<w:p><w:pPr><w:jc w:val="left"/><w:spacing w:before="0" w:after="0" w:line="240" w:lineRule="auto"/></w:pPr>'
                        '<w:r><w:rPr><w:rFonts w:ascii="Courier New" w:hAnsi="Courier New" w:cs="Courier New"/><w:color w:val="000000"/><w:sz w:val="18"/><w:szCs w:val="18"/></w:rPr>'
                        f'<w:t xml:space="preserve">{xml_escape(cline)}</w:t></w:r></w:p>'
                    )
                code_row.append(
                    f'<w:tc><w:tcPr><w:tcW w:w="{col_w}" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="F7F7F7"/></w:tcPr>{"".join(paras)}</w:tc>'
                )
            code_row.append("</w:tr></w:tbl>")
            tbl_xml.append("".join(code_row))
            body_parts.append("".join(tbl_xml))
            body_parts.append('<w:p><w:pPr><w:spacing w:before="0" w:after="100" w:line="240" w:lineRule="auto"/></w:pPr></w:p>')
        elif blk.kind == "formula":
            tag = f"({blk.meta['tag']})" if blk.meta.get("tag") else ""
            body_parts.append(
                '<w:tbl><w:tblPr><w:tblW w:w="8504" w:type="dxa"/>'
                '<w:tblBorders><w:top w:val="none"/><w:left w:val="none"/><w:bottom w:val="none"/><w:right w:val="none"/><w:insideH w:val="none"/><w:insideV w:val="none"/></w:tblBorders>'
                '</w:tblPr><w:tr><w:trPr><w:cantSplit/></w:trPr>'
                '<w:tc><w:tcPr><w:tcW w:w="900" w:type="dxa"/></w:tcPr><w:p/></w:tc>'
                '<w:tc><w:tcPr><w:tcW w:w="6704" w:type="dxa"/></w:tcPr>'
                '<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="80" w:after="80" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:i/><w:color w:val="000000"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr>'
                f'<w:t xml:space="preserve">{xml_escape(blk.text)}</w:t></w:r></w:p></w:tc>'
                '<w:tc><w:tcPr><w:tcW w:w="900" w:type="dxa"/></w:tcPr>'
                '<w:p><w:pPr><w:jc w:val="right"/><w:spacing w:before="80" w:after="80" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:color w:val="000000"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr>'
                f'<w:t>{xml_escape(tag)}</w:t></w:r></w:p></w:tc>'
                '</w:tr></w:tbl>'
            )
        elif blk.kind == "code":
            paras = []
            for cline in blk.text.splitlines():
                paras.append(
                    '<w:p><w:pPr><w:jc w:val="left"/><w:spacing w:before="0" w:after="0" w:line="240" w:lineRule="auto"/></w:pPr>'
                    '<w:r><w:rPr><w:rFonts w:ascii="Courier New" w:hAnsi="Courier New" w:cs="Courier New"/><w:color w:val="000000"/><w:sz w:val="20"/><w:szCs w:val="20"/></w:rPr>'
                    f'<w:t xml:space="preserve">{xml_escape(cline)}</w:t></w:r></w:p>'
                )
            body_parts.append(
                '<w:tbl><w:tblPr><w:tblW w:w="8504" w:type="dxa"/>'
                '<w:tblBorders><w:top w:val="single" w:sz="4" w:color="CCCCCC"/><w:left w:val="single" w:sz="4" w:color="CCCCCC"/><w:bottom w:val="single" w:sz="4" w:color="CCCCCC"/><w:right w:val="single" w:sz="4" w:color="CCCCCC"/></w:tblBorders>'
                '<w:tblCellMar><w:top w:w="80" w:type="dxa"/><w:left w:w="120" w:type="dxa"/><w:bottom w:w="80" w:type="dxa"/><w:right w:w="120" w:type="dxa"/></w:tblCellMar>'
                '</w:tblPr><w:tr><w:tc><w:tcPr><w:tcW w:w="8504" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="F4F4F4"/></w:tcPr>'
                + "".join(paras)
                + "</w:tc></w:tr></w:tbl>"
            )
        elif blk.kind == "figure":
            png_path = resolve_figure_png(blk.meta["path"])
            if png_path is not None:
                rid, cx, cy = add_image(png_path)
                docpr_id = next_docpr
                next_docpr += 1
                body_parts.append(
                    '<w:p><w:pPr><w:jc w:val="center"/><w:keepNext/><w:spacing w:before="160" w:after="60" w:line="240" w:lineRule="auto"/></w:pPr>'
                    f'<w:r><w:drawing><wp:inline distT="0" distB="0" distL="0" distR="0">'
                    f'<wp:extent cx="{cx}" cy="{cy}"/>'
                    f'<wp:docPr id="{docpr_id}" name="Picture {docpr_id}"/>'
                    '<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect="1"/></wp:cNvGraphicFramePr>'
                    '<a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">'
                    f'<pic:pic><pic:nvPicPr><pic:cNvPr id="{docpr_id}" name="{xml_escape(png_path.name)}"/><pic:cNvPicPr/></pic:nvPicPr>'
                    f'<pic:blipFill><a:blip r:embed="{rid}"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>'
                    f'<pic:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></pic:spPr>'
                    '</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>'
                )
            else:
                fig_name = blk.meta["path"].name
                body_parts.append(
                    '<w:tbl><w:tblPr><w:tblW w:w="8504" w:type="dxa"/>'
                    '<w:tblBorders><w:top w:val="dashed" w:sz="4" w:color="888888"/><w:left w:val="dashed" w:sz="4" w:color="888888"/><w:bottom w:val="dashed" w:sz="4" w:color="888888"/><w:right w:val="dashed" w:sz="4" w:color="888888"/></w:tblBorders>'
                    '<w:tblCellMar><w:top w:w="180" w:type="dxa"/><w:left w:w="180" w:type="dxa"/><w:bottom w:w="180" w:type="dxa"/><w:right w:w="180" w:type="dxa"/></w:tblCellMar>'
                    '</w:tblPr><w:tr><w:tc><w:tcPr><w:tcW w:w="8504" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="FAFAFA"/></w:tcPr>'
                    '<w:p><w:pPr><w:jc w:val="center"/><w:keepNext/></w:pPr>'
                    f'{build_runs_xml(f"[Диаграма: {fig_name} – генерирайте PNG в diploma/diagrams/rendered/]", base_size=20, base_italic=True)}'
                    '</w:p></w:tc></w:tr></w:tbl>'
                )
        elif blk.kind == "caption":
            body_parts.append(
                '<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="40" w:after="180" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'{build_runs_xml(blk.text, base_size=22, base_italic=True)}</w:p>'
            )

    # Final section properties (bottom centered page numbers starting at 1)
    body_parts.append(
        '<w:sectPr>'
        '<w:footerReference w:type="default" r:id="rId3"/>'
        '<w:pgSz w:w="11906" w:h="16838"/>'
        f'<w:pgMar w:top="{cm_to_twips(2.5)}" w:right="{cm_to_twips(2.5)}" w:bottom="{cm_to_twips(2.5)}" w:left="{cm_to_twips(3.5)}" w:header="708" w:footer="708" w:gutter="0"/>'
        '<w:pgNumType w:start="1"/>'
        '</w:sectPr>'
    )

    document_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        f'<w:document xmlns:w="{W_NS}" xmlns:r="{R_NS}" xmlns:wp="{WP_NS}" xmlns:a="{A_NS}" xmlns:pic="{PIC_NS}">'
        f'<w:body>{"".join(body_parts)}</w:body></w:document>'
    )

    # Footnotes XML
    fn_items = [
        '<w:footnote w:type="separator" w:id="-1"><w:p><w:r><w:separator/></w:r></w:p></w:footnote>',
        '<w:footnote w:type="continuationSeparator" w:id="0"><w:p><w:r><w:continuationSeparator/></w:r></w:p></w:footnote>',
    ]
    for idx, fn_text in enumerate(doc.footnotes, start=1):
        fn_items.append(
            f'<w:footnote w:id="{idx}"><w:p><w:pPr><w:spacing w:before="0" w:after="40" w:line="240" w:lineRule="auto"/></w:pPr>'
            '<w:r><w:rPr><w:rStyle w:val="FootnoteReference"/><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/><w:vertAlign w:val="superscript"/></w:rPr>'
            '<w:footnoteRef/></w:r>'
            f'<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/></w:rPr><w:t xml:space="preserve"> </w:t></w:r>'
            f'{build_runs_xml(fn_text, base_size=20)}</w:p></w:footnote>'
        )
    footnotes_xml = f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:footnotes xmlns:w="{W_NS}">{"".join(fn_items)}</w:footnotes>'

    # Footer with centered PAGE field
    footer_xml = (
        f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:ftr xmlns:w="{W_NS}">'
        '<w:p><w:pPr><w:jc w:val="center"/></w:pPr>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="22"/></w:rPr><w:fldChar w:fldCharType="begin"/></w:r>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="22"/></w:rPr><w:instrText xml:space="preserve"> PAGE </w:instrText></w:r>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="22"/></w:rPr><w:fldChar w:fldCharType="separate"/></w:r>'
        '<w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="22"/></w:rPr><w:fldChar w:fldCharType="end"/></w:r>'
        '</w:p></w:ftr>'
    )

    styles_xml = (
        f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:styles xmlns:w="{W_NS}">'
        '<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="24"/><w:szCs w:val="24"/><w:lang w:val="bg-BG"/></w:rPr></w:rPrDefault></w:docDefaults>'
        '<w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style>'
        '<w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:b/><w:sz w:val="28"/></w:rPr></w:style>'
        '<w:style w:type="paragraph" w:styleId="Heading2"><w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:pPr><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:b/><w:sz w:val="28"/></w:rPr></w:style>'
        '<w:style w:type="paragraph" w:styleId="Heading3"><w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:pPr><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:b/><w:sz w:val="24"/></w:rPr></w:style>'
        '<w:style w:type="character" w:styleId="FootnoteReference"><w:name w:val="footnote reference"/><w:rPr><w:vertAlign w:val="superscript"/></w:rPr></w:style>'
        '</w:styles>'
    )

    settings_xml = (
        f'<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:settings xmlns:w="{W_NS}">'
        '<w:updateFields w:val="true"/>'
        '<w:footnotePr><w:footnote w:id="-1"/><w:footnote w:id="0"/></w:footnotePr>'
        '</w:settings>'
    )

    rels = [
        ("rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml"),
        ("rId2", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes", "footnotes.xml"),
        ("rId3", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer", "footer1.xml"),
        ("rId4", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings", "settings.xml"),
        *rel_entries,
    ]
    doc_rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        + "".join(f'<Relationship Id="{rid}" Type="{typ}" Target="{tgt}"/>' for rid, typ, tgt in rels)
        + "</Relationships>"
    )

    pkg_rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>'
        "</Relationships>"
    )

    content_types_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        '<Default Extension="png" ContentType="image/png"/>'
        '<Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>'
        '<Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>'
        '<Override PartName="/word/footnotes.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml"/>'
        '<Override PartName="/word/footer1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml"/>'
        '<Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/>'
        "</Types>"
    )

    out_docx.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(out_docx, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types_xml)
        zf.writestr("_rels/.rels", pkg_rels_xml)
        zf.writestr("word/document.xml", document_xml)
        zf.writestr("word/styles.xml", styles_xml)
        zf.writestr("word/footnotes.xml", footnotes_xml)
        zf.writestr("word/footer1.xml", footer_xml)
        zf.writestr("word/settings.xml", settings_xml)
        zf.writestr("word/_rels/document.xml.rels", doc_rels_xml)
        for name, data in media_files:
            zf.writestr(f"word/media/{name}", data)


# --- Print HTML & PDF builder -----------------------------------------------

def inline_to_html(text: str) -> str:
    out = []
    prev_was_fn = False
    for kind, val in tokenize_inline(text):
        if kind == "fn":
            sep = "<sup>,</sup>" if prev_was_fn else ""
            out.append(f"{sep}<sup>{html.escape(val)}</sup>")
            prev_was_fn = True
            continue
        prev_was_fn = False
        if kind == "bold":
            out.append(f"<strong>{inline_to_html(val)}</strong>")
        elif kind == "italic":
            out.append(f"<em>{html.escape(val)}</em>")
        elif kind == "code":
            out.append(f"<code>{html.escape(val)}</code>")
        elif kind == "math":
            out.append(f'<span class="math">{html.escape(val)}</span>')
        else:
            out.append(html.escape(val))
    return "".join(out)


def build_html(doc: DocumentData, title_cfg: dict, out_html: Path) -> None:
    toc_items = []
    for blk in doc.blocks:
        if blk.kind == "h1":
            toc_items.append(f'<div class="toc-h1">{html.escape(blk.text.upper())}</div>')
        elif blk.kind == "appendix":
            toc_items.append(f'<div class="toc-h1">{html.escape(blk.meta["label"] + ". " + blk.text.upper())}</div>')
        elif blk.kind == "h2":
            toc_items.append(f'<div class="toc-h2">{html.escape(blk.text)}</div>')

    parts = [
        f"""<!DOCTYPE html>
<html lang="bg">
<head>
<meta charset="utf-8">
<title>Дипломен проект – Plate</title>
<style>
  @page {{
    size: A4 portrait;
    margin: 2.5cm 2.5cm 2.5cm 3.5cm;
    @bottom-center {{
      content: counter(page);
      font-family: "Times New Roman", "Liberation Serif", serif;
      font-size: 11pt;
    }}
  }}
  @page front {{
    size: A4 portrait;
    margin: 2.5cm 2.5cm 2.5cm 3.5cm;
    @bottom-center {{ content: none; }}
  }}
  body {{
    font-family: "Times New Roman", "Liberation Serif", serif;
    font-size: 12pt;
    line-height: 1.5;
    color: #000;
    margin: 0;
  }}
  .title-page {{
    page: front;
    page-break-after: always;
    box-sizing: border-box;
    border: 1pt solid #000;
    width: 100%;
    height: 24.4cm;
    padding: 1.2cm 0.6cm 1cm 0.6cm;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    text-align: center;
  }}
  .tp-school {{ font-size: 13pt; font-weight: bold; text-transform: uppercase; margin-bottom: 0.4cm; }}
  .tp-city {{ font-size: 12pt; }}
  .tp-main-title {{ font-size: 24pt; font-weight: bold; text-transform: uppercase; margin-bottom: 0.3cm; }}
  .tp-qual {{ font-size: 12pt; line-height: 1.4; }}
  .tp-topic-label {{ font-size: 13pt; font-weight: bold; margin-bottom: 0.2cm; }}
  .tp-topic {{ font-size: 14pt; font-weight: bold; text-transform: uppercase; line-height: 1.35; }}
  .tp-people {{ text-align: left; padding-left: 0.8cm; font-size: 12pt; line-height: 1.8; }}
  .tp-bottom {{ font-size: 12pt; line-height: 1.4; }}
  .toc-page {{ page: front; page-break-after: always; }}
  .toc-title {{ font-size: 14pt; font-weight: bold; text-align: center; text-transform: uppercase; margin: 0 0 18pt 0; }}
  .toc-h1 {{ font-weight: bold; margin-top: 8pt; }}
  .toc-h2 {{ padding-left: 1.2cm; }}
  .content {{ counter-reset: page 1; }}
  h1 {{ font-size: 14pt; font-weight: bold; text-align: center; text-transform: uppercase; page-break-before: always; margin: 0 0 14pt 0; }}
  .content > h1:first-child {{ page-break-before: auto; }}
  h2 {{ font-size: 14pt; font-weight: bold; text-align: left; page-break-after: avoid; margin: 16pt 0 8pt 0; }}
  h3 {{ font-size: 12pt; font-weight: bold; page-break-after: avoid; margin: 12pt 0 6pt 0; }}
  p {{ text-align: justify; text-indent: 1.25cm; margin: 0 0 6pt 0; }}
  p.list-item {{ text-indent: -0.5cm; padding-left: 1.25cm; margin-bottom: 4pt; }}
  .tbl-label {{ text-align: right; font-weight: bold; page-break-after: avoid; margin: 12pt 0 2pt 0; text-indent: 0; }}
  .tbl-title {{ text-align: center; font-weight: bold; page-break-after: avoid; margin: 0 0 6pt 0; text-indent: 0; }}
  table.data {{ width: 100%; border-collapse: collapse; margin: 0 0 10pt 0; font-size: 10.5pt; line-height: 1.3; }}
  table.data th, table.data td {{ border: 0.5pt solid #000; padding: 4pt 6pt; vertical-align: top; }}
  table.data th {{ background: #DCE6F1; font-weight: bold; text-align: center; }}
  table.data tr {{ page-break-inside: avoid; }}
  table.data pre {{ font-family: "Courier New", "Liberation Mono", monospace; font-size: 9pt; line-height: 1.25; margin: 0; white-space: pre-wrap; }}
  code {{ font-family: "Courier New", "Liberation Mono", monospace; font-size: 10pt; }}
  pre.code-block {{ font-family: "Courier New", "Liberation Mono", monospace; font-size: 10pt; line-height: 1.25; background: #F4F4F4; border: 0.5pt solid #CCC; padding: 8pt 10pt; margin: 8pt 0; white-space: pre-wrap; }}
  .formula-row {{ display: flex; align-items: center; margin: 8pt 0; page-break-inside: avoid; }}
  .formula-pad {{ width: 1.5cm; }}
  .formula-body {{ flex: 1; text-align: center; font-style: italic; }}
  .formula-tag {{ width: 1.5cm; text-align: right; }}
  .fig-box {{ text-align: center; margin: 10pt 0 4pt 0; page-break-after: avoid; }}
  .fig-box img {{ max-width: 14.5cm; max-height: 17cm; height: auto; }}
  .fig-placeholder {{ border: 0.75pt dashed #888; background: #FAFAFA; padding: 14pt; font-style: italic; font-size: 10.5pt; color: #444; }}
  .fig-caption {{ text-align: center; font-style: italic; font-size: 11pt; margin: 0 0 12pt 0; text-indent: 0; }}
  .footnotes {{ margin-top: 24pt; border-top: 0.5pt solid #000; padding-top: 8pt; font-size: 10pt; line-height: 1.3; }}
  .footnotes p {{ text-indent: 0; margin-bottom: 3pt; }}
</style>
</head>
<body>
<div class="title-page">
  <div>
    <div class="tp-school">{html.escape(title_cfg["school"])}</div>
    <div class="tp-city">{html.escape(title_cfg["city"])}</div>
  </div>
  <div>
    <div class="tp-main-title">ДИПЛОМЕН ПРОЕКТ</div>
    <div class="tp-qual">
      за придобиване на трета степен на професионална квалификация<br>
      по професия код 481030 „Приложен програмист“<br>
      специалност код 4810301 „Приложно програмиране“
    </div>
  </div>
  <div>
    <div class="tp-topic-label">Тема:</div>
    <div class="tp-topic">СИСТЕМА ЗА ПРОСЛЕДЯВАНЕ НА ТРЕНИРОВКИ И ХРАНЕНЕ С ИНТЕЛИГЕНТЕН АНАЛИЗ</div>
  </div>
  <div class="tp-people">
    Ученик: {html.escape(title_cfg["student"])}<br>
    Ръководител-консултант: {html.escape(title_cfg["supervisor"])}
  </div>
  <div class="tp-bottom">
    {html.escape(title_cfg["city"])}<br>
    {html.escape(title_cfg["year"])}
  </div>
</div>

<div class="toc-page">
  <div class="toc-title">СЪДЪРЖАНИЕ</div>
  {"".join(toc_items)}
</div>

<div class="content">
"""
    ]

    for blk in doc.blocks:
        if blk.kind == "h1":
            parts.append(f"<h1>{inline_to_html(blk.text)}</h1>\n")
        elif blk.kind == "appendix":
            parts.append(f'<p class="tbl-label" style="page-break-before:always;margin-top:0">{html.escape(blk.meta["label"])}</p>\n')
            parts.append(f'<h1 style="page-break-before:auto">{inline_to_html(blk.text)}</h1>\n')
        elif blk.kind == "h2":
            parts.append(f"<h2>{inline_to_html(blk.text)}</h2>\n")
        elif blk.kind == "h3":
            parts.append(f"<h3>{inline_to_html(blk.text)}</h3>\n")
        elif blk.kind == "p":
            parts.append(f"<p>{inline_to_html(blk.text)}</p>\n")
        elif blk.kind == "bullet":
            parts.append(f'<p class="list-item">•&nbsp;&nbsp;{inline_to_html(blk.text)}</p>\n')
        elif blk.kind == "numlist":
            parts.append(f'<p class="list-item">{html.escape(blk.meta["num"])}.&nbsp;{inline_to_html(blk.text)}</p>\n')
        elif blk.kind == "table_label":
            parts.append(f'<p class="tbl-label">{html.escape(blk.text)}</p>\n')
        elif blk.kind == "table_title":
            parts.append(f'<p class="tbl-title">{html.escape(blk.text)}</p>\n')
        elif blk.kind == "table":
            aligns = blk.meta.get("aligns", [])
            parts.append('<table class="data"><thead><tr>')
            for cell in blk.rows[0]:
                parts.append(f"<th>{inline_to_html(cell)}</th>")
            parts.append("</tr></thead><tbody>")
            for row in blk.rows[1:]:
                parts.append("<tr>")
                for ci, cell in enumerate(row):
                    al = aligns[ci] if ci < len(aligns) else "left"
                    parts.append(f'<td style="text-align:{al}">{inline_to_html(cell)}</td>')
                parts.append("</tr>")
            parts.append("</tbody></table>\n")
        elif blk.kind == "html_table":
            headers, cells = blk.rows[0], blk.rows[1]
            parts.append('<table class="data"><thead><tr>')
            for h_txt in headers:
                parts.append(f"<th>{html.escape(h_txt)}</th>")
            parts.append("</tr></thead><tbody><tr>")
            for c_txt in cells:
                parts.append(f'<td style="background:#F7F7F7"><pre>{html.escape(c_txt)}</pre></td>')
            parts.append("</tr></tbody></table>\n")
        elif blk.kind == "formula":
            tag = f'({blk.meta["tag"]})' if blk.meta.get("tag") else ""
            parts.append(
                f'<div class="formula-row"><div class="formula-pad"></div>'
                f'<div class="formula-body">{html.escape(blk.text)}</div>'
                f'<div class="formula-tag">{html.escape(tag)}</div></div>\n'
            )
        elif blk.kind == "code":
            parts.append(f'<pre class="code-block">{html.escape(blk.text)}</pre>\n')
        elif blk.kind == "figure":
            png_path = resolve_figure_png(blk.meta["path"])
            if png_path is not None:
                b64 = base64.b64encode(png_path.read_bytes()).decode("ascii")
                parts.append(f'<div class="fig-box"><img src="data:image/png;base64,{b64}" alt="{html.escape(blk.text)}"></div>\n')
            else:
                parts.append(
                    f'<div class="fig-box"><div class="fig-placeholder">[Диаграма: {html.escape(blk.meta["path"].name)} – генерирайте PNG в diploma/diagrams/rendered/]</div></div>\n'
                )
        elif blk.kind == "caption":
            parts.append(f'<p class="fig-caption">{inline_to_html(blk.text)}</p>\n')

    if doc.footnotes:
        parts.append('<div class="footnotes"><h3>Бележки под линия</h3>')
        for idx, fn in enumerate(doc.footnotes, start=1):
            parts.append(f"<p><sup>{idx}</sup> {inline_to_html(fn)}</p>")
        parts.append("</div>")

    parts.append("</div></body></html>\n")
    out_html.parent.mkdir(parents=True, exist_ok=True)
    out_html.write_text("".join(parts), encoding="utf-8")


def find_chromium() -> str | None:
    for env_key in ("CHROMIUM_BIN", "CHROME_BIN"):
        if os.environ.get(env_key):
            return os.environ[env_key]
    for name in ("chromium", "chromium-browser", "google-chrome"):
        found = shutil.which(name)
        if found:
            return found
    for pattern in (
        "~/.cache/ms-playwright/chromium-*/chrome-linux*/chrome",
        "~/.cache/ms-playwright/chromium_headless_shell-*/chrome-headless-shell-linux*/chrome-headless-shell",
    ):
        matches = sorted(glob.glob(os.path.expanduser(pattern)))
        if matches:
            return matches[-1]
    return None


def render_pdf(html_path: Path, pdf_path: Path) -> bool:
    chrome = find_chromium()
    if not chrome:
        print("Warning: Chromium not found; skipping PDF rendering.", file=sys.stderr)
        return False
    cmd = [
        chrome,
        "--headless=new",
        "--disable-gpu",
        "--no-sandbox",
        "--no-pdf-header-footer",
        f"--print-to-pdf={pdf_path}",
        html_path.resolve().as_uri(),
    ]
    res = subprocess.run(cmd, capture_output=True, text=True, check=False)
    if res.returncode != 0 or not pdf_path.exists():
        print(f"PDF export failed ({res.returncode}): {res.stderr.strip()}", file=sys.stderr)
        return False
    return True


def main() -> int:
    parser = argparse.ArgumentParser(description="Export diploma thesis chapters to formatted .docx and .pdf")
    parser.add_argument("--config", type=Path, default=None, help="Path to title-page JSON config")
    parser.add_argument("--out-dir", type=Path, default=DEFAULT_OUT_DIR, help="Output directory (default: diploma/dist)")
    parser.add_argument("--no-pdf", action="store_true", help="Skip PDF generation")
    args = parser.parse_args()

    cfg_path = args.config
    if cfg_path is None:
        local_cfg = ZAPISKA_DIR / "title-page.local.json"
        cfg_path = local_cfg if local_cfg.exists() else (ZAPISKA_DIR / "title-page.example.json")
    title_cfg = json.loads(cfg_path.read_text(encoding="utf-8"))

    chapter_paths = [ZAPISKA_DIR / name for name in CHAPTER_ORDER if (ZAPISKA_DIR / name).exists()]
    if not chapter_paths:
        print("No chapter files found in diploma/zapiska/.", file=sys.stderr)
        return 1

    tools_statement = title_cfg.get("toolsStatement", "").strip()
    if not tools_statement:
        print(f"Warning: no toolsStatement in {cfg_path.name}, so the introduction still has the reminder about it.", file=sys.stderr)
    doc = parse_chapters(chapter_paths, tools_statement)
    base_name = title_cfg.get("outputName", "Plate_Diploma")
    out_docx = args.out_dir / f"{base_name}.docx"
    out_html = args.out_dir / f"{base_name}.html"
    out_pdf = args.out_dir / f"{base_name}.pdf"

    build_docx(doc, title_cfg, out_docx)
    build_html(doc, title_cfg, out_html)
    print(f"DOCX: {out_docx} ({len(doc.footnotes)} footnotes, {len(chapter_paths)} chapters)")
    if not args.no_pdf:
        if render_pdf(out_html, out_pdf):
            print(f"PDF:  {out_pdf}")
        else:
            return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
