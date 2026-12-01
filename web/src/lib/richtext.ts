/**
 * Rich notes (spec feature 7). The PC stores notes as the RTF its RichEditBox produces; the dashboard
 * cannot render that directly. This module translates the formatting the PC and the dashboard both
 * support — bold, italic, underline, strike-through, highlight, bullets, numbers and the PC's `○`/`✔`
 * checklist — through a small markdown dialect that `WindowIslandWindow.MarkdownToRtf` already reads.
 *
 * Everything here treats the note as untrusted text: HTML is escaped, and only a fixed set of tags is
 * ever emitted.
 */

export interface HighlightColor {
  hex: string;
  name: string;
}

export const HIGHLIGHT_COLORS: readonly HighlightColor[] = [
  { hex: '#FFE600', name: 'Yellow' },
  { hex: '#4CAF50', name: 'Green' },
  { hex: '#FF4081', name: 'Pink' },
  { hex: '#00E5FF', name: 'Cyan' },
];

const HIGHLIGHT_RGB: Readonly<Record<string, string>> = {
  'rgb(255, 230, 0)': '#FFE600',
  'rgb(76, 175, 80)': '#4CAF50',
  'rgb(255, 64, 129)': '#FF4081',
  'rgb(0, 229, 255)': '#00E5FF',
};

const CHECKED_MARKERS = '✔●☑';

/** True when the PC stored RTF instead of the markdown dialect. */
export function isRtf(content: string): boolean {
  return content.trimStart().startsWith('{\\rtf');
}

interface Format {
  bold: boolean;
  italic: boolean;
  underline: boolean;
  strike: boolean;
  highlight: number;
}

interface Run {
  text: string;
  fmt: Format;
}

interface Paragraph {
  runs: Run[];
  list: 'ul' | 'ol' | null;
}

function freshFormat(): Format {
  return { bold: false, italic: false, underline: false, strike: false, highlight: 0 };
}

function sameFormat(a: Format, b: Format): boolean {
  return (
    a.bold === b.bold &&
    a.italic === b.italic &&
    a.underline === b.underline &&
    a.strike === b.strike &&
    a.highlight === b.highlight
  );
}

const CP1252: Readonly<Record<number, string>> = {
  0x82: '‚',
  0x83: 'ƒ',
  0x84: '„',
  0x85: '…',
  0x86: '†',
  0x87: '‡',
  0x88: 'ˆ',
  0x89: '‰',
  0x8a: 'Š',
  0x8b: '‹',
  0x8c: 'Œ',
  0x8e: 'Ž',
  0x91: '‘',
  0x92: '’',
  0x93: '“',
  0x94: '”',
  0x95: '•',
  0x96: '–',
  0x97: '—',
  0x98: '˜',
  0x99: '™',
  0x9a: 'š',
  0x9b: '›',
  0x9c: 'œ',
  0x9e: 'ž',
  0x9f: 'Ÿ',
};

function decodeCp1252(code: number): string {
  return CP1252[code] ?? String.fromCharCode(code);
}

/**
 * Walks the RTF control stream and returns paragraphs of formatted runs. Unknown destinations are
 * skipped; only the formatting the notes editor exposes is tracked.
 */
