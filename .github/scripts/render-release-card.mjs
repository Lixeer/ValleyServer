#!/usr/bin/env node
/**
 * Render GitHub Release notes into adaptive-height Stardew-style parchment PNG card(s).
 *
 * Usage:
 *   node .github/scripts/render-release-card.mjs \
 *     --tag v3.1.0 \
 *     --date 2026-12-02 \
 *     --body-file release_body.md \
 *     --lang both \
 *     --repo Lixeer/ValleyServer \
 *     --icon icon-round.png \
 *     --out-dir out
 */

import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

function parseArgs(argv) {
  const args = {
    tag: '',
    title: '',
    date: '',
    bodyFile: '',
    lang: 'both', // 'zh' | 'en' | 'both'
    repo: 'Lixeer/ValleyServer',
    icon: 'icon-round.png',
    outDir: '.',
    htmlOnly: false,
  };

  for (let i = 0; i < argv.length; i++) {
    const key = argv[i];
    const next = argv[i + 1];
    switch (key) {
      case '--tag':
        args.tag = next ?? '';
        i++;
        break;
      case '--title':
        args.title = next ?? '';
        i++;
        break;
      case '--date':
        args.date = next ?? '';
        i++;
        break;
      case '--body-file':
        args.bodyFile = next ?? '';
        i++;
        break;
      case '--lang':
        args.lang = (next ?? 'both').toLowerCase();
        i++;
        break;
      case '--repo':
        args.repo = next ?? args.repo;
        i++;
        break;
      case '--icon':
        args.icon = next ?? args.icon;
        i++;
        break;
      case '--out-dir':
        args.outDir = next ?? '.';
        i++;
        break;
      case '--html-only':
        args.htmlOnly = true;
        break;
      default:
        break;
    }
  }
  return args;
}

