const SKIP = new Set(["SCRIPT", "STYLE", "META", "LINK", "NOSCRIPT", "XML", "HEAD"]);

export function clipboardToMarkdown(html, plain) {
  const normalizedPlain = normalizeNewlines(plain || "");
  if (html && hasStructuredHtml(html)) {
    try {
      const md = htmlToMarkdown(html);
      if (md.trim()) {
        return md;
      }
    } catch {
      /* fall through to plain */
    }
  }

  if (!normalizedPlain) {
    return null;
  }

  return tsvToMarkdown(normalizedPlain);
}

export function htmlToMarkdown(html) {
  const fragment = extractFragment(html);
  const doc = new DOMParser().parseFromString(fragment, "text/html");
  const root = doc.body || doc;
  const md = renderNodes(root.childNodes, { pre: false }).replace(/[ \t]+\n/g, "\n");
  return collapseBlankLines(normalizeGfmTables(md)).trim() + "\n";
}

function hasStructuredHtml(html) {
  return /<(table|tr|td|th|p|br|div|h[1-6]|ul|ol|li|pre|code|blockquote|strong|b|em|i)\b/i.test(html);
}

function extractFragment(html) {
  const start = html.indexOf("<!--StartFragment-->");
  const end = html.indexOf("<!--EndFragment-->");
  if (start >= 0 && end > start) {
    return html.slice(start + "<!--StartFragment-->".length, end);
  }
  return html;
}

function renderNodes(nodes, ctx) {
  let out = "";
  for (const node of nodes) {
    out += renderNode(node, ctx);
  }
  return out;
}

