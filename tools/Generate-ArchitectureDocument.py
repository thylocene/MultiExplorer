"""Build both architecture PDFs from the canonical Markdown.

Run from the repository root:
    python tools/Generate-ArchitectureDocument.py

Dependencies: reportlab, pymupdf, and Graphviz dot on PATH.
The supported Markdown and Mermaid subset is deliberately strict: unsupported
diagram statements fail instead of silently producing an incomplete diagram.
"""
from __future__ import annotations

from dataclasses import dataclass
from html import escape
from pathlib import Path
import json
import re
import shutil
import subprocess
import tempfile
import textwrap

import pymupdf
from reportlab.lib import colors
from reportlab.lib.enums import TA_CENTER
from reportlab.lib.pagesizes import A4, landscape
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.units import mm
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import (
    BaseDocTemplate, CondPageBreak, Flowable, Frame, KeepTogether,
    NextPageTemplate, PageBreak, PageTemplate, Paragraph, Spacer,
    Table, TableStyle,
)
from reportlab.platypus.tableofcontents import TableOfContents

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "docs" / "MultiExplorer-Application-Architecture.md"
OUTPUT = SOURCE.with_suffix(".pdf")
ROOT_COPY = ROOT / OUTPUT.name
TITLE = "MultiExplorer Application Architecture"
TICK = chr(96)
NAVY = colors.HexColor("#17253D")
BLUE = colors.HexColor("#2563EB")
TEAL = colors.HexColor("#007589")
MUTED = colors.HexColor("#52657D")
BORDER = colors.HexColor("#D7E0EC")
PALE = colors.HexColor("#F4F7FB")
MARGIN = 18 * mm
BODY_WIDTH = A4[0] - 2 * MARGIN
LANDSCAPE_WIDTH = landscape(A4)[0] - 2 * MARGIN

FONT = "Helvetica"
BOLD = "Helvetica-Bold"
ITALIC = "Helvetica-Oblique"
font_dir = Path("C:/Windows/Fonts")
if (font_dir / "calibri.ttf").exists():
    for name, filename in (
        ("Architecture", "calibri.ttf"),
        ("Architecture-Bold", "calibrib.ttf"),
        ("Architecture-Italic", "calibrii.ttf"),
        ("Architecture-BoldItalic", "calibriz.ttf"),
    ):
        pdfmetrics.registerFont(TTFont(name, str(font_dir / filename)))
    FONT, BOLD, ITALIC = "Architecture", "Architecture-Bold", "Architecture-Italic"
    pdfmetrics.registerFontFamily(
        FONT, normal=FONT, bold=BOLD, italic=ITALIC,
        boldItalic="Architecture-BoldItalic",
    )

BODY = ParagraphStyle(
    "Body", fontName=FONT, fontSize=10.2, leading=14.2,
    textColor=NAVY, spaceAfter=7, splitLongWords=True,
    allowWidows=0, allowOrphans=0,
)
SMALL = ParagraphStyle("Small", parent=BODY, fontSize=9, leading=12, textColor=MUTED)
H1 = ParagraphStyle(
    "Section", parent=BODY, fontName=BOLD, fontSize=17, leading=21,
    spaceBefore=16, spaceAfter=10, keepWithNext=True,
)
H2 = ParagraphStyle(
    "Subsection", parent=BODY, fontName=BOLD, fontSize=12.4, leading=16,
    textColor=TEAL, spaceBefore=11, spaceAfter=7, keepWithNext=True,
)
CELL = ParagraphStyle("Cell", parent=BODY, fontSize=9.1, leading=12, spaceAfter=0)
CELL_HEAD = ParagraphStyle("CellHead", parent=CELL, fontName=BOLD, textColor=colors.white)
CODE = ParagraphStyle(
    "Code", parent=BODY, fontName="Courier", fontSize=8.2, leading=12,
    backColor=PALE, borderPadding=9, spaceBefore=4, spaceAfter=12,
)
BULLET = ParagraphStyle(
    "Bullet", parent=BODY, leftIndent=14, firstLineIndent=0,
    bulletIndent=1, spaceAfter=5,
)
FIGURE_NOTE = ParagraphStyle(
    "FigureNote", parent=SMALL, textColor=TEAL, spaceBefore=4, spaceAfter=12,
)
CAPTION = ParagraphStyle(
    "Caption", parent=SMALL, spaceBefore=12, spaceAfter=0,
)
TITLE_STYLE = ParagraphStyle(
    "Title", parent=BODY, fontName=BOLD, fontSize=34, leading=39, spaceAfter=24,
)
TOC_STYLE = ParagraphStyle(
    "ContentsEntry", parent=BODY, fontSize=11, leading=15, spaceBefore=7,
)
DIAGRAM_TITLES = (
    "Runtime components and process boundaries",
    "Shell hosting and apartment communication",
    "Context-aware toolbar state",
    "File-operation broker and durable IPC",
)


