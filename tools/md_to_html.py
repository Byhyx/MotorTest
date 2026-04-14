#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Minimal Markdown -> HTML converter for project docs.

This script intentionally avoids third-party dependencies so it can run in
offline build environments.
"""

from __future__ import annotations

import html
import os
import re
import shutil
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Iterable


@dataclass
class Heading:
    level: int
    text: str
    anchor: str


HEADING_RE = re.compile(r"^(#{1,6})\s+(.*)$")
TABLE_ALIGN_RE = re.compile(r"^\s*\|?[\s:-]+\|[\s:|-]*$")
UL_RE = re.compile(r"^\s*[-*+]\s+(.*)$")
OL_RE = re.compile(r"^\s*\d+\.\s+(.*)$")
QUOTE_RE = re.compile(r"^\s*>\s?(.*)$")
HR_RE = re.compile(r"^\s*([-*_]\s*){3,}$")
LINK_RE = re.compile(r"\[([^\]]+)\]\(([^)]+)\)")
BOLD_RE = re.compile(r"\*\*(.+?)\*\*")
ITALIC_RE = re.compile(r"(?<!\*)\*(?!\*)(.+?)(?<!\*)\*(?!\*)")
CODE_RE = re.compile(r"`([^`]+)`")
DEFAULT_MD = Path("docs") / "使用说明书.md"
DEFAULT_HTML = Path("docs") / "使用说明书.html"


def slugify(text: str, used: set[str]) -> str:
    raw = text.strip().lower()
    raw = re.sub(r"\s+", "-", raw)
    raw = re.sub(r"[^\w\u4e00-\u9fff\-]", "", raw)
    if not raw:
        raw = "section"
    base = raw
    idx = 2
    while raw in used:
        raw = f"{base}-{idx}"
        idx += 1
    used.add(raw)
    return raw


def parse_inline(text: str) -> str:
    escaped = html.escape(text, quote=False)
    escaped = LINK_RE.sub(r'<a href="\2">\1</a>', escaped)
    escaped = CODE_RE.sub(r"<code>\1</code>", escaped)
    escaped = BOLD_RE.sub(r"<strong>\1</strong>", escaped)
    escaped = ITALIC_RE.sub(r"<em>\1</em>", escaped)
    return escaped


def build_toc(headings: Iterable[Heading]) -> str:
    rows: list[str] = []
    for h in headings:
        if h.level > 3:
            continue
        cls = f"lv{h.level}"
        rows.append(f'<li class="{cls}"><a href="#{h.anchor}">{html.escape(h.text)}</a></li>')
    if not rows:
        return ""
    return (
        "<aside class=\"toc\">"
        "<h2>目录</h2>"
        "<ul>"
        + "".join(rows)
        + "</ul>"
        "</aside>"
    )


def render_markdown(md: str) -> tuple[str, list[Heading]]:
    lines = md.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    out: list[str] = []
    headings: list[Heading] = []
    used_anchors: set[str] = set()

    in_code = False
    code_lang = ""
    in_ul = False
    in_ol = False
    in_table = False
    table_rows: list[list[str]] = []

    def close_lists() -> None:
        nonlocal in_ul, in_ol
        if in_ul:
            out.append("</ul>")
            in_ul = False
        if in_ol:
            out.append("</ol>")
            in_ol = False

    def close_table() -> None:
        nonlocal in_table, table_rows
        if not in_table:
            return
        if table_rows:
            header = table_rows[0]
            body = table_rows[1:]
            out.append("<table>")
            out.append("<thead><tr>")
            out.extend(f"<th>{parse_inline(c)}</th>" for c in header)
            out.append("</tr></thead>")
            if body:
                out.append("<tbody>")
                for row in body:
                    out.append("<tr>")
                    out.extend(f"<td>{parse_inline(c)}</td>" for c in row)
                    out.append("</tr>")
                out.append("</tbody>")
            out.append("</table>")
        table_rows = []
        in_table = False

    idx = 0
    while idx < len(lines):
        line = lines[idx]

        if in_code:
            if line.startswith("```"):
                cls = f' class="language-{html.escape(code_lang)}"' if code_lang else ""
                joined = "\n".join(code_buffer)
                out.append(f"<pre><code{cls}>{html.escape(joined)}</code></pre>")
                in_code = False
                code_lang = ""
                code_buffer = []
                idx += 1
                continue
            code_buffer.append(line)
            idx += 1
            continue

        if line.startswith("```"):
            close_lists()
            close_table()
            in_code = True
            code_lang = line[3:].strip()
            code_buffer: list[str] = []
            idx += 1
            continue

        if not line.strip():
            close_lists()
            close_table()
            idx += 1
            continue

        if HR_RE.match(line):
            close_lists()
            close_table()
            out.append("<hr/>")
            idx += 1
            continue

        # Table detection: current line contains "|" and next line is align row.
        if "|" in line and idx + 1 < len(lines) and TABLE_ALIGN_RE.match(lines[idx + 1]):
            close_lists()
            close_table()
            in_table = True
            header = [part.strip() for part in line.strip().strip("|").split("|")]
            table_rows.append(header)
            idx += 2  # Skip align row.
            while idx < len(lines):
                row_line = lines[idx]
                if not row_line.strip() or "|" not in row_line:
                    break
                row = [part.strip() for part in row_line.strip().strip("|").split("|")]
                # Normalize row length.
                while len(row) < len(header):
                    row.append("")
                if len(row) > len(header):
                    row = row[:len(header)]
                table_rows.append(row)
                idx += 1
            close_table()
            continue

        m = HEADING_RE.match(line)
        if m:
            close_lists()
            close_table()
            level = len(m.group(1))
            text = m.group(2).strip()
            anchor = slugify(text, used_anchors)
            headings.append(Heading(level=level, text=text, anchor=anchor))
            out.append(f'<h{level} id="{anchor}">{parse_inline(text)}</h{level}>')
            idx += 1
            continue

        m = QUOTE_RE.match(line)
        if m:
            close_lists()
            close_table()
            out.append(f"<blockquote>{parse_inline(m.group(1).strip())}</blockquote>")
            idx += 1
            continue

        m = UL_RE.match(line)
        if m:
            if in_ol:
                out.append("</ol>")
                in_ol = False
            if not in_ul:
                out.append("<ul>")
                in_ul = True
            out.append(f"<li>{parse_inline(m.group(1).strip())}</li>")
            idx += 1
            continue

        m = OL_RE.match(line)
        if m:
            if in_ul:
                out.append("</ul>")
                in_ul = False
            if not in_ol:
                out.append("<ol>")
                in_ol = True
            out.append(f"<li>{parse_inline(m.group(1).strip())}</li>")
            idx += 1
            continue

        close_lists()
        close_table()
        out.append(f"<p>{parse_inline(line.strip())}</p>")
        idx += 1

    close_lists()
    close_table()
    return "\n".join(out), headings


def render_document(title: str, body_html: str, toc_html: str) -> str:
    return f"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <title>{html.escape(title)}</title>
  <style>
    :root {{
      --bg: #f5f7fb;
      --card: #ffffff;
      --text: #1f2937;
      --muted: #6b7280;
      --primary: #0f4c81;
      --line: #e5e7eb;
      --table-head: #164e86;
      --table-alt: #f8fafc;
    }}
    * {{ box-sizing: border-box; }}
    body {{
      margin: 0;
      padding: 24px;
      background: var(--bg);
      color: var(--text);
      font-family: "Microsoft YaHei", "Segoe UI", sans-serif;
      line-height: 1.7;
    }}
    .container {{
      max-width: 1160px;
      margin: 0 auto;
      background: var(--card);
      border: 1px solid var(--line);
      border-radius: 12px;
      padding: 24px 28px;
    }}
    .toc {{
      border: 1px solid var(--line);
      border-radius: 10px;
      padding: 12px 16px;
      margin-bottom: 20px;
      background: #fbfdff;
    }}
    .toc h2 {{ margin: 0 0 8px 0; font-size: 20px; color: var(--primary); }}
    .toc ul {{ list-style: none; padding-left: 0; margin: 0; }}
    .toc li {{ margin: 4px 0; }}
    .toc li.lv3 {{ margin-left: 12px; }}
    .toc a {{ color: var(--primary); text-decoration: none; }}
    .toc a:hover {{ text-decoration: underline; }}
    h1, h2, h3, h4 {{ color: var(--primary); margin-top: 24px; margin-bottom: 10px; }}
    h1 {{ font-size: 30px; margin-top: 0; }}
    h2 {{ font-size: 24px; border-bottom: 2px solid var(--line); padding-bottom: 4px; }}
    h3 {{ font-size: 20px; }}
    p {{ margin: 10px 0; }}
    ul, ol {{ margin: 8px 0 12px 22px; }}
    code {{
      background: #f1f5f9;
      border: 1px solid #e2e8f0;
      border-radius: 4px;
      padding: 1px 5px;
      font-family: Consolas, "Courier New", monospace;
      color: #0f172a;
    }}
    pre {{
      background: #0f172a;
      color: #f8fafc;
      border-radius: 8px;
      padding: 12px;
      overflow: auto;
    }}
    pre code {{ background: transparent; border: none; color: inherit; padding: 0; }}
    table {{
      width: 100%;
      border-collapse: collapse;
      margin: 12px 0 18px 0;
      border: 1px solid var(--line);
    }}
    th, td {{
      border: 1px solid var(--line);
      padding: 8px 10px;
      vertical-align: top;
      text-align: left;
    }}
    th {{
      background: var(--table-head);
      color: #fff;
    }}
    tbody tr:nth-child(even) {{ background: var(--table-alt); }}
    blockquote {{
      margin: 12px 0;
      padding: 8px 12px;
      border-left: 4px solid #94a3b8;
      color: #334155;
      background: #f8fafc;
    }}
    hr {{ border: none; border-top: 1px solid var(--line); margin: 20px 0; }}
    .footer {{
      margin-top: 30px;
      color: var(--muted);
      font-size: 13px;
    }}
  </style>
</head>
<body>
  <div class="container">
    {toc_html}
    {body_html}
    <div class="footer">Generated by tools/md_to_html.py</div>
  </div>
</body>
</html>
"""


