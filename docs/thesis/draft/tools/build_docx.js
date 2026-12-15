// Builds thesis-draft.docx in the FCSE LaTeX-template look (needs the npm package "docx" on NODE_PATH).
const fs = require("fs");
const path = require("path");
const d = require("docx");
const content = require("./content.js");

const ROOT = path.join(__dirname, "..");
const OUT = path.join(ROOT, "thesis-draft.docx");
const SERIF = "CMU Serif", MONO = "CMU Typewriter Text";
const TEXT_W = 9071;                       // 16 cm in DXA
const CM = 567;                            // DXA per cm
const PX_PER_CM = 96 / 2.54;

// ------------------------------------------------------------------ numbering pass
const nums = { fig: {}, code: {}, tab: {}, eq: {}, sec: {}, cite: {} };
const citeOrder = [];
(function number() {
  let ch = 0, s2 = 0, s3 = 0, f = 0, c = 0, t = 0, e = 0;
  const scanCites = (txt) => {
    if (typeof txt !== "string") return;
    for (const m of txt.matchAll(/\{cite:([^}]+)\}/g))
      for (const k of m[1].split(",").map((x) => x.trim()))
        if (!(k in nums.cite)) { citeOrder.push(k); nums.cite[k] = citeOrder.length; }
  };
  for (const b of content.body) {
    if (b.t === "h1") { ch++; s2 = 0; s3 = 0; if (b.key) nums.sec[b.key] = `${ch}`; }
    if (b.t === "h2") { s2++; s3 = 0; if (b.key) nums.sec[b.key] = `${ch}.${s2}`; }
    if (b.t === "h3") { s3++; if (b.key) nums.sec[b.key] = `${ch}.${s2}.${s3}`; }
    if (b.t === "fig" || b.t === "ph") nums.fig[b.id] = ++f;
    if (b.t === "code") nums.code[b.id] = ++c;
    if (b.t === "tab") nums.tab[b.id] = ++t;
    if (b.t === "eq") nums.eq[b.id] = ++e;
    scanCites(b.text); scanCites(b.cap);
    (b.items || []).forEach(scanCites);
    (b.rows || []).forEach((r) => r.forEach(scanCites));
  }
  for (const k of Object.keys(content.bib)) if (!(k in nums.cite)) { citeOrder.push(k); nums.cite[k] = citeOrder.length; }
})();

function resolve(txt) {
  return txt
    .replace(/\{(fig|code|tab|eq|sec):([^}]+)\}/g, (m, kind, key) => {
      const n = nums[kind][key];
      if (n === undefined) throw new Error(`unknown ref ${m}`);
      return { eq: `(${n})`, fig: `Figure ${n}`, code: `Code ${n}`, tab: `Table ${n}`, sec: String(n) }[kind];
    })
    .replace(/\{cite:([^}]+)\}/g, (m, keys) =>
      "[" + keys.split(",").map((k) => { const n = nums.cite[k.trim()]; if (!n) throw new Error(`unknown cite ${k}`); return n; }).join(", ") + "]");
}

// ------------------------------------------------------------------ inline runs
// **bold**  *italic*  ~mono~  {{highlighted placeholder}}  _{sub}  ^{sup}
function runs(txt, base = {}) {
  const out = [];
  const re = /(\*\*[^*]+\*\*|\*[^*]+\*|~[^~]+~|\{\{[^}]+\}\}|_\{[^}]+\}|\^\{[^}]+\})/g;
  let last = 0;
  const text = resolve(txt);
  for (const m of text.matchAll(re)) {
    if (m.index > last) out.push(new d.TextRun({ text: text.slice(last, m.index), ...base }));
    const s = m[0];
    if (s.startsWith("**")) out.push(new d.TextRun({ text: s.slice(2, -2), bold: true, ...base }));
    else if (s.startsWith("{{")) out.push(new d.TextRun({ text: s.slice(2, -2), highlight: "yellow", ...base }));
    else if (s.startsWith("*")) out.push(new d.TextRun({ text: s.slice(1, -1), italics: true, ...base }));
    else if (s.startsWith("~")) out.push(new d.TextRun({ text: s.slice(1, -1), font: MONO, ...base, size: base.size ? base.size - 2 : 22 }));
    else if (s.startsWith("_{")) out.push(new d.TextRun({ text: s.slice(2, -1), subScript: true, ...base }));
    else if (s.startsWith("^{")) out.push(new d.TextRun({ text: s.slice(2, -1), superScript: true, ...base }));
    last = m.index + s.length;
  }
  if (last < text.length) out.push(new d.TextRun({ text: text.slice(last), ...base }));
  return out;
}