def inline(text: str) -> str:
    """Translate the document's inline Markdown without losing source labels."""
    pattern = re.compile(
        r"(" + TICK + r"[^" + TICK + r"]+" + TICK
        + r"|\[[^\]]+\]\([^)]+\)|\*\*.+?\*\*)"
    )
    result = []
    position = 0
    for match in pattern.finditer(text):
        result.append(escape(text[position:match.start()]))
        token = match.group()
        if token.startswith(TICK):
            result.append('<font name="Courier" size="8.6">' + escape(token[1:-1]) + "</font>")
        elif token.startswith("**"):
            result.append("<b>" + escape(token[2:-2]) + "</b>")
        else:
            link = re.fullmatch(r"\[([^\]]+)\]\(([^)]+)\)", token)
            label, target = link.groups()
            if not re.match(r"^[a-z]+://", target):
                target = (SOURCE.parent / target).resolve().as_uri()
            result.append(
                '<link href="' + escape(target, quote=True) + '" color="#2563EB">'
                + escape(label) + "</link>"
            )
        position = match.end()
    result.append(escape(text[position:]))
    return "".join(result)


def para(text: str, style: ParagraphStyle = BODY) -> Paragraph:
    return Paragraph(inline(text), style)


@dataclass
class Diagram:
    number: int
    title: str
    source: str
    pdf: Path | None = None
    native_size: tuple[float, float] | None = None


def dot_quoted(value: str) -> str:
    return json.dumps(value)