function escapeHtml(str) {
  return String(str)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function formatInlineMarkdown(text) {
  let out = escapeHtml(text);

  // Inline code first (protect content inside backticks)
  const codeSpans = [];
  out = out.replace(/`([^`]+)`/g, (_, code) => {
    const idx = codeSpans.length;
    codeSpans.push(`<code>${code}</code>`);
    return `\u0000CODE${idx}\u0000`;
  });

  // Markdown links [label](url) -> keep clean styled text
  out = out.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<span class="md-link">$1</span>');
  // Bold + italic
  out = out.replace(/\*\*\*([^*]+)\*\*\*/g, '<strong><em>$1</em></strong>');
  out = out.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
  out = out.replace(/__([^_]+)__/g, '<strong>$1</strong>');
  out = out.replace(/\*([^*]+)\*/g, '<em>$1</em>');
  // Strikethrough
  out = out.replace(/~~([^~]+)~~/g, '<del>$1</del>');

  // Restore inline code
  out = out.replace(/\u0000CODE(\d+)\u0000/g, (_, i) => codeSpans[Number(i)]);
  return out;
}

/**
 * Clean, zero-dependency Markdown renderer tailored for GitHub Release notes.
 * Supports headings (h2-h4), nested bullet/ordered lists, blockquotes,
 * fenced code blocks, horizontal rules, and inline formatting.
 */
function renderMarkdown(md) {
  const lines = md.replace(/\r\n/g, '\n').split('\n');
  const html = [];
  let inCodeBlock = false;
  let codeLines = [];
  const listStack = []; // [{ type: 'ul'|'ol', indent: number }]

  const closeLists = (targetIndent = -1) => {
    while (listStack.length > 0 && listStack[listStack.length - 1].indent >= targetIndent) {
      const popped = listStack.pop();
      html.push(`</${popped.type}>`);
    }
  };

  for (let i = 0; i < lines.length; i++) {
    const raw = lines[i];

    // Fenced code blocks
    if (/^\s*```/.test(raw)) {
      if (inCodeBlock) {
        html.push(`<pre class="code-block"><code>${escapeHtml(codeLines.join('\n'))}</code></pre>`);
        codeLines = [];
        inCodeBlock = false;
      } else {
        closeLists();
        inCodeBlock = true;
      }
      continue;
    }

    if (inCodeBlock) {
      codeLines.push(raw);
      continue;
    }

    const trimmed = raw.trim();

    // Blank line
    if (!trimmed) {
      closeLists();
      continue;
    }

    // Strip embedded release card images from previous runs
    if (/^!\[[^\]]*\]\([^)]*release-card[^)]*\)$/i.test(trimmed)) {
      continue;
    }

    // Horizontal rule
    if (/^(-{3,}|\*{3,}|_{3,})$/.test(trimmed)) {
      closeLists();
      html.push('<hr class="content-hr" />');
      continue;
    }

    // Headings
    const headingMatch = raw.match(/^(#{1,4})\s+(.+)$/);
    if (headingMatch) {
      closeLists();
      const level = headingMatch[1].length;
      const content = formatInlineMarkdown(headingMatch[2].trim());
      if (level <= 2) {
        html.push(`<h2 class="sec-h2">${content}</h2>`);
      } else if (level === 3) {
        html.push(`<h3 class="sec-h3">${content}</h3>`);
      } else {
        html.push(`<h4 class="sec-h4">${content}</h4>`);
      }
      continue;
    }

    // Blockquote
    const quoteMatch = raw.match(/^\s*>\s?(.*)$/);
    if (quoteMatch) {
      closeLists();
      html.push(`<blockquote class="md-quote">${formatInlineMarkdown(quoteMatch[1])}</blockquote>`);
      continue;
    }

    // Unordered or ordered list item
    const ulMatch = raw.match(/^(\s*)[-*+]\s+(.+)$/);
    const olMatch = raw.match(/^(\s*)\d+[.)]\s+(.+)$/);
    if (ulMatch || olMatch) {
      const isUl = Boolean(ulMatch);
      const indent = (ulMatch ? ulMatch[1] : olMatch[1]).replace(/\t/g, '  ').length;
      const itemText = (ulMatch ? ulMatch[2] : olMatch[2]).trim();
      const listType = isUl ? 'ul' : 'ol';

      if (listStack.length === 0 || indent > listStack[listStack.length - 1].indent) {
        listStack.push({ type: listType, indent });
        html.push(`<${listType} class="md-list md-${listType}">`);
      } else {
        while (listStack.length > 0 && indent < listStack[listStack.length - 1].indent) {
          const popped = listStack.pop();
          html.push(`</${popped.type}>`);
        }
        if (listStack.length === 0 || listStack[listStack.length - 1].type !== listType) {
          if (listStack.length > 0) {
            const popped = listStack.pop();
            html.push(`</${popped.type}>`);
          }
          listStack.push({ type: listType, indent });
          html.push(`<${listType} class="md-list md-${listType}">`);
        }
      }

      // Support GitHub task list checkboxes
      let renderedItem = formatInlineMarkdown(itemText);
      renderedItem = renderedItem
        .replace(/^\[x\]\s+/i, '<span class="chk chk-done">✓</span> ')
        .replace(/^\[\s\]\s+/, '<span class="chk">☐</span> ');

      html.push(`<li>${renderedItem}</li>`);
      continue;
    }

    // Normal paragraph
    closeLists();
    html.push(`<p class="md-p">${formatInlineMarkdown(trimmed)}</p>`);
  }

  if (inCodeBlock && codeLines.length > 0) {
    html.push(`<pre class="code-block"><code>${escapeHtml(codeLines.join('\n'))}</code></pre>`);
  }
  closeLists();

  return html.join('\n');
}

function hasCjk(text) {
  return /[\u4e00-\u9fff]/.test(text);
}

/**
 * Strip redundant top-level boilerplate heading (e.g. "## 新版本发布" / "## New Version Release")
 * and empty headings that have no items underneath them.
 */
