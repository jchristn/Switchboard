import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { renderHook } from '@testing-library/react';
import { createElement } from 'react';
import i18n from '../i18n';
import { useAnalyticsFormat } from '../hooks/useAnalyticsFormat';
import { timeTable } from '../components/analytics/panels/chartPanelKit';
import { activityTable, generateBuckets, mergeBuckets } from '../components/ui/ActivityChart';
import { canCopyImage, copyCsv, copyPng, csvField, fileNameFor, fileStamp, nodeText, renderPng, standaloneSvg, tableCsv } from './chartShare';

const t = (key, opts) => i18n.t(key, opts);
const unitLabel = (unit) => t(`analytics.share.units.${unit}`);
const fmt = { dateTime: (value) => new Date(value).toISOString() };

function format() {
  return renderHook(() => useAnalyticsFormat()).result.current;
}

const T0 = Date.UTC(2026, 11, 8, 7, 0);

describe('CSV generation', () => {
  beforeEach(() => i18n.changeLanguage('en'));

  it('writes one column per series, ISO-8601 UTC times, units in the header, and gaps as empty cells', () => {
    const f = format();
    const series = [
      { key: 'p50', label: 'p50', values: [12.5, null, 30] },
      { key: 'p99', label: 'p99', values: [80, undefined, Number.NaN] },
    ];
    const csv = tableCsv(timeTable([T0, T0 + 60000, T0 + 120000], series, f.latency, t, fmt), unitLabel);
    expect(csv).toBe(
      'Bucket (UTC),p50 (ms),p99 (ms)\r\n' +
        '2026-12-08T07:00:00.000Z,12.5,80\r\n' +
        '2026-12-08T07:01:00.000Z,,\r\n' +
        '2026-12-08T07:02:00.000Z,30,\r\n'
    );
  });

  it('labels a split (one series per group) with the formatter unit, even when the first rows are gaps', () => {
    const f = format();
    const series = [
      { key: 'listener-a', label: 'a (HTTP)', values: [null, 4] },
      { key: 'listener-b', label: 'b, "west"', values: [null, 0.5] },
    ];
    const csv = tableCsv(timeTable([T0, T0 + 60000], series, f.rate, t, fmt), unitLabel);
    const [header, first, second] = csv.split('\r\n');
    expect(header).toBe('Bucket (UTC),a (HTTP) (per second),"b, ""west"" (per second)"');
    expect(first).toBe('2026-12-08T07:00:00.000Z,,');
    expect(second).toBe('2026-12-08T07:01:00.000Z,4,0.5');
  });

  it('copies table rows: a unit from the formatter a cell renders through, text for a column with no raw field', () => {
    const f = format();
    const table = {
      columns: [
        { key: 'endpoint', label: 'Endpoint', render: (row) => createElement('span', { className: 'x' }, row.endpoint) },
        { key: 'count', label: 'Requests', render: (row) => f.count(row.count) },
        { key: 'share', label: 'Share', render: (row) => f.share(row.share) },
        { key: 'latency', label: 'p99', render: (row) => f.latency(row.latency.p99), csv: (row) => row.latency.p99 },
        { key: 'bytes', label: 'In / out', render: (row) => `${f.bytes(row.in)} / ${f.bytes(row.out)}` },
        { key: 'seen', label: 'Last seen' },
        { key: 'sharePercent', label: 'Share of all', unit: 'percent', render: (row) => f.share(row.sharePercent / 100) },
      ],
      rows: [
        { endpoint: 'orders\nv2', count: 125000, share: 0.25, latency: { p99: 41.2 }, in: 10, out: 20, seen: '2026-12-08T08:45:00+01:00', sharePercent: 25 },
      ],
    };
    const [header, row] = tableCsv(table, unitLabel).split('\r\n');
    expect(header).toBe('Endpoint,Requests (count),Share (ratio 0-1),p99 (ms),In / out,Last seen (UTC),Share of all (%)');
    expect(row).toBe('"orders\nv2",125000,0.25,41.2,10 B / 20 B,2026-12-08T07:45:00.000Z,25');
  });

  it('quotes fields per RFC 4180 and ends every record with CRLF', () => {
    expect(csvField('plain')).toBe('plain');
    expect(csvField('a,b')).toBe('"a,b"');
    expect(csvField('say "hi"')).toBe('"say ""hi"""');
    expect(csvField('line\r\nbreak')).toBe('"line\r\nbreak"');
    expect(csvField(null)).toBe('');
    const csv = tableCsv({ columns: [{ key: 'a', label: 'A' }], rows: [{ a: 1 }, { a: 2 }] });
    expect(csv).toBe('A\r\n1\r\n2\r\n');
  });

  it('reads the text of rendered cells', () => {
    expect(nodeText(createElement('span', null, 'a', createElement('b', null, 'b'), 3))).toBe('ab3');
    expect(nodeText(null)).toBe('');
  });

  it('writes the activity chart with its success and failure counts, or its series, and a total', () => {
    const buckets = mergeBuckets(generateBuckets('hour', T0 + 30000), [{ bucketStartUtc: new Date(T0).toISOString(), success: 3, failure: 1 }]);
    const lines = tableCsv(activityTable(buckets, null, t), unitLabel).trim().split('\r\n');
    expect(lines[0]).toBe('Bucket (UTC),Success (count),Failure (count),Total (count)');
    expect(lines).toHaveLength(61);
    expect(lines[60]).toBe('2026-12-08T07:00:00.000Z,3,1,4');
    const series = [{ key: 'closed', label: 'Closed', color: 'red' }];
    const seriesLines = tableCsv(activityTable(buckets, series, t), unitLabel).split('\r\n');
    expect(seriesLines[0]).toBe('Bucket (UTC),Closed (count),Total (count)');
  });

  it('names files from the export name and the window end', () => {
    expect(fileStamp(Date.UTC(2026, 11, 8, 7, 45, 31))).toBe('2026-12-08T0745Z');
    expect(fileNameFor('live-now', 'png', Date.UTC(2026, 11, 8, 7, 45))).toBe('live-now-2026-12-08T0745Z.png');
    expect(fileNameFor('Request Activity!', 'csv')).toBe('request-activity.csv');
  });
});

