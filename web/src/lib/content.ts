import { get, ref, set, type Database } from 'firebase/database';
import { openString, sealString } from './crypto';

/**
 * Account-wide content (spec 7.1 and 8.4): notes, reminders and clipboard live under
 * `users/{uid}/sync/<category>/<id>` with the payload inside an envelope keyed by that item's own
 * `/envelope` path. The browser decrypts with the unlocked data key and writes the same shape the PC
 * does, so the PC's merge loop treats a web edit exactly like an edit from another PC.
 */

export type ContentCategory = 'notes' | 'reminders' | 'clipboard';

export interface SyncNote {
  id: string;
  title: string;
  content: string;
  updatedAt: number;
}

export interface SyncReminder {
  id: string;
  title: string;
  dueAt: number;
  completed: boolean;
  createdAt: number;
  updatedAt: number;
}

export interface SyncClipboardEntry {
  id: string;
  text: string;
  createdAt: number;
  source: string;
}

const ENVELOPE_VERSION = 1;
const MAX_ITEMS = 500;

export function itemPath(uid: string, category: ContentCategory, id: string): string {
  return `users/${uid}/sync/${category}/${id}`;
}

export function envelopePath(uid: string, category: ContentCategory, id: string): string {
  return `${itemPath(uid, category, id)}/envelope`;
}

/** A 32-hex id, matching the note ids the PC generates. */
export function newContentId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
}