function cleanSectionMarkdown(md) {
  const lines = md.replace(/\r\n/g, '\n').split('\n');
  const filtered = [];

  for (const line of lines) {
    const trimmed = line.trim();
    if (/^!\[[^\]]*\]\([^)]*release-card[^)]*\)$/i.test(trimmed)) {
      continue;
    }
    if (/^##\s+(新版本发布|New Version Release)\s*$/i.test(trimmed)) {
      continue;
    }
    filtered.push(line);
  }

  // Remove empty ### headings (a heading followed only by blank lines or another heading / EOF)
  const result = [];
  for (let i = 0; i < filtered.length; i++) {
    const trimmed = filtered[i].trim();
    if (/^#{2,4}\s+/.test(trimmed)) {
      let hasBody = false;
      for (let j = i + 1; j < filtered.length; j++) {
        const nextTrim = filtered[j].trim();
        if (!nextTrim) continue;
        if (/^#{2,4}\s+/.test(nextTrim)) break;
        hasBody = true;
        break;
      }
      if (!hasBody) continue;
    }
    result.push(filtered[i]);
  }

  return result.join('\n').trim();
}

/**
 * Split a bilingual release body (separated by `---`) into Chinese and English parts.
 */
function splitBilingualSections(body) {
  const normalized = body
    .replace(/\r\n/g, '\n')
    .replace(/<details\b[\s\S]*?<\/details>/gi, '')
    .trim();
  const parts = normalized.split(/\n\s*---+\s*\n/);

  if (parts.length >= 2) {
    const first = cleanSectionMarkdown(parts[0]);
    const rest = cleanSectionMarkdown(parts.slice(1).join('\n\n---\n\n'));
    if (hasCjk(first) && !hasCjk(rest)) {
      return { zh: first, en: rest, isBilingual: true };
    }
    if (!hasCjk(first) && hasCjk(rest)) {
      return { zh: rest, en: first, isBilingual: true };
    }
    return { zh: first, en: rest, isBilingual: true };
  }

  const single = cleanSectionMarkdown(normalized);
  if (hasCjk(single)) {
    return { zh: single, en: '', isBilingual: false };
  }
  return { zh: '', en: single, isBilingual: false };
}

function loadIconDataUri(iconPath) {
  if (!iconPath || !fs.existsSync(iconPath)) return '';
  const buf = fs.readFileSync(iconPath);
  return `data:image/png;base64,${buf.toString('base64')}`;
}

function resolvePixelFontStylesheetHref() {
  const localCandidate = path.resolve(
    process.cwd(),
    'node_modules/@fontsource/fusion-pixel-12px-proportional-sc/index.css',
  );
  if (fs.existsSync(localCandidate)) {
    return pathToFileURL(localCandidate).href;
  }

  try {
    const require = createRequire(import.meta.url);
    const resolved = require.resolve('@fontsource/fusion-pixel-12px-proportional-sc/index.css');
    if (fs.existsSync(resolved)) {
      return pathToFileURL(resolved).href;
    }
  } catch {
    // Fallback to CDN when fontsource package is not installed locally (e.g. --html-only preview)
  }

  return 'https://cdn.jsdelivr.net/npm/@fontsource/fusion-pixel-12px-proportional-sc/index.css';
}