def make_graphviz(diagram: Diagram, scratch: Path) -> None:
    lines = [line.strip() for line in diagram.source.splitlines() if line.strip()]
    direction = lines[0].split()[1]
    nodes: dict[str, str] = {}
    owners: dict[str, str | None] = {}
    groups: dict[str, str] = {}
    edges: list[tuple[str, str, bool]] = []
    current = None
    for line in lines[1:]:
        if line.startswith("subgraph "):
            match = re.fullmatch(r'subgraph\s+(\w+)\["(.*)"\]', line)
            if not match or current is not None:
                raise ValueError(f"Unsupported subgraph: {line}")
            current, label = match.groups()
            groups[current] = label
            continue
        if line == "end":
            if current is None:
                raise ValueError("Unmatched subgraph end")
            current = None
            continue
        definitions = list(re.finditer(r'(\w+)\["([^"]+)"\]', line))
        for match in definitions:
            name, label = match.groups()
            nodes[name] = label
            owners[name] = current
        remainder = re.sub(r'(\w+)\["([^"]+)"\]', r"\1", line)
        edge = re.fullmatch(r"(\w+)\s*(-->|-\.->)\s*(\w+)", remainder)
        if edge:
            start, arrow, end = edge.groups()
            edges.append((start, end, arrow == "-.->"))
        elif not (len(definitions) == 1 and remainder == definitions[0].group(1)):
            raise ValueError(f"Unsupported flowchart statement: {line}")
    if current is not None:
        raise ValueError("Unclosed subgraph")
    missing = {node for start, end, _ in edges for node in (start, end)} - nodes.keys()
    if missing:
        raise ValueError(f"Undefined diagram nodes: {missing}")

    graph = [
        "digraph Architecture {",
        f"graph [rankdir={direction}, bgcolor=white, pad=0.2, nodesep=0.32, "
        'ranksep=0.58, fontname="Calibri", fontsize=16, compound=true];',
        'node [shape=box, style="rounded,filled", fillcolor="#F4F7FB", '
        'color="#9DB2CB", penwidth=1.1, margin="0.15,0.12", '
        'fontname="Calibri", fontsize=14, fontcolor="#17253D"];',
        'edge [color="#52657D", penwidth=1.2, arrowsize=0.75];',
    ]

    def node_statement(name: str) -> str:
        label = "\n".join(textwrap.wrap(nodes[name], width=29, break_long_words=False))
        return f"{name} [label={dot_quoted(label)}];"

    for group, label in groups.items():
        graph += [
            f"subgraph cluster_{group} {{",
            f"label={dot_quoted(label)};",
            'style="rounded,filled"; fillcolor="#EBF2FB"; color="#9DB2CB"; margin=18;',
        ]
        graph.extend(node_statement(name) for name in nodes if owners[name] == group)
        graph.append("}")
    graph.extend(node_statement(name) for name in nodes if owners[name] is None)
    for start, end, dashed in edges:
        graph.append(f'{start} -> {end} [style={"dashed" if dashed else "solid"}];')
    graph.append("}")
    dot_file = scratch / f"figure-{diagram.number}.dot"
    dot_file.write_text("\n".join(graph), encoding="utf-8")
    diagram.pdf = scratch / f"figure-{diagram.number}.pdf"
    subprocess.run(
        [shutil.which("dot") or "dot", "-Tpdf", str(dot_file), "-o", str(diagram.pdf)],
        check=True, capture_output=True, text=True,
    )
    with pymupdf.open(diagram.pdf) as graph_pdf:
        diagram.native_size = (graph_pdf[0].rect.width, graph_pdf[0].rect.height)


class GraphDiagram(Flowable):
    """Reserve a rectangle that receives the vector Graphviz PDF after layout."""
    def __init__(self, diagram: Diagram, placements: list, max_height: float):
        super().__init__()
        self.diagram = diagram
        self.placements = placements
        native_width, native_height = diagram.native_size
        self.scale = min(LANDSCAPE_WIDTH / native_width, max_height / native_height, 1)
        self.width, self.height = native_width * self.scale, native_height * self.scale
        self.hAlign = "CENTER"

    def draw(self) -> None:
        x, y = self.canv.absolutePosition(0, 0)
        self.placements.append({
            "figure": self.diagram.number,
            "page": self.canv.getPageNumber() - 1,
            "rect": (x, y, x + self.width, y + self.height),
        })