def generate(src: Path, dst: Path) -> int:
    if not src.exists():
        print(f"[Error] Markdown file not found: {src}")
        return 1

    text = src.read_text(encoding="utf-8")
    body, headings = render_markdown(text)
    title = headings[0].text if headings else src.stem
    toc = build_toc(headings)
    doc = render_document(title, body, toc)

    dst.parent.mkdir(parents=True, exist_ok=True)
    dst.write_text(doc, encoding="utf-8", newline="\n")
    print(f"[OK] Generated: {dst}")
    return 0


def main() -> int:
    args = sys.argv[1:]
    if not args:
        return generate(DEFAULT_MD, DEFAULT_HTML)

    if len(args) == 2 and args[0] == "--copy-to":
        output_dir = Path(args[1])
        ret = generate(DEFAULT_MD, DEFAULT_HTML)
        if ret != 0:
            return ret

        output_dir.mkdir(parents=True, exist_ok=True)
        dst = output_dir / DEFAULT_HTML.name
        shutil.copyfile(DEFAULT_HTML, dst)
        print(f"[OK] Copied manual HTML to: {dst}")
        return 0

    if len(args) == 2:
        return generate(Path(args[0]), Path(args[1]))

    print("Usage:")
    print("  python tools/md_to_html.py")
    print("  python tools/md_to_html.py <input.md> <output.html>")
    print("  python tools/md_to_html.py --copy-to <output_dir>")
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