describe('clipboard and fallbacks', () => {
  const original = { clipboard: navigator.clipboard, ClipboardItem: window.ClipboardItem, secure: window.isSecureContext };
  let clicks;

  beforeEach(() => {
    clicks = [];
    URL.createObjectURL = vi.fn(() => 'blob:test');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click() {
      clicks.push(this.download);
    });
  });

  afterEach(() => {
    Object.defineProperty(navigator, 'clipboard', { value: original.clipboard, configurable: true });
    window.ClipboardItem = original.ClipboardItem;
    Object.defineProperty(window, 'isSecureContext', { value: original.secure, configurable: true });
    vi.restoreAllMocks();
  });

  function secure(clipboard) {
    Object.defineProperty(window, 'isSecureContext', { value: true, configurable: true });
    Object.defineProperty(navigator, 'clipboard', { value: clipboard, configurable: true });
    window.ClipboardItem = function ClipboardItem(items) {
      this.items = items;
    };
  }

  function insecure() {
    Object.defineProperty(window, 'isSecureContext', { value: false, configurable: true });
    Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true });
    delete window.ClipboardItem;
  }

  it('writes CSV as text to the clipboard', async () => {
    const clipboard = { writeText: vi.fn().mockResolvedValue(undefined) };
    secure(clipboard);
    expect(await copyCsv('A\r\n1\r\n', 'a.csv')).toBe('copied');
    expect(clipboard.writeText).toHaveBeenCalledWith('A\r\n1\r\n');
    expect(clicks).toEqual([]);
  });

  it('downloads the CSV when no clipboard works', async () => {
    insecure();
    document.execCommand = vi.fn(() => false);
    expect(await copyCsv('A\r\n', 'a.csv')).toBe('downloaded');
    expect(clicks).toEqual(['a.csv']);
  });

  it('writes a PNG through a ClipboardItem holding the image promise', async () => {
    const clipboard = { write: vi.fn().mockResolvedValue(undefined) };
    secure(clipboard);
    expect(canCopyImage()).toBe(true);
    const blob = new Blob(['png'], { type: 'image/png' });
    expect(await copyPng(() => Promise.resolve(blob), 'a.png')).toBe('copied');
    const [[items]] = clipboard.write.mock.calls;
    await expect(items[0].items['image/png']).resolves.toBe(blob);
    expect(clicks).toEqual([]);
  });

  it('downloads the PNG in a non-secure context, and when the write is refused', async () => {
    insecure();
    expect(canCopyImage()).toBe(false);
    const blob = new Blob(['png'], { type: 'image/png' });
    expect(await copyPng(() => Promise.resolve(blob), 'a.png')).toBe('downloaded');
    secure({ write: vi.fn().mockRejectedValue(new Error('NotAllowedError')) });
    expect(await copyPng(() => Promise.resolve(blob), 'b.png')).toBe('downloaded');
    expect(clicks).toEqual(['a.png', 'b.png']);
  });

  it('rejects when the image cannot be made', async () => {
    secure({ write: vi.fn((items) => items[0].items['image/png']) });
    await expect(copyPng(() => Promise.reject(new Error('no canvas')), 'a.png')).rejects.toThrow('no canvas');
    expect(clicks).toEqual([]);
  });
});