class SequenceDiagram(Flowable):
    def __init__(self, diagram: Diagram, max_height: float):
        super().__init__()
        self.diagram = diagram
        self.participants: dict[str, str] = {}
        self.messages = []
        for line in diagram.source.splitlines()[1:]:
            line = line.strip()
            if not line:
                continue
            participant = re.fullmatch(r"participant (\w+) as (.+)", line)
            if participant:
                self.participants[participant[1]] = participant[2]
                continue
            message = re.fullmatch(r"(\w+)(->>|-->>)(\w+): (.+)", line)
            if not message:
                raise ValueError(f"Unsupported sequence statement: {line}")
            start, arrow, end, label = message.groups()
            if start not in self.participants or end not in self.participants:
                raise ValueError(f"Undefined sequence participant: {line}")
            self.messages.append((start, end, arrow == "-->>", label))
        self.width = LANDSCAPE_WIDTH
        self.spacing = self.width / len(self.participants)
        self.centres = {
            name: (index + .5) * self.spacing
            for index, name in enumerate(self.participants)
        }
        self.label_style = ParagraphStyle(
            "SequenceMessage", parent=BODY, fontSize=10, leading=12,
            alignment=TA_CENTER, spaceAfter=0, backColor=colors.white,
        )
        self.rows = []
        for start, end, dashed, label in self.messages:
            distance = abs(self.centres[end] - self.centres[start])
            width = max(158, distance - 14) if start != end else 210
            width = min(width, self.width - 12)
            paragraph = Paragraph(escape(label), self.label_style)
            _, height = paragraph.wrap(width, 100)
            self.rows.append((start, end, dashed, paragraph, width, height, height + 22))
        self.natural_height = 68 + sum(row[-1] for row in self.rows)
        self.scale = min(1, max_height / self.natural_height)
        self.height = self.natural_height * self.scale
        self.hAlign = "CENTER"

    def draw(self) -> None:
        canvas = self.canv
        canvas.saveState()
        canvas.translate((self.width - self.width * self.scale) / 2, 0)
        canvas.scale(self.scale, self.scale)
        top = self.natural_height
        header_style = ParagraphStyle(
            "Participant", parent=CELL_HEAD, textColor=NAVY,
            alignment=TA_CENTER, fontSize=10, leading=12,
        )
        box_width = self.spacing - 12
        for name, label in self.participants.items():
            x = self.centres[name]
            canvas.setStrokeColor(BORDER)
            canvas.setFillColor(PALE)
            canvas.roundRect(x - box_width / 2, top - 42, box_width, 40, 5, fill=1)
            heading = Paragraph(escape(label), header_style)
            _, h = heading.wrap(box_width - 12, 100)
            heading.drawOn(canvas, x - box_width / 2 + 6, top - 22 - h / 2)
            canvas.setDash(2, 3)
            canvas.line(x, top - 42, x, 6)
            canvas.setDash()

        y = top - 52
        for index, (start, end, dashed, label, width, height, row_height) in enumerate(self.rows):
            start_x, end_x = self.centres[start], self.centres[end]
            label_x = (start_x + end_x - width) / 2
            if start == end:
                label_x = end_x - width + 28
            label_x = min(max(6, label_x), self.width - width - 6)
            label.drawOn(canvas, label_x, y - height)
            arrow_y = y - height - 7
            canvas.setStrokeColor(BLUE if not dashed else TEAL)
            canvas.setFillColor(BLUE if not dashed else TEAL)
            canvas.setLineWidth(1.15)
            if dashed:
                canvas.setDash(4, 2)
            if start != end:
                canvas.line(start_x, arrow_y, end_x, arrow_y)
                direction = 1 if end_x > start_x else -1
            else:
                canvas.line(start_x, arrow_y + 3, start_x + 23, arrow_y + 3)
                canvas.line(start_x + 23, arrow_y + 3, start_x + 23, arrow_y - 4)
                canvas.line(start_x + 23, arrow_y - 4, start_x, arrow_y - 4)
                arrow_y -= 4
                direction = -1
            canvas.setDash()
            arrow = canvas.beginPath()
            arrow.moveTo(end_x, arrow_y)
            arrow.lineTo(end_x - direction * 5, arrow_y + 2.5)
            arrow.lineTo(end_x - direction * 5, arrow_y - 2.5)
            arrow.close()
            canvas.drawPath(arrow, stroke=0, fill=1)
            y -= row_height
        canvas.restoreState()


