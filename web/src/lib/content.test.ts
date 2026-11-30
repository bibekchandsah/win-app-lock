import { describe, expect, it } from 'vitest';
import {
  describeDue,
  envelopePath,
  itemPath,
  newContentId,
  parseClipboardRow,
  parseNote,
  parseReminder,
} from './content';

describe('content payloads', () => {
  it('parses a note payload', () => {
    const note = parseNote('abc', 1_700, JSON.stringify({ title: 'Groceries', content: 'milk' }));

    expect(note).toEqual({ id: 'abc', title: 'Groceries', content: 'milk', updatedAt: 1_700 });
  });

  it('falls back to readable titles and drops junk', () => {
    expect(parseNote('a', 1, JSON.stringify({ content: 'x' }))?.title).toBe('Note');
    expect(parseNote('a', 1, 'not json')).toBeNull();
    expect(parseNote('a', 1, null)).toBeNull();
  });

  it('parses a reminder payload with its absolute due time', () => {
    const reminder = parseReminder(
      'r1',
      5,
      JSON.stringify({ title: 'Stand up', dueAt: 1_800_000, completed: true, createdAt: 1_700_000 }),
    );

    expect(reminder).toEqual({
      id: 'r1',
      title: 'Stand up',
      dueAt: 1_800_000,
      completed: true,
      createdAt: 1_700_000,
      updatedAt: 5,
    });
  });

  it('parses a clipboard row and skips empty text', () => {
    expect(parseClipboardRow('c1', 9, JSON.stringify({ text: 'hello', createdAt: 8, source: 'chrome.exe' })))
      .toEqual({ id: 'c1', text: 'hello', createdAt: 8, source: 'chrome.exe' });

    expect(parseClipboardRow('c2', 9, JSON.stringify({ text: '', createdAt: 8 }))).toBeNull();
    expect(parseClipboardRow('c3', 9, null)).toBeNull();
  });
});

describe('content paths and ids', () => {
  it('matches the path the PC encrypts the envelope for', () => {
    expect(itemPath('uid1', 'notes', 'n1')).toBe('users/uid1/sync/notes/n1');
    expect(envelopePath('uid1', 'clipboard', 'c1')).toBe('users/uid1/sync/clipboard/c1/envelope');
  });

  it('makes 32-hex ids the rules accept', () => {
    const id = newContentId();

    expect(id).toMatch(/^[0-9a-f]{32}$/);
    expect(newContentId()).not.toBe(id);
  });

  it('describes a due time or says there is none', () => {
    expect(describeDue(0)).toBe('No time set');
    expect(describeDue(Number.NaN)).toBe('No time set');
    expect(describeDue(1_700_000_000_000)).not.toBe('No time set');
  });
});