describe('PNG painting', () => {
  function rect(left, top, width, height) {
    return { left, top, width, height, right: left + width, bottom: top + height, x: left, y: top };
  }

  function mockCanvas() {
    const calls = [];
    const context = new Proxy(
      {},
      {
        get(target, name) {
          if (name in target) return target[name];
          if (name === 'measureText') return (text) => ({ width: text.length * 7 });
          return (...args) => calls.push([name, ...args]);
        },
        set(target, name, value) {
          target[name] = value;
          calls.push([`set:${String(name)}`, value]);
          return true;
        },
      }
    );
    const canvas = {
      getContext: () => context,
      toBlob: (callback, type) => callback(new Blob(['png'], { type })),
    };
    return { canvas, calls };
  }

  it('paints the frame at 2x with an opaque background, its text, its SVG chart, and the window footer', async () => {
    document.body.innerHTML = `
      <figure class="frame" style="background-color: rgb(20, 20, 30); color: rgb(230, 230, 230)">
        <h3 class="title">Requests</h3>
        <div class="sb-an-frame__actions"><button>Share</button></div>
        <ul><li class="legend">p99</li></ul>
        <svg class="chart" viewBox="0 0 100 50"><line x1="0" x2="100" y1="10" y2="10" style="stroke: rgb(255, 0, 0)"></line><title>tip</title></svg>
      </figure>`;
    const figure = document.querySelector('.frame');
    const boxes = new Map([
      [figure, rect(100, 50, 400, 200)],
      [document.querySelector('.title'), rect(116, 66, 120, 20)],
      [document.querySelector('svg'), rect(116, 120, 300, 100)],
    ]);
    vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(function box() {
      return boxes.get(this) ?? rect(120, 100, 50, 16);
    });
    document.createRange = () => ({
      selectNodeContents() {},
      setStart() {},
      setEnd() {},
      getClientRects: () => [rect(116, 66, 80, 20)],
    });
    const { canvas, calls } = mockCanvas();
    const loadImage = vi.fn().mockResolvedValue({ image: true });

    const blob = await renderPng(figure, { exclude: '.sb-an-frame__actions', footer: 'Dec 8 to Dec 8', scale: 2, createCanvas: () => canvas, loadImage });

    expect(blob.type).toBe('image/png');
    expect(canvas.width).toBe((400 + 32) * 2);
    expect(calls.find((call) => call[0] === 'scale')).toEqual(['scale', 2, 2]);
    expect(calls).toContainEqual(['set:fillStyle', 'rgb(20, 20, 30)']);
    expect(calls.find((call) => call[0] === 'fillRect')).toEqual(['fillRect', 0, 0, 432, expect.any(Number)]);
    const texts = calls.filter((call) => call[0] === 'fillText').map((call) => call[1]);
    expect(texts).toEqual(['Requests', 'p99', 'Dec 8 to Dec 8']);
    expect(texts).not.toContain('Share');
    const markup = loadImage.mock.calls[0][0];
    expect(markup).toContain('xmlns="http://www.w3.org/2000/svg"');
    expect(markup).toContain('stroke:');
    expect(markup).not.toContain('<title>');
    expect(markup).toContain('width="600"');
    expect(calls).toContainEqual(['drawImage', { image: true }, 116 - 84, 120 - 34, 300, 100]);
  });

  it('wraps a footer wider than the frame instead of cutting it off', async () => {
    document.body.innerHTML = '<figure class="frame" style="background-color: white"></figure>';
    const figure = document.querySelector('.frame');
    vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(() => rect(0, 0, 100, 50));
    const { canvas, calls } = mockCanvas();
    await renderPng(figure, { footer: 'Dec 8, 2026, 07:09 PST to Dec 8, 2026, 08:08 PST', scale: 2, createCanvas: () => canvas, loadImage: vi.fn() });
    const lines = calls.filter((call) => call[0] === 'fillText').map((call) => call[1]);
    expect(lines.length).toBeGreaterThan(1);
    expect(lines.join(' ')).toBe('Dec 8, 2026, 07:09 PST to Dec 8, 2026, 08:08 PST');
    lines.forEach((line) => expect(line.length * 7).toBeLessThanOrEqual(100));
    expect(canvas.height).toBeGreaterThan((50 + 32) * 2);
  });

  it('inlines computed paint properties so theme variables survive outside the page', () => {
    document.body.innerHTML = '<svg viewBox="0 0 10 10"><rect class="bar" width="5" height="5" style="fill: rgb(1, 2, 3)"></rect></svg>';
    const markup = standaloneSvg(document.querySelector('svg'), 100, 50, 2);
    expect(markup).toMatch(/<rect[^>]*style="[^"]*fill: ?rgb\(1, 2, 3\)/);
    expect(markup).not.toContain('class=');
    expect(markup).toContain('height="100"');
  });
});