class ArchitectureDocument(BaseDocTemplate):
    def __init__(self, path: Path, version: str, updated: str, placements: list):
        super().__init__(
            str(path), pagesize=A4, leftMargin=MARGIN, rightMargin=MARGIN,
            topMargin=25 * mm, bottomMargin=20 * mm,
            title=TITLE, author="MultiExplorer", subject=f"Application architecture, version {version}",
        )
        self.version = version
        self.updated = updated
        self.placements = placements
        self.current_heading = ""
        templates = []
        for name, size in (("Portrait", A4), ("Landscape", landscape(A4))):
            frame = Frame(
                MARGIN, 20 * mm, size[0] - 2 * MARGIN, size[1] - 45 * mm,
                leftPadding=0, bottomPadding=0, rightPadding=0, topPadding=0,
            )
            templates.append(PageTemplate(
                id=name, frames=[frame], pagesize=size, onPage=self.decorate,
            ))
        self.addPageTemplates(templates)

    def beforeDocument(self) -> None:
        self.placements.clear()
        self.current_heading = ""

    def decorate(self, canvas, doc) -> None:
        width, height = canvas._pagesize
        canvas.saveState()
        canvas.setStrokeColor(BORDER)
        canvas.setLineWidth(.5)
        canvas.line(MARGIN, 14 * mm, width - MARGIN, 14 * mm)
        canvas.setFont(FONT, 8.2)
        canvas.setFillColor(MUTED)
        canvas.drawString(MARGIN, 9 * mm, f"MultiExplorer  |  v{self.version}  |  {self.updated}")
        canvas.drawRightString(width - MARGIN, 9 * mm, f"Page {doc.page}")
        if doc.page > 1:
            canvas.setFont(BOLD, 8)
            canvas.drawString(MARGIN, height - 14 * mm, TITLE)
            canvas.setStrokeColor(BORDER)
            canvas.line(MARGIN, height - 18 * mm, width - MARGIN, height - 18 * mm)
        canvas.restoreState()

    def afterFlowable(self, flowable) -> None:
        key = getattr(flowable, "bookmark_key", None)
        if key:
            label = flowable.getPlainText()
            self.canv.bookmarkPage(key)
            self.canv.addOutlineEntry(label, key, 0)
            self.notify("TOCEntry", (0, label, self.page, key))


def heading(text: str, key: str | None = None, style: ParagraphStyle = H1) -> Paragraph:
    item = para(text, style)
    if key:
        item.bookmark_key = key
    return item


def markdown_table(lines: list[str]) -> Table:
    rows = [[cell.strip() for cell in line.strip().strip("|").split("|")] for line in lines]
    rows.pop(1)
    count = len(rows[0])
    if any(len(row) != count for row in rows):
        raise ValueError("Inconsistent Markdown table")
    if count == 2:
        widths = [BODY_WIDTH * .38, BODY_WIDTH * .62]
    elif count == 3:
        widths = [BODY_WIDTH * .29, BODY_WIDTH * .355, BODY_WIDTH * .355]
    else:
        widths = [BODY_WIDTH / count] * count
    cells = [[para(cell, CELL_HEAD if i == 0 else CELL) for cell in row] for i, row in enumerate(rows)]
    table = Table(cells, colWidths=widths, repeatRows=1, hAlign="LEFT", spaceBefore=3, spaceAfter=12)
    table.setStyle(TableStyle([
        ("BACKGROUND", (0, 0), (-1, 0), NAVY),
        ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.white, PALE]),
        ("VALIGN", (0, 0), (-1, -1), "TOP"),
        ("LEFTPADDING", (0, 0), (-1, -1), 8),
        ("RIGHTPADDING", (0, 0), (-1, -1), 8),
        ("TOPPADDING", (0, 0), (-1, -1), 7),
        ("BOTTOMPADDING", (0, 0), (-1, -1), 7),
        ("LINEBELOW", (0, 0), (-1, 0), .6, NAVY),
        ("LINEBELOW", (0, 1), (-1, -1), .35, BORDER),
    ]))
    return table


