#!/usr/bin/env python3
"""
Build formatted .docx and .pdf outputs for the Plate diploma thesis
from the Markdown chapters in diploma/zapiska/.

No Python packages needed: writes native OOXML (.docx) directly
and turns that file into the PDF with LibreOffice in a container.
"""

from __future__ import annotations

import argparse
import html
import json
import os
import re
import struct
import subprocess
import sys
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from xml.sax.saxutils import escape as xml_escape

from equations import to_omml, to_runs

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

M_NS = "http://schemas.openxmlformats.org/officeDocument/2006/math"
W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
R_NS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
WP_NS = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
A_NS = "http://schemas.openxmlformats.org/drawingml/2006/main"
PIC_NS = "http://schemas.openxmlformats.org/drawingml/2006/picture"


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

        sources: list[str] = []

        # Each marker gets a footnote of its own, also when its source has been cited before: Word can't point two markers
        # at one footnote, and every number after the second marker would then show the wrong source.
        def remap_fn(match: re.Match) -> str:
            if match.group(1) not in local_fn:
                raise ValueError(f"{path.name}: no text for footnote [^{match.group(1)}]")
            text = local_fn[match.group(1)]
            repeated = bool(sources) and sources[-1] == text
            sources.append(text)
            doc.footnotes.append("Пак там." if repeated else text)
            return f"[[FN:{len(doc.footnotes)}]]"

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
                doc.blocks.append(Block("formula", raw_formula, meta={"tag": tag}))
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
    r"(\[\[FN:\d+\]\]|\*\*[^*]+\*\*|\*[^*]+\*|`[^`]+`|\$(?=[^\s$])[^$]*(?<!\s)\$)"
)


# A number stays on one line with its unit.
UNIT_RE = re.compile(r"(?<=\d) (?=(?:%|кг|г|ккал|см|мм|м|мин|ч|с|мс|MET|МБ|px|дни|дена|повт)(?![\w]))")


def tokenize_inline(text: str) -> list[tuple[str, str]]:
    text = UNIT_RE.sub("\u00a0", text)
    text = re.sub(r"\b(ТС|TC|КТ)-(?=\d)", "\\1\u2011", text)  # nor does the number of a test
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
            tokens.append(("math", tok[1:-1]))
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


PPR_ORDER = ("pStyle", "keepNext", "keepLines", "pageBreakBefore", "pBdr", "shd", "spacing", "ind", "jc", "outlineLvl", "rPr", "sectPr")


def tidy_document_xml(xml: str) -> str:
    """The schema fixes the order of a paragraph's properties and wants a grid in every table; strict readers reject the rest."""
    def rank(element: str) -> int:
        return PPR_ORDER.index(re.match(r"<w:(\w+)", element).group(1))

    def reorder(match: re.Match) -> str:
        elements = re.findall(r"<w:\w+(?:\s[^>]*)?/>", match.group(1))
        return "<w:pPr>" + "".join(sorted(elements, key=rank)) + "</w:pPr>"

    xml = re.sub(r"<w:pPr>((?:<w:\w+(?:\s[^>]*)?/>)+)</w:pPr>", reorder, xml)

    # A table has to declare its columns before the first row.
    def add_grid(match: re.Match) -> str:
        first_row = xml[match.end() : xml.index("</w:tr>", match.end())]
        columns = re.findall(r'<w:tcW w:w="(\d+)"', first_row)
        return match.group(1) + "<w:tblGrid>" + "".join(f'<w:gridCol w:w="{w}"/>' for w in columns) + "</w:tblGrid><w:tr>"

    return re.sub(r"(</w:tblPr>)<w:tr>", add_grid, xml)


CODE_BREAK = re.compile(r"(?<=[_./])(?=\w)|(?<=[a-z])(?=[A-Z])")


def column_shares(rows: list[list[str]]) -> list[float]:
    """Shares of the table's width. Each column first gets room for its longest word, and what is left is divided by the
    length of the text, so that no word is split and a long name doesn't push the last column off the page."""
    width = 76.0 if len(rows[0]) < 6 else 88.0  # characters across the page, at the size of the table's text

    def words(cell: str, header: bool) -> list[float]:
        sizes = []
        for kind, value in tokenize_inline(cell):
            if kind == "math":
                value = "".join(run[0] for run in to_runs(value))
            pieces = CODE_BREAK.split(value) if kind == "code" else [value]
            factor = 1.2 if kind == "code" else 1.12 if header else 1.0
            sizes += [(len(word) + 0.35 * sum(c.isupper() for c in word)) * factor for piece in pieces for word in re.split(r"[ /]|(?<=-)", piece)]
        return sizes

    minimum, extra = [], []
    for i in range(len(rows[0])):
        cells = [row[i] if i < len(row) else "" for row in rows]
        minimum.append(max(max(words(cell, r == 0), default=1) for r, cell in enumerate(cells)) + 3)
        extra.append(max(len(re.sub(r"[*`$]|\[\[FN:\d+\]\]", "", cell)) for cell in cells[1:]) ** 0.7)
    spare = max(0.0, width - sum(minimum))
    widths = [low + spare * more / sum(extra) for low, more in zip(minimum, extra)]
    return [share / sum(widths) for share in widths]