// ------------------------------------------------------------------ block builders
const caption = (label, txt, before = 100, after = 240, keepNext = false) => new d.Paragraph({
  style: "Caption", keepNext, spacing: { before, after },
  children: [new d.TextRun({ text: `${label}: ` }), ...runs(txt)],
});
const spacer = (pt = 6) => new d.Paragraph({ spacing: { before: 0, after: 0, line: pt * 20, lineRule: d.LineRuleType.EXACT }, children: [] });

function pngSize(file) {
  const b = fs.readFileSync(file);
  return { w: b.readUInt32BE(16), h: b.readUInt32BE(20), data: b };
}

function figure(b) {
  const file = path.join(ROOT, b.file);
  const { w, h, data } = pngSize(file);
  const designW = w / 2;
  const widthCm = Math.min(b.w || (designW / 800) * 16, 16);
  const px = widthCm * PX_PER_CM;
  return [
    new d.Paragraph({
      alignment: d.AlignmentType.CENTER, keepNext: true, spacing: { before: 160, after: 0 },
      children: [new d.ImageRun({ type: "png", data, transformation: { width: Math.round(px), height: Math.round(px * h / w) } })],
    }),
    caption(`Figure ${nums.fig[b.id]}`, b.cap),
  ];
}

const NONE = { style: d.BorderStyle.NONE, size: 0, color: "FFFFFF" };
const noBorders = { top: NONE, bottom: NONE, left: NONE, right: NONE, insideHorizontal: NONE, insideVertical: NONE };

function placeholder(b) {
  const w = Math.round(b.w * CM), h = Math.round(b.h * CM);
  const dash = { style: d.BorderStyle.DASHED, size: 8, color: "8C8C8C" };
  const p = (txt, o = {}) => new d.Paragraph({ alignment: d.AlignmentType.CENTER, spacing: { before: 0, after: 60 },
    children: [new d.TextRun({ text: txt, font: SERIF, color: "6E6E6E", size: 21, ...o })] });
  return [
    spacer(8),
    new d.Table({
      alignment: d.AlignmentType.CENTER, width: { size: w, type: d.WidthType.DXA }, columnWidths: [w],
      borders: noBorders,
      rows: [new d.TableRow({ height: { value: h, rule: d.HeightRule.EXACT }, cantSplit: true, children: [new d.TableCell({
        width: { size: w, type: d.WidthType.DXA }, verticalAlign: d.VerticalAlign.CENTER,
        shading: { fill: "F0F0F0", type: d.ShadingType.CLEAR, color: "auto" },
        borders: { top: dash, bottom: dash, left: dash, right: dash },
        children: [p("[ Screenshot placeholder ]", { bold: true, size: 22 }), p(b.desc, { italics: true }),
                   p(`${b.w} × ${b.h} cm  ·  ${b.px || "1920 × 1080 capture"}`, { size: 18 })],
      })] })],
    }),
    caption(`Figure ${nums.fig[b.id]}`, b.cap, 120),
  ];
}

// C# highlighting, LaTeX listings style.
const KW = new Set(("public private protected internal static readonly const void int float double bool string var new return if " +
  "else for foreach while in out ref class struct override using null true false this base break continue lock event byte long " +
  "object get set").split(" "));
const TYPES = new Set(("Vector2 Mathf Time List Dictionary IPEndPoint Buffer InputCommand Snapshot PathState PathKind ConnectionState " +
  "OnlineProtocol NetworkManager RelayHeaderCodec ClientInfo SocketFlags Action MonoBehaviour TickManager").split(" "));
