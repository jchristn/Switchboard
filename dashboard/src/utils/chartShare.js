// Copy a chart as CSV or as a PNG image (every chart's share menu: ChartFrame and ActivityChart).
//
// CSV: the data table behind the chart ({ columns: [{ key, label, csv?, render?, unit? }], rows }), which the
// panels build from the same state the chart draws (range, filters, split, percentile, toggles). The header row
// names each column with its unit ("p99 (ms)"): a column's `unit`, else the unit of the analytics formatter its
// cells render through (useAnalyticsFormat's `probeUnits`), else "UTC" for a column of timestamps. Values are raw
// (a number, not "1.2 K"), timestamps are ISO-8601 UTC, a gap is an empty cell, and quoting follows RFC 4180.
//
// PNG: the chart's frame painted onto a canvas at a pixel ratio of 2 (or the device's, when higher), with its
// title, legend, chart, and caption, plus a footer naming the time window. Painting walks the live DOM and reads computed styles:
// boxes are filled and stroked, text is drawn with the element's own font and color, and each <svg> is cloned
// with every element's computed paint properties inlined (CSS variables and theme rules do not reach an SVG drawn
// as an image) and drawn through an <img>. No foreignObject, so the canvas is never tainted in any browser. The
// dashboard uses system fonts only, which an SVG image can use without embedding.
//
// Clipboard: CSV goes through copyText (the Clipboard API, or execCommand on plain http); a PNG needs
// navigator.clipboard.write and ClipboardItem, which exist only in a secure context. When copying is not possible
// the file is downloaded instead, and the toast says so.

import { probeUnits } from '../hooks/useAnalyticsFormat';
import { copyText } from '../components/ui/CopyButton';

const ISO_DATE_TIME = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:?\d{2})$/;
const UNIT_PROBE_ROWS = 50;

/** RFC 4180 field quoting: a field holding a comma, a quote, or a line break is quoted, quotes doubled. */
export function csvField(value) {
  const text = value === null || value === undefined ? '' : String(value);
  return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
}

/** The text of a rendered cell: a string or number as is, a React element's text children joined. */
export function nodeText(node) {
  if (node === null || node === undefined || typeof node === 'boolean') return '';
  if (typeof node === 'string' || typeof node === 'number') return String(node);
  if (Array.isArray(node)) return node.map(nodeText).join('');
  if (typeof node === 'object' && node.props) return nodeText(node.props.children);
  return '';
}

function isPrimitive(value) {
  return value === null || value === undefined || ['string', 'number', 'boolean'].includes(typeof value);
}

/**
 * A cell's CSV value: the column's `csv(row)`, else the row's raw field, else (a field that is an object, or a
 * column with no field) the text the cell shows. Returns { value, raw } where `raw` says the value is not the
 * formatted text, so the header's unit applies to it.
 */
function cellValue(column, row) {
  if (column.csv) return { value: column.csv(row), raw: true };
  const field = row[column.key];
  if (field !== undefined && isPrimitive(field)) return { value: field, raw: true };
  if (column.render) return { value: nodeText(column.render(row)), raw: false };
  return { value: isPrimitive(field) ? field : '', raw: true };
}

/** A CSV value: gaps empty, timestamps as ISO-8601 UTC, numbers as plain numbers. */
function csvValue(value) {
  if (value === null || value === undefined) return '';
  if (typeof value === 'number') return Number.isFinite(value) ? String(value) : '';
  if (value instanceof Date) return Number.isNaN(value.getTime()) ? '' : value.toISOString();
  if (typeof value === 'string' && ISO_DATE_TIME.test(value)) {
    const time = new Date(value);
    return Number.isNaN(time.getTime()) ? value : time.toISOString();
  }
  return String(value);
}

/** The unit key of a column: its own `unit`, the one analytics formatter its cells render through, or null. */
export function columnUnit(column, rows) {
  if (column.unit !== undefined) return column.unit;
  if (!column.render) return null;
  const units = probeUnits(() => {
    rows.slice(0, UNIT_PROBE_ROWS).forEach((row) => column.render(row));
  });
  return units.size === 1 ? [...units][0] : null;
}