function buildHtml({ tag, date, repo, iconDataUri, bodyHtml, locale }) {
  const isZh = locale === 'zh';
  const subtitle = isZh
    ? '星露谷无头专用服务端 · 版本更新公告'
    : 'Stardew Valley Headless Server · Release Notes';
  const footerRight = isZh
    ? '开源免费 · Windows / Linux'
    : 'Open Source · Windows / Linux';
  const emptyFallback = isZh
    ? '<p class="md-p muted">本次发布暂无详细更新说明，请前往 GitHub Release 查看完整记录。</p>'
    : '<p class="md-p muted">No detailed notes provided. Visit GitHub Release for full details.</p>';

  const content = bodyHtml.trim() || emptyFallback;
  const iconHtml = iconDataUri
    ? `<div class="avatar-frame"><img src="${iconDataUri}" alt="ValleyServer" /></div>`
    : '';
  const pixelFontHref = resolvePixelFontStylesheetHref();

  return `<!DOCTYPE html>
<html lang="${isZh ? 'zh-CN' : 'en'}">
<head>
  <meta charset="UTF-8" />
  <link rel="stylesheet" href="${escapeHtml(pixelFontHref)}" />
  <style>
    * {
      box-sizing: border-box;
      margin: 0;
      padding: 0;
    }

    html, body {
      width: 820px;
      background: #EDE0C9;
      font-family: "Noto Sans CJK SC", "Source Han Sans SC", "PingFang SC", "Microsoft YaHei", "Segoe UI", system-ui, sans-serif;
      color: #3A2516;
      -webkit-font-smoothing: antialiased;
    }

    /* Outer wooden bulletin frame (Stardew Valley parchment notice feel) */
    #card {
      width: 820px;
      padding: 18px;
      background: #7A4E2A;
      border: 3px solid #4A2C15;
    }

    .wood-inner {
      padding: 5px;
      background: #B88650;
      border: 2px solid #5B371B;
    }

    .parchment {
      background: #FAF2E1;
      border: 2px solid #8D5D34;
      padding: 34px 38px 28px;
    }

    /* Header */
    .header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 20px;
      padding-bottom: 22px;
      border-bottom: 2px solid #DEC7A0;
    }

    .brand {
      display: flex;
      align-items: center;
      gap: 16px;
      min-width: 0;
    }

    .avatar-frame {
      width: 66px;
      height: 66px;
      flex-shrink: 0;
      border-radius: 50%;
      padding: 3px;
      background: #EEDBB8;
      border: 2px solid #8A5A32;
    }

    .avatar-frame img {
      width: 100%;
      height: 100%;
      border-radius: 50%;
      display: block;
      image-rendering: pixelated;
    }

    .brand-text h1 {
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      -webkit-font-smoothing: none;
      font-size: 36px;
      font-weight: 400;
      color: #3B2313;
      text-shadow: 1px 0 0 #3B2313;
      letter-spacing: 0.5px;
      line-height: 1.2;
    }

    .brand-text .subtitle {
      margin-top: 4px;
      font-size: 13.5px;
      color: #7D5C3E;
      font-weight: 500;
    }

    .release-stamp {
      text-align: right;
      flex-shrink: 0;
    }

    .version-tag {
      display: inline-block;
      padding: 6px 14px;
      background: #4F7942;
      color: #FFFDF7;
      border: 2px solid #35542B;
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      -webkit-font-smoothing: none;
      font-size: 24px;
      font-weight: 400;
      text-shadow: 1px 0 0 #FFFDF7;
      letter-spacing: 0.5px;
      line-height: 1.1;
    }

    .release-date {
      margin-top: 7px;
      font-family: "JetBrains Mono", "Cascadia Mono", "DejaVu Sans Mono", Consolas, monospace;
      font-size: 12.5px;
      color: #846447;
    }

    /* Release body */
    .body {
      padding: 24px 2px 10px;
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      -webkit-font-smoothing: none;
      font-size: 18px;
      line-height: 1.75;
      color: #3D2818;
      word-break: break-word;
      overflow-wrap: anywhere;
    }

    .sec-h2 {
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      -webkit-font-smoothing: none;
      font-size: 24px;
      font-weight: 400;
      color: #3B2313;
      text-shadow: 1px 0 0 #3B2313;
      margin: 22px 0 10px;
      padding-bottom: 6px;
      border-bottom: 1px dashed #D6BC93;
    }

    .sec-h2:first-child {
      margin-top: 0;
    }

    .sec-h3 {
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      -webkit-font-smoothing: none;
      font-size: 24px;
      font-weight: 400;
      color: #462A16;
      text-shadow: 1px 0 0 #462A16;
      margin: 20px 0 10px;
      padding: 6px 0 6px 14px;
      border-left: 4px solid #4F7942;
      background: #F3E6CD;
    }

    .sec-h3:first-child {
      margin-top: 0;
    }

    .sec-h4 {
      font-size: 18px;
      font-weight: 400;
      color: #5E3B20;
      text-shadow: 1px 0 0 #5E3B20;
      margin: 14px 0 6px;
    }

    .md-p {
      margin: 0 0 10px;
    }

    .md-p.muted {
      color: #846447;
      font-style: italic;
    }

    .md-list {
      margin: 0 0 14px;
      padding-left: 22px;
    }

    .md-list .md-list {
      margin: 5px 0 6px;
    }

    .md-ul {
      list-style: none;
      padding-left: 0;
    }

    .md-ul > li {
      position: relative;
      padding-left: 18px;
      margin-bottom: 7px;
    }

    .md-ul > li::before {
      content: "";
      position: absolute;
      left: 2px;
      top: 12px;
      width: 6px;
      height: 6px;
      background: #8B5A2B;
    }

    .md-ul .md-ul > li::before {
      background: transparent;
      border: 1.5px solid #8B5A2B;
    }

    .md-ol > li {
      margin-bottom: 7px;
      padding-left: 2px;
    }

    .md-ol > li::marker {
      color: #7A4E2A;
      font-weight: 400;
    }

    .body strong {
      color: #2C180B;
      font-weight: 400;
      text-shadow: 1px 0 0 #2C180B;
    }

    .body code {
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      font-size: 18px;
      background: #EFE0C4;
      color: #5C3518;
      border: 1px solid #D5BA90;
      padding: 0 6px;
      border-radius: 2px;
    }

    .code-block {
      margin: 12px 0 16px;
      padding: 12px 16px;
      background: #F1E3C9;
      border: 1px solid #D4B88D;
      border-left: 4px solid #8A5A32;
      overflow-x: hidden;
      white-space: pre-wrap;
      word-break: break-all;
      line-height: 1.55;
    }

    .code-block code {
      background: transparent;
      border: none;
      padding: 0;
      font-size: 18px;
      color: #462B16;
    }

    .md-quote {
      margin: 10px 0 14px;
      padding: 8px 14px;
      background: #F4E8D2;
      border-left: 3px solid #B68A55;
      color: #6B4D33;
    }

    .md-link {
      color: #3D6632;
      text-decoration: underline;
      text-underline-offset: 2px;
    }

    .chk {
      font-family: "Fusion Pixel 12px Proportional SC", "Noto Color Emoji", "Apple Color Emoji", "Segoe UI Emoji", "Noto Sans CJK SC", "Microsoft YaHei", sans-serif;
      color: #846447;
      margin-right: 2px;
    }

    .chk-done {
      color: #4F7942;
      font-weight: 400;
      text-shadow: 1px 0 0 #4F7942;
    }

    .content-hr {
      border: none;
      border-top: 1px dashed #D6BC93;
      margin: 18px 0;
    }

    /* Footer */
    .footer {
      margin-top: 22px;
      padding-top: 14px;
      border-top: 2px solid #DEC7A0;
      display: flex;
      justify-content: space-between;
      align-items: center;
      font-size: 12.5px;
      color: #846447;
    }

    .footer-repo {
      font-family: "JetBrains Mono", "Cascadia Mono", "DejaVu Sans Mono", Consolas, monospace;
      font-weight: 600;
      color: #69492C;
    }
  </style>
</head>
<body>
  <div id="card">
    <div class="wood-inner">
      <div class="parchment">
        <header class="header">
          <div class="brand">
            ${iconHtml}
            <div class="brand-text">
              <h1>ValleyServer</h1>
              <div class="subtitle">${escapeHtml(subtitle)}</div>
            </div>
          </div>
          <div class="release-stamp">
            <div class="version-tag">${escapeHtml(tag)}</div>
            <div class="release-date">${escapeHtml(date)}</div>
          </div>
        </header>

        <main class="body">
          ${content}
        </main>

        <footer class="footer">
          <span class="footer-repo">github.com/${escapeHtml(repo)}</span>
          <span>${escapeHtml(footerRight)}</span>
        </footer>
      </div>
    </div>
  </div>
</body>
</html>`;
}

