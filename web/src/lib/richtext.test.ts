import { describe, expect, it } from 'vitest';
import {
  isRtf,
  markdownToHtml,
  noteSummary,
  noteToMarkdown,
  rtfToMarkdown,
} from './richtext';

const PC_NOTE = String.raw`{\rtf1\ansi\ansicpg1252\deff0\nouicompat{\fonttbl{\f0\fnil Segoe UI;}}{\colortbl ;\red255\green230\blue0;}
\pard\f0\fs22 Hello \b bold\b0  and \i italic\i0  and \ul under\ulnone  and \strike gone\strike0 .\par
\pard{\*\pn\pnlvlblt\pnf0\pnindent0{\pntext\f0\'B7\tab}}\fi-360\li720 First\par
\pard{\*\pn\pnlvlblt\pnf0\pnindent0{\pntext\f0\'B7\tab}}Second\par
\pard{\*\pn\pnlvlbody\pnf0\pnindent0{\pntext\f0 1.\tab}}\fi-360\li720 One\par
\pard{\*\pn\pnlvlbody\pnf0\pnindent0{\pntext\f0 2.\tab}}Two\par
○ open task\par
✔ done task\par
\highlight1 Yellow\highlight0  plain\par
Unicode \u9675? circle\par
}`;

describe('rtfToMarkdown', () => {
  it('reads the PC note formatting, lists and checklists', () => {
    expect(rtfToMarkdown(PC_NOTE)).toBe(
      [
        'Hello **bold** and *italic* and <u>under</u> and ~~gone~~.',
        '• First',
        '• Second',
        '1. One',
        '2. Two',
        '○ open task',
        '✔ done task',
        '<mark bg="#FFE600">Yellow</mark> plain',
        'Unicode ○ circle',
      ].join('\n'),
    );
  });

  it('leaves plain text and markdown untouched', () => {
    expect(isRtf('hello')).toBe(false);
    expect(noteToMarkdown('**already**')).toBe('**already**');
  });
});

describe('markdownToHtml', () => {
  it('renders the supported inline formatting and escapes everything else', () => {
    const html = markdownToHtml(
      '**b** *i* <u>u</u> ~~s~~ <mark bg="#4CAF50">green</mark> <script>alert(1)</script>',
    );

    expect(html).toContain('<strong>b</strong>');
    expect(html).toContain('<em>i</em>');
    expect(html).toContain('<u>u</u>');
    expect(html).toContain('<s>s</s>');
    expect(html).toContain('<mark style="background-color:#4CAF50">green</mark>');
    expect(html).toContain('&lt;script&gt;alert(1)&lt;/script&gt;');
    expect(html).not.toContain('<script>');
  });

  it('renders bullets, numbers and checklists', () => {
    const html = markdownToHtml('• one\n• two\n1. first\n2. second\n○ open\n✔ done');

    expect(html).toContain('<ul><li>one</li><li>two</li></ul>');
    expect(html).toContain('<ol><li>first</li><li>second</li></ol>');
    expect(html).toContain('<div class="check"><span class="check-mark">○</span> open</div>');
    expect(html).toContain('<div class="check done"><span class="check-mark">✔</span> done</div>');
  });
});

describe('noteSummary', () => {
  it('turns RTF into one readable line without markers', () => {
    expect(noteSummary(PC_NOTE, 40)).toBe('Hello bold and italic and under and gone');
  });

  it('strips markdown from a dashboard note', () => {
    expect(noteSummary('**Buy** milk\n• Eggs')).toBe('Buy milk Eggs');
  });
});