function codeRuns(line) {
  const out = [];
  const re = /(\/\/.*$)|(\$?"(?:[^"\\]|\\.)*")|([A-Za-z_]\w*)|(\s+)|([^\sA-Za-z_"\/]+|\/)/g;
  for (const m of line.matchAll(re)) {
    const s = m[0];
    let o = {};
    if (m[1]) o = { color: "3F7F5F", italics: true };
    else if (m[2]) o = { color: "A31515" };
    else if (m[3] && KW.has(s)) o = { color: "1F3FBF", bold: true };
    else if (m[3] && TYPES.has(s)) o = { color: "2B7A8C" };
    out.push(new d.TextRun({ text: s, font: MONO, size: 18, ...o }));
  }
  return out;
}

function listing(b) {
  const lines = b.code.replace(/^\n|\n\s*$/g, "").split("\n");
  const numW = 440, codeW = TEXT_W - numW;
  const frame = { style: d.BorderStyle.SINGLE, size: 4, color: "7F7F7F" };
  const lp = { before: 0, after: 0, line: 222, lineRule: d.LineRuleType.EXACT };
  // Long listings may break across pages like lstlisting; short ones and both ends stay together.
  const keep = (i) => lines.length <= 45 || i < 3 || i >= lines.length - 4;
  const rows = lines.map((ln, i) => new d.TableRow({ cantSplit: true, children: [
    new d.TableCell({ width: { size: numW, type: d.WidthType.DXA }, borders: { top: NONE, bottom: NONE, left: NONE, right: NONE },
      margins: { top: 0, bottom: 0, left: 0, right: 130 },
      children: [new d.Paragraph({ alignment: d.AlignmentType.RIGHT, keepNext: keep(i), spacing: lp,
        children: [new d.TextRun({ text: String(i + 1), font: SERIF, size: 12, color: "8C8C8C" })] })] }),
    new d.TableCell({ width: { size: codeW, type: d.WidthType.DXA },
      borders: { left: frame, right: frame, top: i === 0 ? frame : NONE, bottom: i === lines.length - 1 ? frame : NONE },
      margins: { top: i === 0 ? 50 : 0, bottom: i === lines.length - 1 ? 50 : 0, left: 110, right: 110 },
      children: [new d.Paragraph({ keepNext: keep(i), spacing: lp, children: codeRuns(ln) })] }),
  ] }));
  return [
    spacer(8),
    new d.Table({ alignment: d.AlignmentType.CENTER, width: { size: TEXT_W, type: d.WidthType.DXA },
      columnWidths: [numW, codeW], borders: noBorders, rows }),
    caption(`Code ${nums.code[b.id]}`, b.cap, 120),
  ];
}

function table(b) {
  const widths = b.widths.map((c) => Math.round(c * CM));
  const total = widths.reduce((a, x) => a + x, 0);
  const rule = (sz) => ({ style: d.BorderStyle.SINGLE, size: sz, color: "000000" });
  const cell = (txt, j, i, head) => new d.TableCell({
    width: { size: widths[j], type: d.WidthType.DXA },
    margins: { top: 40, bottom: 40, left: 100, right: 100 },
    borders: { top: i === 0 ? rule(12) : NONE, bottom: head ? rule(6) : i === b.rows.length ? rule(12) : NONE, left: NONE, right: NONE },
    children: [new d.Paragraph({ alignment: (b.align && b.align[j] === "c") ? d.AlignmentType.CENTER : d.AlignmentType.LEFT,
      keepNext: true, spacing: { before: 0, after: 0, line: 250, lineRule: d.LineRuleType.AT_LEAST },
      children: runs(txt, { size: 21, bold: head ? true : undefined }) })],
  });
  const all = [b.head, ...b.rows];
  return [
    caption(`Table ${nums.tab[b.id]}`, b.cap, 200, 100, true),
    new d.Table({ alignment: d.AlignmentType.CENTER, width: { size: total, type: d.WidthType.DXA }, columnWidths: widths,
      borders: noBorders,
      rows: all.map((r, i) => new d.TableRow({ cantSplit: true, tableHeader: i === 0, children: r.map((c, j) => cell(c, j, i, i === 0)) })) }),
    spacer(10),
  ];
}