def build_runs_xml(text: str, *, base_size: int = 24, base_bold: bool = False, base_italic: bool = False, font: str = "Times New Roman", split_code: bool = False) -> str:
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
        if kind == "math":
            for part, slanted, position in to_runs(val):
                vert = f'<w:vertAlign w:val="{"super" if position == "sup" else position}script"/>' if position else ""
                out.append(
                    f'<w:r><w:rPr><w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:cs="{font}"/>'
                    + ("<w:b/><w:bCs/>" if base_bold else "") + ("<w:i/><w:iCs/>" if slanted or base_italic else "")
                    + f'<w:color w:val="000000"/><w:sz w:val="{base_size}"/><w:szCs w:val="{base_size}"/>{vert}</w:rPr>'
                    f'<w:t xml:space="preserve">{xml_escape(part)}</w:t></w:r>'
                )
            continue
        bold = base_bold or (kind == "bold")
        italic = base_italic or (kind == "italic")
        r_font = "Courier New" if kind == "code" else font
        r_size = max(18, base_size - 2) if kind == "code" else base_size
        # Nested inline tokens inside bold (e.g., **текст `code`**)
        if kind == "bold" and ("`" in val or "$" in val or "[[FN:" in val):
            out.append(build_runs_xml(val, base_size=base_size, base_bold=True, base_italic=base_italic, font=font, split_code=split_code))
            continue
        if kind == "code" and split_code:
            val = CODE_BREAK.sub("\u200b", val)  # a zero-width space, where a long name may go on the next line
        rpr = f'<w:rFonts w:ascii="{r_font}" w:hAnsi="{r_font}" w:cs="{r_font}"/>'
        if bold:
            rpr += "<w:b/><w:bCs/>"
        if italic:
            rpr += "<w:i/><w:iCs/>"
        rpr += f'<w:color w:val="000000"/><w:sz w:val="{r_size}"/><w:szCs w:val="{r_size}"/>'
        out.append(f'<w:r><w:rPr>{rpr}</w:rPr><w:t xml:space="preserve">{xml_escape(val)}</w:t></w:r>')
    return "".join(out)