function parseRtf(rtf: string): Paragraph[] {
  const paragraphs: Paragraph[] = [];
  const stack: { fmt: Format; skip: boolean }[] = [];

  let runs: Run[] = [];
  let text = '';
  let fmt = freshFormat();
  let list: 'ul' | 'ol' | null = null;
  let skip = false;
  let skipQuestion = false;
  let pardPending = false;

  const flushText = (): void => {
    if (text.length === 0) return;

    const last = runs[runs.length - 1];
    if (last && sameFormat(last.fmt, fmt)) last.text += text;
    else runs.push({ text, fmt: { ...fmt } });

    text = '';
  };

  const flushParagraph = (): void => {
    flushText();

    if (runs.length > 0 || list !== null) {
      paragraphs.push({ runs, list });
      runs = [];
    }

    list = null;
    pardPending = false;
  };

  const append = (value: string): void => {
    if (skip) return;

    if (pardPending) {
      list = null;
      pardPending = false;
    }

    text += value;
  };

  const changeFormat = (update: (next: Format) => void): void => {
    flushText();
    update(fmt);
  };

  let i = 0;

  while (i < rtf.length) {
    const ch = rtf[i] as string;

    if (ch === '{') {
      stack.push({ fmt: { ...fmt }, skip });
      i += 1;
      continue;
    }

    if (ch === '}') {
      flushText();
      const previous = stack.pop();
      if (previous) {
        fmt = previous.fmt;
        skip = previous.skip;
      }
      i += 1;
      continue;
    }

    if (ch !== '\\') {
      if (ch === '\r' || ch === '\n') {
        i += 1;
        continue;
      }

      if (skipQuestion && ch === '?') {
        skipQuestion = false;
        i += 1;
        continue;
      }

      append(ch);
      i += 1;
      continue;
    }

    i += 1;
    if (i >= rtf.length) break;

    const next = rtf[i] as string;

    if (next === "'") {
      const hex = rtf.slice(i + 1, i + 3);
      const code = Number.parseInt(hex, 16);
      if (Number.isFinite(code)) append(decodeCp1252(code));
      i += 3;
      continue;
    }

    if (next === '\\' || next === '{' || next === '}') {
      append(next);
      i += 1;
      continue;
    }

    if (next === '*') {
      skip = true;
      i += 1;
      continue;
    }

    if (next === '~') {
      append('\u00a0');
      i += 1;
      continue;
    }

    if (next === '_' || next === '-') {
      if (next === '_') append('-');
      i += 1;
      continue;
    }

    if (next === '\r' || next === '\n') {
      i += 1;
      continue;
    }

    if (!/[A-Za-z]/.test(next)) {
      i += 1;
      continue;
    }

    let end = i;
    while (end < rtf.length && /[A-Za-z]/.test(rtf[end] as string)) end += 1;
    const word = rtf.slice(i, end);

    let cursor = end;
    let sign = 1;
    if (rtf[cursor] === '-') {
      sign = -1;
      cursor += 1;
    }

    const digitsStart = cursor;
    while (cursor < rtf.length && /[0-9]/.test(rtf[cursor] as string)) cursor += 1;
    const param =
      cursor > digitsStart ? sign * Number.parseInt(rtf.slice(digitsStart, cursor), 10) : null;

    if (rtf[cursor] === ' ') cursor += 1;
    i = cursor;

    switch (word) {
      case 'b':
        changeFormat((value) => {
          value.bold = param !== 0;
        });
        break;

      case 'i':
        changeFormat((value) => {
          value.italic = param !== 0;
        });
        break;

      case 'ul':
        changeFormat((value) => {
          value.underline = param !== 0;
        });
        break;

      case 'ulnone':
        changeFormat((value) => {
          value.underline = false;
        });
        break;

      case 'strike':
      case 'strikethrough':
        changeFormat((value) => {
          value.strike = param !== 0;
        });
        break;

      case 'highlight':
        changeFormat((value) => {
          value.highlight = param ?? 0;
        });
        break;

      case 'plain':
        flushText();
        fmt = freshFormat();
        break;

      case 'pard':
        flushText();
        pardPending = true;
        break;

      case 'par':
      case 'sect':
      case 'page':
        flushParagraph();
        break;

      case 'line':
        append('\n');
        break;

      case 'tab':
        append('\t');
        break;

      case 'pnlvlblt':
        list = 'ul';
        pardPending = false;
        break;

      case 'pnlvlbody':
        list = 'ol';
        pardPending = false;
        break;

      case 'pntext':
        if (list === null) list = 'ul';
        pardPending = false;
        skip = true;
        break;

      case 'bullet':
        append('•');
        break;

      case 'emdash':
        append('—');
        break;

      case 'endash':
        append('–');
        break;

      case 'lquote':
        append('‘');
        break;

      case 'rquote':
        append('’');
        break;

      case 'ldblquote':
        append('“');
        break;

      case 'rdblquote':
        append('”');
        break;

      case 'u':
        if (param !== null && param >= 0) append(String.fromCharCode(param));
        skipQuestion = true;
        break;

      case 'fonttbl':
      case 'colortbl':
      case 'stylesheet':
      case 'info':
      case 'pict':
      case 'header':
      case 'footer':
      case 'listtable':
      case 'listoverridetable':
      case 'rsidtbl':
      case 'generator':
      case 'xmlnstbl':
      case 'themedata':
      case 'datastore':
      case 'latentstyles':
        skip = true;
        break;

      default:
        break;
    }
  }

  flushParagraph();

  while (paragraphs.length > 0) {
    const last = paragraphs[paragraphs.length - 1] as Paragraph;
    if (last.runs.length > 0 || last.list !== null) break;
    paragraphs.pop();
  }

  return paragraphs;
}

function highlightForIndex(index: number): string {
  return (HIGHLIGHT_COLORS[index - 1] ?? HIGHLIGHT_COLORS[0]!).hex;
}