// Math helpers exposed to content.js through b.math(M).
const M = {
  r: (s) => new d.MathRun(s),
  frac: (n, den) => new d.MathFraction({ numerator: n, denominator: den }),
  sub: (base, s) => new d.MathSubScript({ children: base, subScript: s }),
  sup: (base, s) => new d.MathSuperScript({ children: base, superScript: s }),
  sum: (lo, hi, body) => new d.MathSum({ children: body, subScript: lo, superScript: hi }),
  paren: (c) => new d.MathRoundBrackets({ children: c }),
};
const ptab = (al) => new d.TextRun({ children: [new d.PositionalTab({ alignment: al, relativeTo: d.PositionalTabRelativeTo.MARGIN,
  leader: d.PositionalTabLeader.NONE })] });
function equation(b) {
  return new d.Paragraph({
    spacing: { before: 140, after: 140 }, keepLines: true,
    children: [ptab(d.PositionalTabAlignment.CENTER), new d.Math({ children: b.math(M) }), ptab(d.PositionalTabAlignment.RIGHT),
      new d.TextRun({ text: `(${nums.eq[b.id]})` })],
  });
}

let afterHeading = false;
function block(b) {
  const wasHeading = afterHeading;
  afterHeading = false;
  switch (b.t) {
    case "h1": afterHeading = true;
      return [new d.Paragraph({ heading: d.HeadingLevel.HEADING_1, children: [new d.TextRun(`${nums.sec[b.key] || ""} ${b.text}`)] })];
    case "h2": afterHeading = true;
      return [new d.Paragraph({ heading: d.HeadingLevel.HEADING_2, children: [new d.TextRun(`${nums.sec[b.key]} ${b.text}`)] })];
    case "h3": afterHeading = true;
      return [new d.Paragraph({ heading: d.HeadingLevel.HEADING_3, children: [new d.TextRun(`${nums.sec[b.key]} ${b.text}`)] })];
    case "p":
      return [new d.Paragraph({ style: "BodyText", indent: (wasHeading || b.noindent) ? { firstLine: 0 } : undefined, children: runs(b.text) })];
    case "ul":
      return b.items.map((it, i) => new d.Paragraph({ style: "ListText", numbering: { reference: "bul", level: 0 },
        spacing: { before: i === 0 ? 80 : 0, after: i === b.items.length - 1 ? 80 : 20 }, children: runs(it) }));
    case "fig": return figure(b);
    case "ph": return placeholder(b);
    case "code": return listing(b);
    case "tab": return table(b);
    case "eq": return [equation(b)];
    default: throw new Error("unknown block " + b.t);
  }
}

// ------------------------------------------------------------------ front matter
function titlePage() {
  const logo = pngSize(path.join(ROOT, "assets", "fcse-logos.png"));
  const lw = 6.17 * PX_PER_CM;
  const c = (txt, o = {}, sp = {}) => new d.Paragraph({ alignment: d.AlignmentType.CENTER, spacing: { before: 0, after: 0, ...sp },
    children: [new d.TextRun({ text: txt, font: SERIF, ...o })] });
  const sig = (rows, align) => rows.map(([t, bold]) => new d.Paragraph({ alignment: align, spacing: { before: 0, after: 0 },
    children: [new d.TextRun({ text: t, bold, size: 24 })] }));
  return [
    new d.Paragraph({ alignment: d.AlignmentType.CENTER, spacing: { before: 0, after: 0 },
      children: [new d.ImageRun({ type: "png", data: logo.data, transformation: { width: Math.round(lw), height: Math.round(lw * logo.h / logo.w) } })] }),
    c(content.university, { size: 29 }, { before: 560 }),
    c(content.faculty, { size: 29 }),
    c("Bachelor’s Thesis", { size: 29, smallCaps: true }, { before: 480 }),
    ...content.title.map((ln, i) => c(ln, { size: 50, bold: true }, { before: i === 0 ? 2650 : 0, line: 460, lineRule: d.LineRuleType.EXACT })),
    new d.Paragraph({ spacing: { before: 0, after: 0, line: Math.max(400, (615 - 391 - 23 * content.title.length) * 20), lineRule: d.LineRuleType.EXACT }, children: [] }),
    new d.Table({ width: { size: TEXT_W, type: d.WidthType.DXA }, columnWidths: [TEXT_W / 2, TEXT_W / 2], borders: noBorders,
      rows: [new d.TableRow({ children: [
        new d.TableCell({ width: { size: TEXT_W / 2, type: d.WidthType.DXA }, borders: noBorders, margins: { left: 0, right: 0 },
          children: sig([["Supervisor", true], [content.supervisor, false]], d.AlignmentType.LEFT) }),
        new d.TableCell({ width: { size: TEXT_W / 2, type: d.WidthType.DXA }, borders: noBorders, margins: { left: 0, right: 0 },
          children: sig([["Candidate", true], [content.candidate, false], [content.index, false]], d.AlignmentType.RIGHT) }),
      ] })] }),
    new d.Paragraph({ alignment: d.AlignmentType.CENTER, spacing: { before: 1300, after: 0 },
      border: { bottom: { style: d.BorderStyle.SINGLE, size: 12, color: "000000", space: 2 } },
      children: [new d.TextRun({ text: content.date, size: 24 })] }),
  ];
}