def parse_body(text: str) -> tuple[list, list[Diagram]]:
    lines = text.splitlines()
    start = next(i for i, line in enumerate(lines) if line.startswith("## "))
    story = []
    diagrams = []
    maintenance_start = None
    i = start
    while i < len(lines):
        line = lines[i].strip()
        if not line:
            i += 1
            continue
        if line.startswith("### "):
            story.extend([CondPageBreak(80), heading(line[4:], style=H2)])
            i += 1
        elif line.startswith("## "):
            section = re.match(r"## (\d+)\.", line)
            if section[1] == "12":
                maintenance_start = len(story)
            story.extend([CondPageBreak(115), heading(line[3:], f"section-{section[1]}")])
            i += 1
        elif line.startswith(TICK * 3):
            language = line[3:]
            i += 1
            block = []
            while i < len(lines) and lines[i].strip() != TICK * 3:
                block.append(lines[i])
                i += 1
            if i == len(lines):
                raise ValueError("Unclosed Markdown code block")
            i += 1
            if language == "mermaid":
                number = len(diagrams) + 1
                diagram = Diagram(number, DIAGRAM_TITLES[number - 1], "\n".join(block).strip())
                diagrams.append(diagram)
                story.append(Paragraph(
                    f'<link href="#figure-{number}" color="#007589">'
                    f"Figure {number}. {escape(diagram.title)} - see the diagram pages.</link>",
                    FIGURE_NOTE,
                ))
            else:
                story.append(Paragraph("<br/>".join(escape(row) for row in block), CODE))
        elif line.startswith("|"):
            table_lines = []
            while i < len(lines) and lines[i].strip().startswith("|"):
                table_lines.append(lines[i])
                i += 1
            story.append(markdown_table(table_lines))
        elif re.match(r"^(- |\d+\. )", line):
            match = re.match(r"^(-|\d+\.) (.*)", line)
            marker, value = match.groups()
            i += 1
            continuation = [value]
            while i < len(lines) and lines[i].startswith("  ") and lines[i].strip():
                continuation.append(lines[i].strip())
                i += 1
            item = para(" ".join(continuation), BULLET)
            item.bulletText = "\u2022" if marker == "-" else marker
            story.append(item)
        else:
            paragraph = [line]
            i += 1
            while i < len(lines) and lines[i].strip() and not re.match(r"^(#|\||- |\d+\. )", lines[i]) and not lines[i].startswith(TICK * 3):
                paragraph.append(lines[i].strip())
                i += 1
            story.append(para(" ".join(paragraph)))
    if len(diagrams) != 4:
        raise ValueError(f"Expected four architecture diagrams, found {len(diagrams)}")
    if maintenance_start is not None:
        story[maintenance_start:] = [KeepTogether(story[maintenance_start:])]
    return story, diagrams