/**
 * CSV text for a table, with CRLF line ends and a trailing CRLF (RFC 4180).
 *
 * @param {{columns:object[], rows:object[]}} table
 * @param {(unit:string) => string} [unitLabel] The header text of a unit key ("ms", "UTC"); none when omitted.
 */
export function tableCsv(table, unitLabel = null) {
  const rows = table.rows ?? [];
  const cells = rows.map((row) => table.columns.map((column) => cellValue(column, row)));
  const header = table.columns.map((column, index) => {
    const label = typeof column.label === 'string' ? column.label : nodeText(column.label) || column.key;
    if (!unitLabel) return csvField(label);
    const values = cells.map((row) => row[index]).filter((cell) => cell.value !== '' && cell.value !== null && cell.value !== undefined);
    const raw = values.every((cell) => cell.raw);
    let unit = raw ? columnUnit(column, rows) : null;
    if (!unit && values.length && values.every((cell) => cell.value instanceof Date || (typeof cell.value === 'string' && ISO_DATE_TIME.test(cell.value)))) {
      unit = 'utc';
    }
    const text = unit ? unitLabel(unit) : '';
    return csvField(text ? `${label} (${text})` : label);
  });
  const lines = cells.map((row) => row.map((cell) => csvField(csvValue(cell.value))).join(','));
  return [header.join(','), ...lines].join('\r\n') + '\r\n';
}

/** "2026-12-08T0745Z": a UTC minute that is safe in a file name. */
export function fileStamp(ms) {
  const iso = new Date(ms).toISOString();
  return `${iso.slice(0, 10)}T${iso.slice(11, 13)}${iso.slice(14, 16)}Z`;
}

/** A file name from an export name and the window's end: "live-now-2026-12-08T0745Z.png". */
export function fileNameFor(exportName, extension, stampMs = null) {
  const base = String(exportName || 'chart').toLowerCase().replace(/[^a-z0-9._-]+/g, '-').replace(/^-+|-+$/g, '') || 'chart';
  const stamp = Number.isFinite(stampMs) ? `-${fileStamp(stampMs)}` : '';
  return `${base}${stamp}.${extension}`;
}

/** Save a Blob as a file through a temporary link. */
export function downloadBlob(blob, fileName) {
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = fileName;
  anchor.rel = 'noopener';
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** Whether this page can write an image to the clipboard (a secure context with ClipboardItem). */
export function canCopyImage() {
  return (
    typeof window !== 'undefined' &&
    window.isSecureContext !== false &&
    typeof navigator !== 'undefined' &&
    Boolean(navigator.clipboard) &&
    typeof navigator.clipboard.write === 'function' &&
    typeof window.ClipboardItem === 'function'
  );
}

/**
 * Copy CSV text, or download it as a file when the clipboard is not available.
 * Returns 'copied' or 'downloaded'.
 */
export async function copyCsv(text, fileName) {
  if (await copyText(text)) return 'copied';
  downloadBlob(new Blob([text], { type: 'text/csv;charset=utf-8' }), fileName);
  return 'downloaded';
}

/**
 * Copy a PNG to the clipboard, or download it when the page cannot write images (plain http on a host other than
 * localhost) or the write is refused. `render` returns a Promise of the PNG Blob; it is started here, inside the
 * click, and the ClipboardItem takes the promise, so the write stays within the user's gesture (Safari) while the
 * image is painted. Returns 'copied' or 'downloaded'; rejects when the image cannot be made.
 */
export async function copyPng(render, fileName) {
  const png = render();
  if (canCopyImage()) {
    let written = null;
    try {
      written = navigator.clipboard.write([new window.ClipboardItem({ 'image/png': png })]);
    } catch {
      written = null;
    }
    if (written) {
      try {
        await written;
        return 'copied';
      } catch {
        // The write was refused (permission, focus); a failed image rejects below.
      }
    }
  }
  const blob = await png;
  downloadBlob(blob, fileName);
  return 'downloaded';
}

// ---------------------------------------------------------------------------------------------------------
// PNG painting
// ---------------------------------------------------------------------------------------------------------

const SVG_NS = 'http://www.w3.org/2000/svg';
const SVG_STYLE_PROPERTIES = [
  'fill',
  'fill-opacity',
  'stroke',
  'stroke-width',
  'stroke-dasharray',
  'stroke-opacity',
  'stroke-linecap',
  'stroke-linejoin',
  'opacity',
  'color',
  'font-family',
  'font-size',
  'font-weight',
  'font-style',
  'text-anchor',
  'dominant-baseline',
  'visibility',
  'display',
];
const PADDING = 16;
const FOOTER_GAP = 10;

function transparent(color) {
  return !color || color === 'transparent' || /rgba\([^)]*,\s*0\)$/.test(color.replace(/\s+/g, ' ').trim());
}