function frontMatter() {
  return [
    new d.Paragraph({ style: "AbstractTitle", children: [new d.TextRun("Abstract")] }),
    ...content.abstract.map((t) => new d.Paragraph({ style: "AbstractText", children: runs(t, { size: 21 }) })),
    new d.Paragraph({ style: "AbstractText", spacing: { before: 160 }, indent: { firstLine: 0, left: 567, right: 567 },
      children: [new d.TextRun({ text: "Keywords: ", bold: true, size: 21 }), new d.TextRun({ text: content.keywords, italics: true, size: 21 })] }),
    new d.Paragraph({ pageBreakBefore: true, spacing: { before: 0, after: 300 }, children: [new d.TextRun({ text: "Contents", bold: true, size: 35 })] }),
    new d.TableOfContents("Contents", { hyperlink: true, headingStyleRange: "1-3", stylesWithLevels: [new d.StyleLevel("Abstract Title", 1)] }),
  ];
}

function bibliography() {
  return citeOrder.map((k) => {
    const e = content.bib[k];
    if (!e) throw new Error("missing bib " + k);
    return new d.Paragraph({ style: "BibEntry", children: [new d.TextRun(`[${nums.cite[k]}]\t`), ...runs(e)] });
  });
}

const footer = new d.Footer({ children: [new d.Paragraph({ alignment: d.AlignmentType.CENTER,
  children: [new d.TextRun({ children: [d.PageNumber.CURRENT], size: 24 })] })] });
const page = { size: { width: 11906, height: 16838 }, margin: { top: 1417, bottom: 1417, left: 1417, right: 1417, header: 709, footer: 1077 } };

const bodyBlocks = content.body.flatMap(block);
bodyBlocks.push(...bibliography());