function runToMarkdown(run: Run): string {
  let value = run.text;

  if (run.fmt.highlight > 0) value = `<mark bg="${highlightForIndex(run.fmt.highlight)}">${value}</mark>`;
  if (run.fmt.strike) value = `~~${value}~~`;
  if (run.fmt.underline) value = `<u>${value}</u>`;
  if (run.fmt.italic) value = `*${value}*`;
  if (run.fmt.bold) value = `**${value}**`;

  return value;
}

/** RTF → the markdown dialect; the PC can convert that dialect back to RTF. */
export function rtfToMarkdown(rtf: string): string {
  if (!isRtf(rtf)) return rtf;

  const lines: string[] = [];
  let ordered = 0;

  for (const paragraph of parseRtf(rtf)) {
    const body = paragraph.runs.map(runToMarkdown).join('');

    if (paragraph.list === 'ul') {
      ordered = 0;
      lines.push(`• ${body}`);
    } else if (paragraph.list === 'ol') {
      ordered += 1;
      lines.push(`${ordered}. ${body}`);
    } else {
      ordered = 0;
      lines.push(body);
    }
  }

  return lines.join('\n').replace(/\n{3,}/g, '\n\n').trim();
}

/** Converts whatever a note holds into the editable markdown dialect. */
export function noteToMarkdown(content: string): string {
  return isRtf(content) ? rtfToMarkdown(content) : content;
}