function detectBrowserExecutable() {
  const candidates = [
    process.env.CHROME_PATH,
    '/usr/bin/google-chrome',
    '/usr/bin/google-chrome-stable',
    '/usr/bin/chromium',
    '/usr/bin/chromium-browser',
    'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
  ].filter(Boolean);

  for (const p of candidates) {
    if (fs.existsSync(p)) return p;
  }
  return undefined;
}

async function renderPngs(jobs) {
  const { chromium } = await import('playwright-core');
  const executablePath = detectBrowserExecutable();
  const browser = await chromium.launch({
    executablePath,
    headless: true,
    args: ['--no-sandbox', '--disable-setuid-sandbox', '--disable-dev-shm-usage'],
  });

  try {
    const context = await browser.newContext({
      viewport: { width: 820, height: 600 },
      deviceScaleFactor: 2,
    });
    const page = await context.newPage();

    for (const job of jobs) {
      await page.goto(pathToFileURL(job.htmlPath).href, { waitUntil: 'networkidle' });
      await page.evaluate(() => document.fonts.ready);
      const card = page.locator('#card');
      await card.screenshot({ path: job.pngPath, type: 'png' });
      console.log(`Rendered PNG: ${job.pngPath}`);
    }
  } finally {
    await browser.close();
  }
}