const doc = new d.Document({
  creator: "draft", title: content.title.join(" "),
  styles: {
    default: { document: { run: { font: SERIF, size: 24 } } },
    paragraphStyles: [
      { id: "Heading1", name: "Heading 1", basedOn: "Normal", next: "BodyText", quickFormat: true,
        run: { font: SERIF, size: 35, bold: true, color: "000000" },
        paragraph: { spacing: { before: 480, after: 240 }, keepNext: true, keepLines: true, outlineLevel: 0 } },
      { id: "Heading2", name: "Heading 2", basedOn: "Normal", next: "BodyText", quickFormat: true,
        run: { font: SERIF, size: 29, bold: true, color: "000000" },
        paragraph: { spacing: { before: 360, after: 160 }, keepNext: true, keepLines: true, outlineLevel: 1 } },
      { id: "Heading3", name: "Heading 3", basedOn: "Normal", next: "BodyText", quickFormat: true,
        run: { font: SERIF, size: 24, bold: true, color: "000000" },
        paragraph: { spacing: { before: 300, after: 120 }, keepNext: true, keepLines: true, outlineLevel: 2 } },
      { id: "BodyText", name: "Body Text", basedOn: "Normal", quickFormat: true, run: { font: SERIF, size: 24 },
        paragraph: { alignment: d.AlignmentType.JUSTIFIED, indent: { firstLine: 357 }, spacing: { before: 0, after: 0, line: 290, lineRule: d.LineRuleType.EXACT } } },
      { id: "ListText", name: "List Text", basedOn: "Normal", run: { font: SERIF, size: 24 },
        paragraph: { alignment: d.AlignmentType.JUSTIFIED, spacing: { line: 290, lineRule: d.LineRuleType.EXACT } } },
      { id: "Caption", name: "caption", basedOn: "Normal", run: { font: SERIF, size: 20 },
        paragraph: { alignment: d.AlignmentType.CENTER, spacing: { line: 240, lineRule: d.LineRuleType.AUTO } } },
      { id: "AbstractTitle", name: "Abstract Title", basedOn: "Normal", run: { font: SERIF, size: 21, bold: true },
        paragraph: { alignment: d.AlignmentType.CENTER, spacing: { before: 0, after: 120 } } },
      { id: "AbstractText", name: "Abstract Text", basedOn: "Normal", run: { font: SERIF, size: 21 },
        paragraph: { alignment: d.AlignmentType.JUSTIFIED, indent: { left: 567, right: 567, firstLine: 300 }, spacing: { before: 0, after: 0, line: 262, lineRule: d.LineRuleType.EXACT } } },
      { id: "BibEntry", name: "Bibliography Entry", basedOn: "Normal", run: { font: SERIF, size: 24 },
        paragraph: { alignment: d.AlignmentType.LEFT, indent: { left: 600, hanging: 600 }, tabStops: [{ type: d.TabStopType.LEFT, position: 600 }],
          spacing: { before: 0, after: 100, line: 276, lineRule: d.LineRuleType.AUTO } } },
      { id: "TOC1", name: "toc 1", basedOn: "Normal", next: "Normal", run: { font: SERIF, size: 24, bold: true },
        paragraph: { spacing: { before: 200, after: 0 }, tabStops: [{ type: d.TabStopType.RIGHT, position: TEXT_W }] } },
      { id: "TOC2", name: "toc 2", basedOn: "Normal", next: "Normal", run: { font: SERIF, size: 24 },
        paragraph: { indent: { left: 357 }, spacing: { before: 0, after: 0 }, tabStops: [{ type: d.TabStopType.RIGHT, position: TEXT_W, leader: "dot" }] } },
      { id: "TOC3", name: "toc 3", basedOn: "Normal", next: "Normal", run: { font: SERIF, size: 24 },
        paragraph: { indent: { left: 1000 }, spacing: { before: 0, after: 0 }, tabStops: [{ type: d.TabStopType.RIGHT, position: TEXT_W, leader: "dot" }] } },
    ],
  },
  numbering: { config: [{ reference: "bul", levels: [{ level: 0, format: d.LevelFormat.BULLET, text: "•", alignment: d.AlignmentType.LEFT,
    style: { paragraph: { indent: { left: 640, hanging: 280 } } } }] }] },
  sections: [
    { properties: { page }, children: titlePage() },
    { properties: { page: { ...page, pageNumbers: { start: 2, formatType: d.NumberFormat.LOWER_ROMAN } } }, footers: { default: footer }, children: frontMatter() },
    { properties: { page: { ...page, pageNumbers: { start: 1, formatType: d.NumberFormat.DECIMAL } } }, footers: { default: footer }, children: bodyBlocks },
  ],
});

d.Packer.toBuffer(doc).then((buf) => {
  fs.writeFileSync(OUT, buf);
  const words = content.body.filter((b) => b.t === "p" || b.t === "ul")
    .map((b) => (b.text || b.items.join(" "))).join(" ").split(/\s+/).length;
  console.log(`wrote ${OUT}; figures ${Object.keys(nums.fig).length}, code ${Object.keys(nums.code).length}, tables ${Object.keys(nums.tab).length}, eqs ${Object.keys(nums.eq).length}, cites ${citeOrder.length}, prose words ≈ ${words}`);
});