def build_docx(doc: DocumentData, title_cfg: dict, out_docx: Path, contents: list[str] | None = None) -> None:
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
    # The field holds the lines from the last PDF; Word offers to update it when the file is opened.
    lines = contents or ["Актуализирайте полето в Word (десен бутон → Update Field), за да се попълнят номерата на страниците."]
    levels = {
        re.sub(r"\s+", " ", "".join(val if kind != "math" else "" for kind, val in tokenize_inline(blk.text))).lower(): int(blk.kind[1])
        for blk in doc.blocks if blk.kind in ("h1", "h2", "h3")
    }
    for idx, line in enumerate(lines):
        title, _, page = line.partition("\t")
        level = levels.get(re.sub(r"\s+", " ", title).lower(), 1)
        start = (
            '<w:r><w:fldChar w:fldCharType="begin"/></w:r>'
            '<w:r><w:instrText xml:space="preserve"> TOC \\o "1-3" \\h \\z \\u </w:instrText></w:r>'
            '<w:r><w:fldChar w:fldCharType="separate"/></w:r>'
        ) if idx == 0 else ""
        end = '<w:r><w:fldChar w:fldCharType="end"/></w:r>' if idx == len(lines) - 1 else ""
        page_run = f'<w:r><w:tab/><w:t>{xml_escape(page)}</w:t></w:r>' if page else ""
        body_parts.append(
            f'<w:p><w:pPr><w:pStyle w:val="TOC{level}"/></w:pPr>{start}'
            f'<w:r><w:t xml:space="preserve">{xml_escape(title)}</w:t></w:r>{page_run}{end}</w:p>'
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
            # Both lines are headings, so that the table of contents has the number and the name.
            body_parts.append(
                f'<w:p><w:pPr><w:pStyle w:val="Heading1"/>{pb}<w:jc w:val="right"/><w:keepNext/><w:spacing w:before="0" w:after="60" w:line="276" w:lineRule="auto"/></w:pPr>'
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
                f'<w:p><w:pPr><w:jc w:val="both"/><w:ind w:left="{cm_to_twips(1.25)}" w:hanging="{cm_to_twips(0.75)}"/><w:spacing w:before="0" w:after="80" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'<w:r><w:t>•</w:t></w:r><w:r><w:tab/></w:r>{build_runs_xml(blk.text)}</w:p>'
            )
        elif blk.kind == "numlist":
            num = blk.meta.get("num", "1")
            body_parts.append(
                f'<w:p><w:pPr><w:jc w:val="both"/><w:ind w:left="{cm_to_twips(1.25)}" w:hanging="{cm_to_twips(0.75)}"/><w:spacing w:before="0" w:after="80" w:line="360" w:lineRule="auto"/></w:pPr>'
                f'<w:r><w:t>{xml_escape(num)}.</w:t></w:r><w:r><w:tab/></w:r>{build_runs_xml(blk.text)}</w:p>'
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
            col_w = [int(8504 * share) for share in column_shares(blk.rows)]  # 15 cm content width in twips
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
                '<w:tblLayout w:type="fixed"/><w:tblCellMar><w:top w:w="60" w:type="dxa"/><w:left w:w="90" w:type="dxa"/><w:bottom w:w="60" w:type="dxa"/><w:right w:w="90" w:type="dxa"/></w:tblCellMar>'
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
                    cell_size = 18 if ncols >= 6 else 21
                    row_xml.append(
                        f'<w:tc><w:tcPr><w:tcW w:w="{col_w[c_idx]}" w:type="dxa"/>{shd}</w:tcPr>'
                        f'<w:p><w:pPr><w:jc w:val="{jc}"/><w:spacing w:before="0" w:after="0" w:line="260" w:lineRule="auto"/></w:pPr>'
                        f'{build_runs_xml(cell_txt, base_size=cell_size, base_bold=is_hdr, split_code=True)}</w:p></w:tc>'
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
                '<w:tc><w:tcPr><w:tcW w:w="750" w:type="dxa"/><w:vAlign w:val="center"/></w:tcPr><w:p/></w:tc>'
                '<w:tc><w:tcPr><w:tcW w:w="7004" w:type="dxa"/><w:vAlign w:val="center"/></w:tcPr>'
                '<w:p><w:pPr><w:jc w:val="center"/><w:spacing w:before="80" w:after="80" w:line="276" w:lineRule="auto"/></w:pPr>'
                f'{to_omml(blk.text)}</w:p></w:tc>'
                '<w:tc><w:tcPr><w:tcW w:w="750" w:type="dxa"/><w:vAlign w:val="center"/></w:tcPr>'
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
        f'<w:document xmlns:w="{W_NS}" xmlns:r="{R_NS}" xmlns:wp="{WP_NS}" xmlns:a="{A_NS}" xmlns:pic="{PIC_NS}" xmlns:m="{M_NS}">'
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
        + "".join(
            f'<w:style w:type="paragraph" w:styleId="TOC{level}"><w:name w:val="toc {level}"/><w:basedOn w:val="Normal"/><w:pPr>'
            f'<w:tabs><w:tab w:val="right" w:leader="dot" w:pos="8504"/></w:tabs><w:spacing w:before="0" w:after="20"/>'
            f'<w:ind w:left="{(level - 1) * 340}" w:right="500"/></w:pPr><w:rPr>{"<w:b/>" if level == 1 else ""}<w:sz w:val="22"/></w:rPr></w:style>'
            for level in (1, 2, 3)
        ) +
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
        zf.writestr("word/document.xml", tidy_document_xml(document_xml))
        zf.writestr("word/styles.xml", styles_xml)
        zf.writestr("word/footnotes.xml", footnotes_xml)
        zf.writestr("word/footer1.xml", footer_xml)
        zf.writestr("word/settings.xml", settings_xml)
        zf.writestr("word/_rels/document.xml.rels", doc_rels_xml)
        for name, data in media_files:
            zf.writestr(f"word/media/{name}", data)


# --- PDF, from the Word file -------------------------------------------------

# Liberation has the widths of Times New Roman and Courier New, so the lines break where they do in Word.
PDF_IMAGE = """
FROM debian:trixie-slim
RUN apt-get update && apt-get install -y --no-install-recommends libreoffice-writer-nogui libreoffice-math-nogui \\
    python3-uno fonts-liberation fonts-stix && rm -rf /var/lib/apt/lists/*
"""


def render_pdf(docx_path: Path, pdf_path: Path) -> list[str]:
    """Saves the .docx as a PDF, so that both have the same pages and footnotes, and returns the table of contents."""
    subprocess.run(["docker", "build", "-q", "-t", "plate-note-pdf", "-"], input=PDF_IMAGE, text=True, check=True, stdout=subprocess.DEVNULL)
    res = subprocess.run(
        [
            "docker", "run", "--rm", "--log-driver", "none", "-u", f"{os.getuid()}:{os.getgid()}", "-e", "HOME=/tmp",
            "-v", f"{docx_path.resolve().parent}:/work", "-v", f"{ZAPISKA_DIR / 'word_to_pdf.py'}:/word_to_pdf.py:ro",
            "plate-note-pdf", "python3", "/word_to_pdf.py", f"/work/{docx_path.name}", f"/work/{pdf_path.name}",
        ],
        stdout=subprocess.PIPE, text=True, check=True, timeout=300,
    )
    return json.loads(res.stdout.splitlines()[-1])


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
    out_pdf = args.out_dir / f"{base_name}.pdf"

    build_docx(doc, title_cfg, out_docx)
    if not args.no_pdf:
        contents = render_pdf(out_docx, out_pdf)
        # The page numbers are known only now. The length of the table of contents doesn't move them: they start after it.
        build_docx(doc, title_cfg, out_docx, contents)
        os.utime(out_pdf)
        print(f"PDF:  {out_pdf}")
    print(f"DOCX: {out_docx} ({len(doc.footnotes)} footnotes, {len(chapter_paths)} chapters)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