function escapeHtml(value: string): string {
  return value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

interface InlineFrame {
  kind: 'bold' | 'italic' | 'underline' | 'strike' | 'mark';
  open: string;
  close: string;
}

const INLINE_TOKEN = /<mark bg="(#[0-9A-Fa-f]{6})">|<\/mark>|<u>|<\/u>|\*\*|~~|\*/g;

function inlineToHtml(text: string): string {
  let html = '';
  let last = 0;
  const frames: InlineFrame[] = [];

  const closeKind = (kind: InlineFrame['kind']): void => {
    const index = frames.map((frame) => frame.kind).lastIndexOf(kind);
    if (index < 0) return;

    while (frames.length > index) {
      const frame = frames.pop() as InlineFrame;
      html += frame.close;
    }
  };

  const open = (kind: InlineFrame['kind'], tag: string, closeTag: string): void => {
    frames.push({ kind, open: tag, close: closeTag });
    html += tag;
  };

  let match: RegExpExecArray | null;

  while ((match = INLINE_TOKEN.exec(text)) !== null) {
    html += escapeHtml(text.slice(last, match.index));
    last = INLINE_TOKEN.lastIndex;

    const token = match[0];

    if (token === '**') {
      if (frames[frames.length - 1]?.kind === 'bold') closeKind('bold');
      else open('bold', '<strong>', '</strong>');
    } else if (token === '*') {
      if (frames[frames.length - 1]?.kind === 'italic') closeKind('italic');
      else open('italic', '<em>', '</em>');
    } else if (token === '~~') {
      if (frames[frames.length - 1]?.kind === 'strike') closeKind('strike');
      else open('strike', '<s>', '</s>');
    } else if (token === '<u>') {
      open('underline', '<u>', '</u>');
    } else if (token === '</u>') {
      closeKind('underline');
    } else if (token === '</mark>') {
      closeKind('mark');
    } else {
      const hex = (match[1] ?? HIGHLIGHT_COLORS[0]!.hex).toUpperCase();
      open('mark', `<mark style="background-color:${hex}">`, '</mark>');
    }
  }

  html += escapeHtml(text.slice(last));

  while (frames.length > 0) {
    const frame = frames.pop() as InlineFrame;
    html += frame.close;
  }

  return html;
}

/** Markdown dialect → safe HTML for the dashboard preview and editor. */
export function markdownToHtml(markdown: string): string {
  const lines = markdown.replace(/\r\n?/g, '\n').split('\n');
  const html: string[] = [];
  let list: 'ul' | 'ol' | null = null;

  const closeList = (): void => {
    if (list === null) return;
    html.push(`</${list}>`);
    list = null;
  };

  for (const raw of lines) {
    const line = raw.replace(/\t/g, '    ');

    const check = /^\s*([○✔●☑☐])\s+(.*)$/.exec(line);
    if (check) {
      closeList();
      const marker = check[1] ?? '○';
      const body = check[2] ?? '';
      const done = CHECKED_MARKERS.includes(marker) ? ' done' : '';
      html.push(
        `<div class="check${done}"><span class="check-mark">${marker}</span> ${inlineToHtml(body)}</div>`,
      );
      continue;
    }

    const bullet = /^\s*•\s+(.*)$/.exec(line);
    if (bullet) {
      if (list !== 'ul') {
        closeList();
        html.push('<ul>');
        list = 'ul';
      }
      html.push(`<li>${inlineToHtml(bullet[1] ?? '')}</li>`);
      continue;
    }

    const numbered = /^\s*\d+\.\s+(.*)$/.exec(line);
    if (numbered) {
      if (list !== 'ol') {
        closeList();
        html.push('<ol>');
        list = 'ol';
      }
      html.push(`<li>${inlineToHtml(numbered[1] ?? '')}</li>`);
      continue;
    }

    closeList();

    if (line.trim().length === 0) html.push('<p><br></p>');
    else html.push(`<p>${inlineToHtml(line)}</p>`);
  }

  closeList();
  return html.join('');
}

function highlightFromElement(element: HTMLElement): string | null {
  const style = element.style.backgroundColor || element.getAttribute('style') || '';

  for (const [rgb, hex] of Object.entries(HIGHLIGHT_RGB)) {
    if (style.includes(rgb)) return hex;
  }

  const hex = /#([0-9a-f]{6})/i.exec(style);
  return hex ? `#${(hex[1] ?? '').toUpperCase()}` : null;
}

function inlineFromNode(node: Node): string {
  if (node.nodeType === 3) return (node.nodeValue ?? '').replace(/\u00a0/g, ' ');

  if (node.nodeType !== 1) return '';

  const element = node as HTMLElement;
  const tag = element.tagName.toLowerCase();

  if (tag === 'br') return '\n';
  if (tag === 'script' || tag === 'style') return '';

  const inner = Array.from(element.childNodes).map(inlineFromNode).join('');

  switch (tag) {
    case 'b':
    case 'strong':
      return inner.length > 0 ? `**${inner}**` : '';
    case 'i':
    case 'em':
      return inner.length > 0 ? `*${inner}*` : '';
    case 'u':
      return inner.length > 0 ? `<u>${inner}</u>` : '';
    case 's':
    case 'strike':
    case 'del':
      return inner.length > 0 ? `~~${inner}~~` : '';
    case 'mark':
    case 'span': {
      const color = highlightFromElement(element);
      return color && inner.length > 0 ? `<mark bg="${color}">${inner}</mark>` : inner;
    }
    default:
      return inner;
  }
}

/** The editor's DOM → the markdown dialect; only the tags above are understood. */
export function htmlToMarkdown(root: HTMLElement): string {
  const lines: string[] = [];

  const visit = (node: Node): void => {
    if (node.nodeType === 3) {
      const value = (node.nodeValue ?? '').replace(/\u00a0/g, ' ');
      if (value.length > 0) lines.push(...value.split('\n'));
      return;
    }

    if (node.nodeType !== 1) return;

    const element = node as HTMLElement;
    const tag = element.tagName.toLowerCase();

    if (tag === 'script' || tag === 'style') return;

    if (tag === 'ul' || tag === 'ol') {
      let index = 0;

      for (const child of Array.from(element.children)) {
        if (child.tagName.toLowerCase() !== 'li') continue;

        index += 1;
        const body = Array.from(child.childNodes).map(inlineFromNode).join('').trim();
        lines.push(tag === 'ul' ? `• ${body}` : `${index}. ${body}`);
      }

      return;
    }

    if (tag === 'div' || tag === 'p') {
      const body = Array.from(element.childNodes).map(inlineFromNode).join('');
      lines.push(...body.split('\n'));
      return;
    }

    if (tag === 'br') {
      lines.push('');
      return;
    }

    const body = inlineFromNode(element);
    if (body.length > 0) lines.push(...body.split('\n'));
  };

  for (const child of Array.from(root.childNodes)) visit(child);

  return lines
    .join('\n')
    .replace(/\n{3,}/g, '\n\n')
    .replace(/[ \t]+$/gm, '')
    .trim();
}

/** One-line preview for the note list; RTF and markers never reach the page. */
export function noteSummary(content: string, max = 80): string {
  return noteToMarkdown(content)
    .replace(/<[^>]*>/g, '')
    .replace(/\*\*|~~|\*/g, '')
    .replace(/^\s*•\s+/gm, '')
    .replace(/^\s*\d+\.\s+/gm, '')
    .replace(/[○✔●☑☐]\s+/g, '')
    .replace(/\s+/g, ' ')
    .trim()
    .slice(0, max);
}