function renderNode(node, ctx) {
  if (!node) {
    return "";
  }

  if (node.nodeType === Node.TEXT_NODE) {
    const raw = node.nodeValue || "";
    if (ctx.pre) {
      return raw.replace(/\r\n?/g, "\n");
    }
    if (!raw.trim()) {
      return raw.includes("\n") ? " " : "";
    }
    return collapseInline(raw);
  }

  if (node.nodeType !== Node.ELEMENT_NODE) {
    return "";
  }

  const tag = node.tagName;
  if (SKIP.has(tag) || tag.includes(":")) {
    return tag === "O:P" ? "" : "";
  }

  if (tag === "BR") {
    return "\n";
  }

  if (tag === "HR") {
    return "\n\n---\n\n";
  }

  if (tag === "PRE") {
    const lang = languageClass(node) || languageClass(node.querySelector("code"));
    const code = node.textContent.replace(/\r\n?/g, "\n").replace(/\n$/, "");
    return `\n\n\`\`\`${lang}\n${code}\n\`\`\`\n\n`;
  }

  if (tag === "CODE" && node.parentElement?.tagName !== "PRE") {
    return "`" + collapseInline(node.textContent).replace(/`/g, "\\`") + "`";
  }

  if (tag === "TABLE") {
    return convertTable(node);
  }

  if (tag === "UL") {
    return "\n\n" + renderList(node, false) + "\n";
  }

  if (tag === "OL") {
    return "\n\n" + renderList(node, true) + "\n";
  }

  if (tag === "LI") {
    return renderNodes(node.childNodes, ctx).trim();
  }

  if (/^H[1-6]$/.test(tag)) {
    const level = Number(tag[1]);
    const text = renderNodes(node.childNodes, ctx).replace(/\n+/g, " ").trim();
    return `\n\n${"#".repeat(level)} ${text}\n\n`;
  }

  if (tag === "BLOCKQUOTE") {
    const inner = renderNodes(node.childNodes, ctx).trim();
    const quoted = inner
      .split("\n")
      .map((line) => (line ? `> ${line}` : ">"))
      .join("\n");
    return `\n\n${quoted}\n\n`;
  }

  if (tag === "A") {
    const href = node.getAttribute("href") || "";
    const text = renderNodes(node.childNodes, ctx).trim() || href;
    if (!href || href.startsWith("javascript:")) {
      return text;
    }
    return `[${text}](${href})`;
  }

  if (tag === "STRONG" || tag === "B") {
    const text = renderNodes(node.childNodes, ctx).trim();
    return text ? `**${text}**` : "";
  }

  if (tag === "EM" || tag === "I") {
    const text = renderNodes(node.childNodes, ctx).trim();
    return text ? `*${text}*` : "";
  }

  if (tag === "P" || tag === "DIV" || tag === "SECTION" || tag === "ARTICLE") {
    const inner = renderNodes(node.childNodes, ctx).trim();
    return inner ? `\n\n${inner}\n\n` : "\n";
  }

  if (tag === "TR" || tag === "THEAD" || tag === "TBODY" || tag === "TFOOT") {
    return renderNodes(node.childNodes, ctx);
  }

  return renderNodes(node.childNodes, ctx);
}

function renderList(list, ordered) {
  const items = [...list.children].filter((el) => el.tagName === "LI");
  const chunks = [];
  let current = [];
  let index = 0;

  const flushList = () => {
    if (current.length === 0) {
      return;
    }
    chunks.push(current.join("\n"));
    current = [];
  };

  for (const li of items) {
    const body = renderNodes(li.childNodes, { pre: false }).trim();
    const { item, table } = peelTrailingTable(body);
    const bullet = ordered ? `${index + 1}. ` : "- ";
    index += 1;
    const itemText = item
      .split("\n")
      .map((line, lineIndex) => (lineIndex === 0 ? line : `  ${line.trimStart()}`))
      .join("\n");
    current.push(bullet + itemText);
    if (table) {
      flushList();
      chunks.push(table);
      index = 0;
    }
  }

  flushList();
  return "\n\n" + chunks.join("\n\n") + "\n\n";
}

function peelTrailingTable(body) {
  const lines = body.split("\n");
  let i = 0;
  while (i < lines.length && !looksLikeTableLine(lines[i])) {
    i += 1;
  }
  if (i === lines.length) {
    return { item: body, table: "" };
  }
  const item = lines.slice(0, i).join("\n").trim();
  const table = lines.slice(i).map((line) => line.trim()).join("\n").trim();
  return { item, table };
}

function convertTable(table) {
  const rows = [...table.querySelectorAll("tr")].map((tr) =>
    [...tr.children]
      .filter((cell) => cell.tagName === "TH" || cell.tagName === "TD")
      .map((cell) =>
        renderNodes(cell.childNodes, { pre: false })
          .replace(/\n+/g, " ")
          .replace(/\|/g, "\\|")
          .trim()
      )
  ).filter((row) => row.length > 0);

  if (rows.length === 0) {
    return "\n";
  }

  const width = Math.max(...rows.map((r) => r.length));
  const padded = rows.map((row) => {
    const next = row.slice();
    while (next.length < width) {
      next.push("");
    }
    return next;
  });

  const header = padded[0];
  const sep = header.map(() => "---");
  const body = padded.slice(1);
  const lines = [
    `| ${header.join(" | ")} |`,
    `| ${sep.join(" | ")} |`,
    ...body.map((row) => `| ${row.join(" | ")} |`)
  ];
  return `\n\n${lines.join("\n")}\n\n`;
}

function languageClass(el) {
  if (!el) {
    return "";
  }
  const cls = el.getAttribute("class") || "";
  const match = cls.match(/(?:language|lang)-([A-Za-z0-9+#]+)/);
  if (match) {
    const lang = match[1].toLowerCase();
    if (lang === "c#" || lang === "cs") {
      return "csharp";
    }
    return lang;
  }
  return "";
}

function collapseInline(text) {
  return text.replace(/\r\n?/g, "\n").replace(/[ \t\f\v]+/g, " ");
}

function collapseBlankLines(text) {
  return text.replace(/\n{3,}/g, "\n\n");
}

function normalizeNewlines(text) {
  return String(text || "").replace(/\r\n?/g, "\n");
}

function tsvToMarkdown(plain) {
  const lines = plain.replace(/\n+$/, "").split("\n");
  if (lines.length >= 2 && lines.every((line) => line.includes("\t"))) {
    const rows = lines.map((line) => line.split("\t").map((cell) => cell.replace(/\|/g, "\\|").trim()));
    const width = Math.max(...rows.map((r) => r.length));
    const padded = rows.map((row) => {
      const next = row.slice();
      while (next.length < width) {
        next.push("");
      }
      return next;
    });
    const header = padded[0];
    const sep = header.map(() => "---");
    return [
      `| ${header.join(" | ")} |`,
      `| ${sep.join(" | ")} |`,
      ...padded.slice(1).map((row) => `| ${row.join(" | ")} |`),
      ""
    ].join("\n");
  }
  return plain.endsWith("\n") ? plain : plain + (plain ? "\n" : "");
}

export function insertText(value, start, end, chunk) {
  const next = value.slice(0, start) + chunk + value.slice(end);
  const caret = start + chunk.length;
  return { next, caret };
}

export function normalizeGfmTables(source) {
  const lines = String(source ?? "").replace(/\r\n/g, "\n").split("\n");
  const out = [];
  let inFence = false;
  let i = 0;
  while (i < lines.length) {
    const line = lines[i];
    if (line.trimStart().startsWith("```")) {
      inFence = !inFence;
      out.push(line);
      i += 1;
      continue;
    }

    if (!inFence) {
      const taken = takeTableBlock(lines, i);
      if (taken) {
        if (out.length > 0 && out[out.length - 1].trim() !== "") {
          out.push("");
        }
        out.push(...taken.rows);
        i = taken.next;
        if (i < lines.length && lines[i].trim() !== "") {
          out.push("");
        }
        continue;
      }
    }

    out.push(line);
    i += 1;
  }
  return out.join("\n");
}

