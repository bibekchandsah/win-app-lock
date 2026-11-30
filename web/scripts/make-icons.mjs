/*
 * Renders the install icons from the same mark as favicon.svg, without adding an image library:
 * every pixel is sampled 4×4 times and written into a hand-built PNG (zlib is the only import).
 *
 *   node scripts/make-icons.mjs
 */
import { deflateSync } from 'node:zlib';
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const OUT = join(dirname(fileURLToPath(import.meta.url)), '..', 'public');

const DARK = [0x1c, 0x18, 0x20];
const ACCENT = [0xd9, 0xa0, 0xe8];
const SAMPLES = 4;

/** Rounded-rectangle signed distance, negative inside. */
function roundedRect(px, py, cx, cy, half, radius) {
  const dx = Math.abs(px - cx) - (half - radius);
  const dy = Math.abs(py - cy) - (half - radius);
  const ax = Math.max(dx, 0);
  const ay = Math.max(dy, 0);
  return Math.hypot(ax, ay) + Math.min(Math.max(dx, dy), 0) - radius;
}

/** Capsule (line with round caps) signed distance, negative inside. */
function capsule(px, py, ax, ay, bx, by, radius) {
  const vx = bx - ax;
  const vy = by - ay;
  const wx = px - ax;
  const wy = py - ay;
  const t = Math.max(0, Math.min(1, (wx * vx + wy * vy) / (vx * vx + vy * vy)));
  return Math.hypot(wx - vx * t, wy - vy * t) - radius;
}

/**
 * One sample of the mark in a 0..1 box. `scale` shrinks the drawing inside the tile, which the
 * maskable icon needs so a launcher can crop it to a circle.
 */
function sample(u, v, { rounded = true, scale = 1 } = {}) {
  const x = (u - 0.5) * scale + 0.5;
  const y = (v - 0.5) * scale + 0.5;

  const insideTile = rounded
    ? -roundedRect(x, y, 0.5, 0.5, 0.5, 0.25)
    : Math.min(x, 1 - x, y, 1 - y);

  const dx = x - 0.5;
  const dy = y - 0.5;
  const distance = Math.hypot(dx, dy);

  const ring = Math.abs(distance - 0.21875) - 0.03125;
  const dot = distance - 0.07;
  const tick = 0.03125; // half width of the four ticks
  const marks = Math.min(
    ring,
    dot,
    capsule(x, y, 0.5, 0.1875, 0.5, 0.3125, tick),
    capsule(x, y, 0.5, 0.6875, 0.5, 0.8125, tick),
    capsule(x, y, 0.1875, 0.5, 0.3125, 0.5, tick),
    capsule(x, y, 0.6875, 0.5, 0.8125, 0.5, tick),
  );

  if (insideTile <= 0) return [0, 0, 0, 0];

  // The accent wins over the tile wherever a mark covers the centre of the pixel.
  return marks <= 0 ? [...ACCENT, 255] : [...DARK, 255];
}

function render(size, options) {
  const pixels = Buffer.alloc(size * size * 4);

  for (let py = 0; py < size; py += 1) {
    for (let px = 0; px < size; px += 1) {
      let r = 0;
      let g = 0;
      let b = 0;
      let a = 0;

      for (let sy = 0; sy < SAMPLES; sy += 1) {
        for (let sx = 0; sx < SAMPLES; sx += 1) {
          const [sr, sg, sb, sa] = sample((px + (sx + 0.5) / SAMPLES) / size, (py + (sy + 0.5) / SAMPLES) / size, options);
          // Premultiply so a transparent corner does not darken the edge pixels.
          r += sr * sa;
          g += sg * sa;
          b += sb * sa;
          a += sa;
        }
      }

      const total = SAMPLES * SAMPLES;
      const offset = (py * size + px) * 4;
      const alpha = a / total;

      pixels[offset] = alpha === 0 ? 0 : Math.round(r / a);
      pixels[offset + 1] = alpha === 0 ? 0 : Math.round(g / a);
      pixels[offset + 2] = alpha === 0 ? 0 : Math.round(b / a);
      pixels[offset + 3] = Math.round(alpha);
    }
  }

  return encodePng(size, size, pixels);
}

function encodePng(width, height, rgba) {
  const stride = width * 4;
  const raw = Buffer.alloc((stride + 1) * height);

  for (let y = 0; y < height; y += 1) {
    raw[y * (stride + 1)] = 0; // filter: none
    rgba.copy(raw, y * (stride + 1) + 1, y * stride, (y + 1) * stride);
  }

  const chunk = (type, data) => {
    const length = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    const body = Buffer.concat([Buffer.from(type, 'ascii'), data]);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(crc32(body));
    return Buffer.concat([length, body, crc]);
  };

  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8; // bit depth
  header[9] = 6; // colour type: RGBA
  header[10] = 0;
  header[11] = 0;
  header[12] = 0;

  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', deflateSync(raw, { level: 9 })),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

const CRC_TABLE = Array.from({ length: 256 }, (_, index) => {
  let value = index;
  for (let bit = 0; bit < 8; bit += 1) value = value & 1 ? 0xedb88320 ^ (value >>> 1) : value >>> 1;
  return value >>> 0;
});

function crc32(buffer) {
  let crc = 0xffffffff;
  for (const byte of buffer) crc = CRC_TABLE[(crc ^ byte) & 0xff] ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

const icons = [
  ['icon-192.png', 192, { rounded: true, scale: 1 }],
  ['icon-512.png', 512, { rounded: true, scale: 1 }],
  ['icon-maskable-512.png', 512, { rounded: false, scale: 0.75 }],
];

for (const [name, size, options] of icons) {
  writeFileSync(join(OUT, name), render(size, options));
  console.log(`wrote public/${name} (${size}×${size})`);
}