function asObject(value: unknown): Record<string, unknown> | null {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

interface RawEntry {
  id: string;
  updatedAt: number;
  deleted: boolean;
  json: string | null;
}

function readEnvelope(node: Record<string, unknown>): { v: 1; n: string; c: string } | null {
  const envelope = asObject(node['envelope']);
  if (!envelope) return null;

  const version = envelope['v'];
  const nonce = envelope['n'];
  const ciphertext = envelope['c'];

  if (version !== 1) return null;
  if (typeof nonce !== 'string' || nonce.length !== 16) return null;
  if (typeof ciphertext !== 'string' || ciphertext.length === 0) return null;

  return { v: 1, n: nonce, c: ciphertext };
}

async function readCategory(
  db: Database,
  uid: string,
  category: ContentCategory,
  dataKey: Uint8Array,
): Promise<RawEntry[]> {
  const snapshot = await get(ref(db, `users/${uid}/sync/${category}`));
  const root = asObject(snapshot.val());
  if (!root) return [];

  const entries: RawEntry[] = [];

  for (const [id, value] of Object.entries(root)) {
    if (id.startsWith('_')) continue;

    const node = asObject(value);
    if (!node) continue;

    const envelope = readEnvelope(node);
    let json: string | null = null;

    if (envelope) {
      try {
        json = await openString(
          dataKey,
          envelope,
          envelopePath(uid, category, id),
          ENVELOPE_VERSION,
        );
      } catch {
        json = null;
      }
    }

    const updatedAt = node['updatedAt'] ?? node['createdAt'];
    entries.push({
      id,
      updatedAt: typeof updatedAt === 'number' ? updatedAt : 0,
      deleted: node['deleted'] === true,
      json,
    });
  }

  return entries.slice(0, MAX_ITEMS);
}

function parseJson(json: string | null): Record<string, unknown> | null {
  if (!json) return null;

  try {
    return asObject(JSON.parse(json));
  } catch {
    return null;
  }
}

function text(value: unknown, max = 100_000): string {
  return typeof value === 'string' ? value.slice(0, max) : '';
}

function millis(value: unknown): number {
  return typeof value === 'number' && Number.isFinite(value) ? value : 0;
}

/** One decrypted note payload. Exported so the shape can be tested without a database. */
export function parseNote(id: string, updatedAt: number, json: string | null): SyncNote | null {
  if (!json) return null;

  const node = parseJson(json);
  if (!node) return null;

  return {
    id,
    title: text(node['title'], 200) || 'Note',
    content: text(node['content']),
    updatedAt,
  };
}

export async function loadNotes(
  db: Database,
  uid: string,
  dataKey: Uint8Array,
): Promise<SyncNote[]> {
  const entries = await readCategory(db, uid, 'notes', dataKey);

  return entries
    .filter((entry) => !entry.deleted)
    .map((entry) => parseNote(entry.id, entry.updatedAt, entry.json))
    .filter((note): note is SyncNote => note !== null)
    .sort((a, b) => b.updatedAt - a.updatedAt);
}

export function parseReminder(
  id: string,
  updatedAt: number,
  json: string | null,
): SyncReminder | null {
  if (!json) return null;

  const node = parseJson(json);
  if (!node) return null;

  return {
    id,
    title: text(node['title'], 200) || 'Reminder',
    dueAt: millis(node['dueAt']),
    completed: node['completed'] === true,
    createdAt: millis(node['createdAt']),
    updatedAt,
  };
}

export async function loadReminders(
  db: Database,
  uid: string,
  dataKey: Uint8Array,
): Promise<SyncReminder[]> {
  const entries = await readCategory(db, uid, 'reminders', dataKey);

  return entries
    .filter((entry) => !entry.deleted)
    .map((entry) => parseReminder(entry.id, entry.updatedAt, entry.json))
    .filter((reminder): reminder is SyncReminder => reminder !== null)
    .sort((a, b) => a.dueAt - b.dueAt);
}

export function parseClipboardRow(
  id: string,
  updatedAt: number,
  json: string | null,
): SyncClipboardEntry | null {
  if (!json) return null;

  const node = parseJson(json);
  if (!node) return null;

  const body = text(node['text'], 65_536);
  if (body.length === 0) return null;

  return {
    id,
    text: body,
    createdAt: millis(node['createdAt']) || updatedAt,
    source: text(node['source'], 200),
  };
}

export async function loadClipboard(
  db: Database,
  uid: string,
  dataKey: Uint8Array,
): Promise<SyncClipboardEntry[]> {
  const entries = await readCategory(db, uid, 'clipboard', dataKey);

  return entries
    .filter((entry) => !entry.deleted)
    .map((entry) => parseClipboardRow(entry.id, entry.updatedAt, entry.json))
    .filter((row): row is SyncClipboardEntry => row !== null)
    .sort((a, b) => b.createdAt - a.createdAt)
    .slice(0, 200);
}

/** Writes one note the way the PC does, so the merge rules apply unchanged. */
export async function saveNote(
  db: Database,
  uid: string,
  deviceId: string,
  dataKey: Uint8Array,
  note: { id: string; title: string; content: string },
): Promise<void> {
  const updatedAt = Date.now();
  const json = JSON.stringify({ title: note.title.slice(0, 200), content: note.content });
  const envelope = await sealString(
    dataKey,
    json,
    envelopePath(uid, 'notes', note.id),
    ENVELOPE_VERSION,
  );

  await set(ref(db, itemPath(uid, 'notes', note.id)), {
    envelope,
    updatedAt,
    deviceId,
    deleted: false,
  });
}

export async function saveReminder(
  db: Database,
  uid: string,
  deviceId: string,
  dataKey: Uint8Array,
  reminder: { id: string; title: string; dueAt: number; completed: boolean; createdAt: number },
): Promise<void> {
  const updatedAt = Date.now();
  const json = JSON.stringify({
    title: reminder.title.slice(0, 200),
    dueAt: reminder.dueAt,
    completed: reminder.completed,
    createdAt: reminder.createdAt,
  });
  const envelope = await sealString(
    dataKey,
    json,
    envelopePath(uid, 'reminders', reminder.id),
    ENVELOPE_VERSION,
  );

  await set(ref(db, itemPath(uid, 'reminders', reminder.id)), {
    envelope,
    updatedAt,
    deviceId,
    deleted: false,
  });
}

/** Tombstone: the content is gone, the id stays for 30 days so other devices delete it too. */
export async function deleteContent(
  db: Database,
  uid: string,
  deviceId: string,
  category: 'notes' | 'reminders',
  id: string,
): Promise<void> {
  await set(ref(db, itemPath(uid, category, id)), {
    updatedAt: Date.now(),
    deviceId,
    deleted: true,
  });
}

/** "3 Sep 14:05" for a reminder, in the browser's local time. */
export function describeDue(dueAt: number): string {
  if (!Number.isFinite(dueAt) || dueAt <= 0) return 'No time set';

  const when = new Date(dueAt);

  return when.toLocaleString(undefined, {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  });
}