function takeTableBlock(lines, start) {
  const first = stripListMarker(lines[start]);
  if (!looksLikeTableLine(first)) {
    return null;
  }

  const raw = [];
  let i = start;
  while (i < lines.length) {
    const stripped = stripListMarker(lines[i]);
    if (!looksLikeTableLine(stripped) && !isSeparatorRow(stripped)) {
      break;
    }
    raw.push(stripped);
    i += 1;
  }

  if (raw.length < 2) {
    return null;
  }

  return { rows: formatGfmTable(raw), next: i };
}

function stripListMarker(line) {
  return line.replace(/^\s*(?:[-*+]|\d+[.)])\s+/, "").trim();
}

function looksLikeTableLine(line) {
  const t = line.trim();
  if (!t || t.startsWith("```") || t.startsWith(">")) {
    return false;
  }
  const pipes = (t.match(/\|/g) || []).length;
  return pipes >= 2 || isSeparatorRow(t);
}

function isSeparatorRow(line) {
  const t = line.trim();
  if (!t.includes("-")) {
    return false;
  }
  const inner = t.replace(/^\|/, "").replace(/\|$/, "");
  const cells = inner.split("|");
  return cells.length > 0 && cells.every((cell) => /^\s*:?-{2,}:?\s*$/.test(cell));
}

function formatGfmTable(rawRows) {
  const parsed = rawRows.map(parseTableRow);
  const width = Math.max(1, ...parsed.map((row) => row.cells.length));
  const padded = parsed.map((row) => {
    const cells = row.cells.slice();
    while (cells.length < width) {
      cells.push("");
    }
    return { ...row, cells: cells.slice(0, width) };
  });

  const header = padded.find((row) => !row.separator) ?? padded[0];
  const body = padded.filter((row) => row !== header && !row.separator);
  const fmt = (cells) => `| ${cells.map((cell) => cell.replace(/\s+/g, " ").trim()).join(" | ")} |`;
  const sep = `| ${header.cells.map(() => "---").join(" | ")} |`;
  return [fmt(header.cells), sep, ...body.map((row) => fmt(row.cells))];
}

function parseTableRow(line) {
  const t = line.trim();
  if (isSeparatorRow(t)) {
    const inner = t.replace(/^\|/, "").replace(/\|$/, "");
    return { separator: true, cells: inner.split("|").map((cell) => cell.trim()) };
  }
  let parts = t.split("|");
  if (t.startsWith("|")) {
    parts = parts.slice(1);
  }
  if (t.endsWith("|")) {
    parts = parts.slice(0, -1);
  }
  return { separator: false, cells: parts.map((cell) => cell.trim()) };
}