/** The opaque background behind an element: the first painted background up its ancestors, else the theme's. */
export function opaqueBackground(element) {
  for (let node = element; node && node.nodeType === 1; node = node.parentElement) {
    const color = getComputedStyle(node).backgroundColor;
    if (!transparent(color)) return color;
  }
  const theme = document.documentElement.getAttribute('data-theme');
  return theme === 'dark' ? '#111827' : '#ffffff';
}

function px(value) {
  const number = parseFloat(value);
  return Number.isFinite(number) ? number : 0;
}

function fontOf(style) {
  return `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
}

function roundRect(context, x, y, width, height, radius) {
  const r = Math.max(0, Math.min(radius, width / 2, height / 2));
  context.beginPath();
  context.moveTo(x + r, y);
  context.lineTo(x + width - r, y);
  context.arcTo(x + width, y, x + width, y + r, r);
  context.lineTo(x + width, y + height - r);
  context.arcTo(x + width, y + height, x + width - r, y + height, r);
  context.lineTo(x + r, y + height);
  context.arcTo(x, y + height, x, y + height - r, r);
  context.lineTo(x, y + r);
  context.arcTo(x, y, x + r, y, r);
  context.closePath();
}

function hidden(style, rect) {
  if (style.display === 'none' || style.visibility === 'hidden' || style.visibility === 'collapse') return true;
  if (style.opacity !== '' && px(style.opacity) === 0) return true;
  // Screen-reader-only text is clipped to a 1px box.
  return rect.width <= 1 && rect.height <= 1;
}

function paintBox(context, style, rect, origin) {
  const x = rect.left - origin.left;
  const y = rect.top - origin.top;
  const radius = px(style.borderTopLeftRadius);
  if (!transparent(style.backgroundColor)) {
    context.fillStyle = style.backgroundColor;
    roundRect(context, x, y, rect.width, rect.height, radius);
    context.fill();
  }
  const sides = [
    ['Top', x, y, rect.width, px(style.borderTopWidth)],
    ['Bottom', x, y + rect.height - px(style.borderBottomWidth), rect.width, px(style.borderBottomWidth)],
    ['Left', x, y, px(style.borderLeftWidth), rect.height],
    ['Right', x + rect.width - px(style.borderRightWidth), y, px(style.borderRightWidth), rect.height],
  ].filter(([side, , , width, height]) => width > 0 && height > 0 && style[`border${side}Style`] !== 'none' && !transparent(style[`border${side}Color`]));
  if (!sides.length) return;
  const uniform =
    sides.length === 4 &&
    sides.every(([side]) => style[`border${side}Color`] === style.borderTopColor && px(style[`border${side}Width`]) === px(style.borderTopWidth));
  if (uniform && radius > 0) {
    const width = px(style.borderTopWidth);
    context.strokeStyle = style.borderTopColor;
    context.lineWidth = width;
    roundRect(context, x + width / 2, y + width / 2, rect.width - width, rect.height - width, Math.max(0, radius - width / 2));
    context.stroke();
    return;
  }
  sides.forEach(([side, sx, sy, width, height]) => {
    context.fillStyle = style[`border${side}Color`];
    context.fillRect(sx, sy, width, height);
  });
}

function transformText(text, style) {
  if (style.textTransform === 'uppercase') return text.toUpperCase();
  if (style.textTransform === 'lowercase') return text.toLowerCase();
  return text;
}

function paintText(context, node, style, origin) {
  const raw = node.data;
  if (!raw || !raw.trim()) return;
  context.font = fontOf(style);
  context.fillStyle = style.color;
  context.textBaseline = 'middle';
  const rtl = style.direction === 'rtl';
  context.textAlign = rtl ? 'right' : 'left';
  const range = document.createRange();
  range.selectNodeContents(node);
  const rects = [...range.getClientRects()].filter((rect) => rect.width > 0);
  if (!rects.length) return;
  const draw = (text, rect) => {
    const x = (rtl ? rect.right : rect.left) - origin.left;
    context.fillText(transformText(text, style), x, rect.top + rect.height / 2 - origin.top);
  };
  if (rects.length === 1) {
    draw(raw.replace(/\s+/g, ' ').trim(), rects[0]);
    return;
  }
  // Wrapped text: place each word where the browser laid it out.
  const words = /\S+/g;
  let match = words.exec(raw);
  while (match) {
    const word = document.createRange();
    word.setStart(node, match.index);
    word.setEnd(node, match.index + match[0].length);
    const rect = [...word.getClientRects()].find((entry) => entry.width > 0);
    if (rect) draw(match[0], rect);
    match = words.exec(raw);
  }
}

/** A standalone SVG document for an on-screen <svg>, with every element's computed paint properties inlined. */
export function standaloneSvg(svg, width, height, scale) {
  const clone = svg.cloneNode(true);
  const originals = [svg, ...svg.querySelectorAll('*')];
  const copies = [clone, ...clone.querySelectorAll('*')];
  originals.forEach((original, index) => {
    const copy = copies[index];
    if (!copy || !copy.setAttribute) return;
    const style = getComputedStyle(original);
    const inline = SVG_STYLE_PROPERTIES.map((name) => {
      const value = style.getPropertyValue(name);
      return value ? `${name}:${value}` : null;
    })
      .filter(Boolean)
      .join(';');
    if (inline) copy.setAttribute('style', inline);
    copy.removeAttribute('class');
    copy.removeAttribute('tabindex');
    if (copy.tagName && copy.tagName.toLowerCase() === 'title') copy.remove();
  });
  clone.setAttribute('xmlns', SVG_NS);
  // Without a viewBox, user units are pixels: keep them mapped to the on-screen box when the image is enlarged.
  if (!clone.getAttribute('viewBox')) clone.setAttribute('viewBox', `0 0 ${width} ${height}`);
  clone.setAttribute('width', String(Math.round(width * scale)));
  clone.setAttribute('height', String(Math.round(height * scale)));
  return new XMLSerializer().serializeToString(clone);
}

function loadSvgImage(markup) {
  return new Promise((resolve, reject) => {
    const url = URL.createObjectURL(new Blob([markup], { type: 'image/svg+xml;charset=utf-8' }));
    const image = new Image();
    image.onload = () => {
      URL.revokeObjectURL(url);
      resolve(image);
    };
    image.onerror = () => {
      URL.revokeObjectURL(url);
      reject(new Error('The chart image could not be drawn.'));
    };
    image.src = url;
  });
}

async function paintElement(context, element, origin, options) {
  if (options.exclude && element.matches?.(options.exclude)) return;
  const style = getComputedStyle(element);
  if (style.display === 'contents') {
    for (const child of element.childNodes) {
      if (child.nodeType === 3) paintText(context, child, style, origin);
      else if (child.nodeType === 1) await paintElement(context, child, origin, options);
    }
    return;
  }
  const rect = element.getBoundingClientRect();
  if (hidden(style, rect)) return;

  if (element.namespaceURI === SVG_NS && element.tagName.toLowerCase() === 'svg') {
    if (rect.width < 2 || rect.height < 2) return;
    const image = await options.loadImage(standaloneSvg(element, rect.width, rect.height, options.scale));
    context.drawImage(image, rect.left - origin.left, rect.top - origin.top, rect.width, rect.height);
    return;
  }

  paintBox(context, style, rect, origin);

  const clip = style.overflowX !== 'visible' || style.overflowY !== 'visible';
  if (clip) {
    context.save();
    context.beginPath();
    context.rect(rect.left - origin.left, rect.top - origin.top, rect.width, rect.height);
    context.clip();
  }
  for (const child of element.childNodes) {
    if (child.nodeType === 3) paintText(context, child, style, origin);
    else if (child.nodeType === 1) await paintElement(context, child, origin, options);
  }
  if (clip) context.restore();
}

/**
 * Paint an element to a PNG Blob.
 *
 * @param {Element} root The chart's frame.
 * @param {{exclude?:string, footer?:string, scale?:number, createCanvas?:Function, loadImage?:Function}} options
 *   `exclude` is a selector for parts left out (buttons, tooltips); `footer` a line drawn under the frame (the time
 *   window, wrapped to the frame's width); `scale` the pixel ratio (the device's, at least 2).
 */
export async function renderPng(root, options = {}) {
  const scale = options.scale ?? Math.max(2, (typeof window !== 'undefined' && window.devicePixelRatio) || 1);
  const createCanvas = options.createCanvas ?? (() => document.createElement('canvas'));
  const loadImage = options.loadImage ?? loadSvgImage;
  const rootRect = root.getBoundingClientRect();
  const rootStyle = getComputedStyle(root);
  const width = Math.ceil(rootRect.width + PADDING * 2);

  const canvas = createCanvas();
  const context = canvas.getContext('2d');
  if (!context) throw new Error('Canvas is not available.');

  // The footer wraps at word boundaries to the frame's width, so a phone-width chart keeps its whole window.
  const footerSize = Math.max(11, (px(rootStyle.fontSize) || 14) - 1);
  const footerFont = `${rootStyle.fontStyle} 400 ${footerSize}px ${rootStyle.fontFamily}`;
  const footerLines = [];
  if (options.footer) {
    context.font = footerFont;
    const room = width - PADDING * 2;
    options.footer.split(/\s+/).forEach((word) => {
      const last = footerLines.length - 1;
      const joined = last >= 0 ? `${footerLines[last]} ${word}` : word;
      if (last >= 0 && context.measureText(joined).width <= room) footerLines[last] = joined;
      else footerLines.push(word);
    });
  }
  const lineHeight = Math.ceil(footerSize * 1.5);
  const footerHeight = footerLines.length ? footerLines.length * lineHeight + FOOTER_GAP : 0;
  const height = Math.ceil(rootRect.height + PADDING * 2 + footerHeight);

  // Sizing the canvas resets its context state.
  canvas.width = Math.round(width * scale);
  canvas.height = Math.round(height * scale);
  context.scale(scale, scale);
  context.fillStyle = opaqueBackground(root);
  context.fillRect(0, 0, width, height);

  const origin = { left: rootRect.left - PADDING, top: rootRect.top - PADDING };
  await paintElement(context, root, origin, { exclude: options.exclude, loadImage, scale });

  if (footerLines.length) {
    context.font = footerFont;
    context.fillStyle = options.footerColor || rootStyle.color;
    context.textBaseline = 'middle';
    const rtl = rootStyle.direction === 'rtl';
    context.textAlign = rtl ? 'right' : 'left';
    const top = height - PADDING - footerLines.length * lineHeight;
    footerLines.forEach((line, index) => context.fillText(line, rtl ? width - PADDING : PADDING, top + index * lineHeight + lineHeight / 2));
  }

  return new Promise((resolve, reject) => {
    canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('The image could not be encoded.'))), 'image/png');
  });
}