async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (!args.tag) {
    console.error('Error: --tag is required');
    process.exit(1);
  }

  const date = args.date || new Date().toISOString().slice(0, 10);
  const rawBody = args.bodyFile && fs.existsSync(args.bodyFile)
    ? fs.readFileSync(args.bodyFile, 'utf8')
    : '';
  const iconDataUri = loadIconDataUri(args.icon);
  const sections = splitBilingualSections(rawBody);

  fs.mkdirSync(args.outDir, { recursive: true });

  const targets = [];
  if (args.lang === 'zh') {
    targets.push({ locale: 'zh', suffix: 'zh', md: sections.zh || sections.en });
  } else if (args.lang === 'en') {
    targets.push({ locale: 'en', suffix: 'en', md: sections.en || sections.zh });
  } else {
    // 'both': emit separate zh & en cards when both exist, else a single card
    if (sections.zh && sections.en) {
      targets.push({ locale: 'zh', suffix: 'zh', md: sections.zh });
      targets.push({ locale: 'en', suffix: 'en', md: sections.en });
    } else if (sections.zh) {
      targets.push({ locale: 'zh', suffix: 'zh', md: sections.zh });
    } else {
      targets.push({ locale: 'en', suffix: 'en', md: sections.en });
    }
  }

  const jobs = targets.map((t) => {
    const html = buildHtml({
      tag: args.tag,
      date,
      repo: args.repo,
      iconDataUri,
      bodyHtml: renderMarkdown(t.md),
      locale: t.locale,
    });
    const baseName = `release-card-${t.suffix}`;
    const htmlPath = path.join(args.outDir, `${baseName}.html`);
    const pngPath = path.join(args.outDir, `${baseName}.png`);
    fs.writeFileSync(htmlPath, html, 'utf8');
    console.log(`Generated HTML: ${htmlPath}`);
    return { htmlPath, pngPath, locale: t.locale };
  });

  if (!args.htmlOnly) {
    await renderPngs(jobs);
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
