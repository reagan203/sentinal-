// Jira Cloud REST API v3 takes issue descriptions and comment bodies only as
// Atlassian Document Format (ADF), not wiki markup. These helpers build ADF nodes.

export function text(value, marks) {
  const s = value == null ? "" : String(value);
  if (s.length === 0) return null; // ADF rejects empty text nodes
  return marks && marks.length ? { type: "text", text: s, marks } : { type: "text", text: s };
}

export const strong = (value) => text(value, [{ type: "strong" }]);
export const code = (value) => text(value, [{ type: "code" }]);
export const link = (value, href) => text(value, [{ type: "link", attrs: { href } }]);

export function paragraph(...content) {
  return { type: "paragraph", content: content.flat().filter(Boolean) };
}

export function heading(level, value) {
  return { type: "heading", attrs: { level }, content: [text(value) || text(" ")] };
}

export function bulletList(items) {
  const content = items
    .filter(Boolean)
    .map((item) => ({ type: "listItem", content: [paragraph(...[].concat(item))] }));
  return content.length ? { type: "bulletList", content } : null;
}

export function codeBlock(value) {
  const t = text(value);
  return t ? { type: "codeBlock", content: [t] } : null;
}

export function rule() {
  return { type: "rule" };
}

export function doc(...content) {
  const nodes = content.flat().filter(Boolean);
  return { type: "doc", version: 1, content: nodes.length ? nodes : [paragraph()] };
}

// Inline markdown: `code` spans and **bold**; everything else stays plain text.
function inline(line) {
  const nodes = [];
  const parts = line.split(/(`[^`]+`|\*\*[^*]+\*\*)/);
  for (const part of parts) {
    if (!part) continue;
    if (part.startsWith("`") && part.endsWith("`")) nodes.push(code(part.slice(1, -1)));
    else if (part.startsWith("**") && part.endsWith("**")) nodes.push(strong(part.slice(2, -2)));
    else nodes.push(text(part));
  }
  return nodes.filter(Boolean);
}

// Enough markdown for Sentinel's incident report: headings, bullet lists, fenced code, tables and paragraphs.
export function markdownToAdf(markdown) {
  const lines = String(markdown || "").replace(/\r\n/g, "\n").split("\n");
  const blocks = [];
  let para = [];
  let bullets = [];
  let table = [];

  const flushPara = () => {
    if (para.length) blocks.push(paragraph(...inline(para.join(" "))));
    para = [];
  };
  const flushBullets = () => {
    if (bullets.length) {
      blocks.push({
        type: "bulletList",
        content: bullets.map((b) => ({ type: "listItem", content: [paragraph(...inline(b))] })),
      });
    }
    bullets = [];
  };
  const flushTable = () => {
    if (table.length) blocks.push(codeBlock(table.join("\n")));
    table = [];
  };
  const flushAll = () => {
    flushPara();
    flushBullets();
    flushTable();
  };

  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    const trimmed = line.trim();

    if (trimmed.startsWith("```")) {
      flushAll();
      const body = [];
      for (i++; i < lines.length && !lines[i].trim().startsWith("```"); i++) body.push(lines[i]);
      blocks.push(codeBlock(body.join("\n")));
      continue;
    }

    const h = /^(#{1,6})\s+(.*)$/.exec(trimmed);
    if (h) {
      flushAll();
      blocks.push(heading(h[1].length, h[2]));
      continue;
    }

    const b = /^[-*]\s+(.*)$/.exec(trimmed);
    if (b) {
      flushPara();
      flushTable();
      bullets.push(b[1]);
      continue;
    }

    if (trimmed.startsWith("|")) {
      flushPara();
      flushBullets();
      table.push(trimmed);
      continue;
    }

    if (trimmed === "") {
      flushAll();
      continue;
    }

    flushBullets();
    flushTable();
    para.push(trimmed);
  }
  flushAll();

  return doc(blocks);
}