def main() -> None:
    markdown = SOURCE.read_text(encoding="utf-8")
    version = re.search(r"\*\*Application version:\*\* ([^\n]+)", markdown)[1].strip()
    updated = re.search(r"\*\*Updated:\*\* ([^\n]+)", markdown)[1].strip()
    platform = re.search(r"\*\*Target:\*\* ([^\n]+)", markdown)[1].strip()
    implementation = re.search(r"\*\*Implementation:\*\* ([^\n]+)", markdown)[1].strip()
    framework = re.search(r"\*\*Main application framework:\*\* ([^\n]+)", markdown)[1].strip()
    body, diagrams = parse_body(markdown)
    scratch_root = ROOT / "tmp" / "pdfs"
    scratch_root.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="architecture-", dir=scratch_root) as temporary:
        scratch = Path(temporary)
        for diagram in diagrams:
            if diagram.source.startswith("flowchart"):
                make_graphviz(diagram, scratch)
            elif not diagram.source.startswith("sequenceDiagram"):
                raise ValueError("Unsupported Mermaid diagram type")

        story = [
            Spacer(1, 26 * mm),
            para("APPLICATION ARCHITECTURE", ParagraphStyle(
                "Eyebrow", parent=BODY, fontName=BOLD, fontSize=11, textColor=TEAL, spaceAfter=18,
            )),
            Paragraph("MultiExplorer<br/>Application Architecture", TITLE_STYLE),
            para(f"Version {version}  |  {updated}", ParagraphStyle(
                "Version", parent=BODY, fontSize=15, leading=20, textColor=BLUE, spaceAfter=28,
            )),
            Paragraph("<br/>".join(inline(value) for value in (platform, implementation, framework)), ParagraphStyle(
                "Platform", parent=BODY, fontSize=12, leading=18, spaceAfter=24,
            )),
        ]
        preface = markdown[markdown.index("This document describes"):markdown.index("## 1.")]
        for paragraph in re.split(r"\n\s*\n", preface.strip()):
            story.append(para(" ".join(paragraph.splitlines())))
        story += [
            Spacer(1, 18 * mm),
            para(
                "A source-linked reference covering runtime ownership, Windows Shell apartments, "
                "accessible keyboard navigation, command availability, managed views, "
                "file-operation IPC and release packaging.", SMALL,
            ),
            PageBreak(),
            heading("Contents"),
        ]
        toc = TableOfContents()
        toc.levelStyles = [TOC_STYLE]
        story += [toc, Spacer(1, 12 * mm), para(
            "The four diagrams are reproduced as vector figures at the end of this document. "
            "Contents entries, figure references and source links are clickable.", SMALL,
        ), PageBreak()]
        story.extend(body)

        placements = []
        diagram_info = []
        max_diagram_height = 137 * mm
        for diagram in diagrams:
            story += [NextPageTemplate("Landscape"), PageBreak()]
            story.append(heading(f"Figure {diagram.number}. {diagram.title}", f"figure-{diagram.number}"))
            if diagram.pdf:
                figure = GraphDiagram(diagram, placements, max_diagram_height)
                size = 14 * figure.scale
                note = "Solid arrows show calls or ownership; dashed arrows show asynchronous file exchanges."
            else:
                figure = SequenceDiagram(diagram, max_diagram_height)
                size = 10 * figure.scale
                note = "Time runs down the page. Each vertical lifeline identifies an owning component or apartment."
            story.append(figure)
            story.append(para(note, CAPTION))
            diagram_info.append({"figure": diagram.number, "minimum_label_size_pt": round(size, 2)})

        temporary_pdf = scratch / "architecture-layout.pdf"
        document = ArchitectureDocument(temporary_pdf, version, updated, placements)
        document.multiBuild(story)
        with pymupdf.open(temporary_pdf) as pdf:
            for placement in placements:
                diagram = diagrams[placement["figure"] - 1]
                page = pdf[placement["page"]]
                x0, y0, x1, y1 = placement["rect"]
                rectangle = pymupdf.Rect(x0, page.rect.height - y1, x1, page.rect.height - y0)
                with pymupdf.open(diagram.pdf) as vector:
                    page.show_pdf_page(rectangle, vector, 0)
            pdf.set_metadata({
                "title": TITLE,
                "author": "MultiExplorer",
                "subject": f"Application architecture, version {version}; updated {updated}",
                "keywords": "MultiExplorer, architecture, WinForms, accessibility, Windows Shell, MSI",
                "creator": "Generate-ArchitectureDocument.py",
            })
            final_pdf = scratch / OUTPUT.name
            pdf.save(final_pdf, garbage=4, deflate=True)
        shutil.copyfile(final_pdf, OUTPUT)
        shutil.copyfile(final_pdf, ROOT_COPY)
        with pymupdf.open(OUTPUT) as pdf:
            print(json.dumps({
                "version": version, "pages": len(pdf),
                "outputs": [str(OUTPUT), str(ROOT_COPY)],
                "diagrams": diagram_info,
                "outline_entries": len(pdf.get_toc()),
            }, indent=2))


if __name__ == "__main__":
    main()
