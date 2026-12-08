// The per-chart share menu: one icon-only button per chart with an accessible name and tooltip, a keyboard
// menu with Copy CSV, Copy PNG, Download CSV, and Download PNG, and the toasts and fallbacks of each.

import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from '../../i18n';

const mocks = vi.hoisted(() => ({ app: { showSuccess: vi.fn(), showError: vi.fn() } }));
vi.mock('../../context/AppContext', () => ({ useApp: () => mocks.app }));

import ChartFrame from './ChartFrame';
import ActivityChart from '../ui/ActivityChart';
import { tipOf } from '../../test/tooltip';

const t = (key, opts) => i18n.t(key, opts);
const T0 = Date.UTC(2026, 11, 8, 7, 0);

const table = {
  columns: [
    { key: 'time', label: 'Bucket', csv: (row) => new Date(row.time).toISOString() },
    { key: 'value', label: 'Requests', unit: 'count' },
  ],
  rows: [
    { id: 1, time: T0, value: 5 },
    { id: 2, time: T0 + 60000, value: null },
  ],
};

function frame(props = {}) {
  return render(
    <MemoryRouter>
      <ChartFrame title="Requests" exportName="traffic" table={table} legend={[{ key: 'a', label: 'All', color: 'red' }]} {...props}>
        <svg className="sb-an-chart" viewBox="0 0 10 10">
          <rect width="5" height="5" />
        </svg>
      </ChartFrame>
    </MemoryRouter>
  );
}

const original = { clipboard: navigator.clipboard, ClipboardItem: window.ClipboardItem, secure: window.isSecureContext, Image: window.Image };
let downloads;

beforeEach(() => {
  i18n.changeLanguage('en');
  mocks.app.showSuccess.mockReset();
  mocks.app.showError.mockReset();
  downloads = [];
  URL.createObjectURL = vi.fn(() => 'blob:test');
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click() {
    downloads.push(this.download);
  });
});

afterEach(() => {
  Object.defineProperty(navigator, 'clipboard', { value: original.clipboard, configurable: true });
  Object.defineProperty(window, 'isSecureContext', { value: original.secure, configurable: true });
  window.ClipboardItem = original.ClipboardItem;
  window.Image = original.Image;
  vi.restoreAllMocks();
});

function secureClipboard(clipboard) {
  Object.defineProperty(window, 'isSecureContext', { value: true, configurable: true });
  Object.defineProperty(navigator, 'clipboard', { value: clipboard, configurable: true });
  window.ClipboardItem = function ClipboardItem(items) {
    this.items = items;
  };
}

function noClipboard() {
  Object.defineProperty(window, 'isSecureContext', { value: false, configurable: true });
  Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true });
  delete window.ClipboardItem;
  document.execCommand = vi.fn(() => false);
}

/** A 2D canvas and an <img> that loads at once, which jsdom does not provide. */
function mockCanvas() {
  const context = new Proxy(
    { measureText: (text) => ({ width: text.length * 7 }) },
    { get: (target, name) => (name in target ? target[name] : () => {}), set: (target, name, value) => ((target[name] = value), true) }
  );
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(() => context);
  vi.spyOn(HTMLCanvasElement.prototype, 'toBlob').mockImplementation((callback, type) => callback(new Blob(['\x89PNG'], { type })));
  window.Image = class {
    set src(value) {
      this.value = value;
      setTimeout(() => this.onload());
    }
  };
}

function openMenu() {
  const button = screen.getByRole('button', { name: t('analytics.share.chartLabel', { title: 'Requests' }) });
  fireEvent.click(button);
  return button;
}

describe('chart share menu', () => {
  it('is one icon-only button with a name and a tooltip, and a menu of four items', () => {
    frame();
    const button = screen.getByRole('button', { name: 'Share chart: Requests' });
    expect(button).not.toHaveAttribute('title');
    expect(tipOf(button)).toBe(t('analytics.share.chartTip'));
    expect(button).toHaveAttribute('aria-haspopup', 'menu');
    expect(button.textContent).toBe('');
    fireEvent.click(button);
    expect(screen.getAllByRole('menuitem').map((item) => item.textContent)).toEqual(['Copy CSV', 'Copy PNG', 'Download CSV', 'Download PNG']);
    screen.getAllByRole('menuitem').forEach((item) => expect(item.title).toBeTruthy());
  });

  it('offers only the PNG items for a chart with no data table, and nothing while loading', () => {
    const { unmount } = frame({ table: null });
    openMenu();
    expect(screen.getAllByRole('menuitem').map((item) => item.textContent)).toEqual(['Copy PNG', 'Download PNG']);
    unmount();
    frame({ state: { loading: true } });
    expect(screen.queryByRole('button', { name: 'Share chart: Requests' })).toBeNull();
  });

  it('moves with the arrow keys, closes on Escape, and returns focus to the button', async () => {
    frame();
    const button = openMenu();
    const items = screen.getAllByRole('menuitem');
    await waitFor(() => expect(items[0]).toHaveFocus());
    fireEvent.keyDown(items[0], { key: 'ArrowDown' });
    expect(items[1]).toHaveFocus();
    fireEvent.keyDown(items[1], { key: 'End' });
    expect(items[3]).toHaveFocus();
    fireEvent.keyDown(items[3], { key: 'ArrowDown' });
    expect(items[0]).toHaveFocus();
    fireEvent.keyDown(items[0], { key: 'Escape' });
    expect(screen.queryByRole('menu')).toBeNull();
    expect(button).toHaveFocus();
    fireEvent.keyDown(button, { key: 'ArrowDown' });
    expect(screen.getByRole('menu')).toBeInTheDocument();
  });

  it('copies the CSV and says so', async () => {
    const clipboard = { writeText: vi.fn().mockResolvedValue(undefined) };
    secureClipboard(clipboard);
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Copy CSV' }));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalledWith(t('analytics.share.copiedCsv')));
    expect(clipboard.writeText).toHaveBeenCalledWith('Bucket (UTC),Requests (count)\r\n2026-12-08T07:00:00.000Z,5\r\n2026-12-08T07:01:00.000Z,\r\n');
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('downloads the CSV when there is no clipboard, and says so', async () => {
    noClipboard();
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Copy CSV' }));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalled());
    expect(downloads).toEqual([expect.stringMatching(/^traffic(-\d{4}-\d\d-\d\dT\d{4}Z)?\.csv$/)]);
    expect(mocks.app.showSuccess.mock.calls[0][0]).toBe(t('analytics.share.downloaded', { file: downloads[0] }));
  });

  it('copies the PNG through ClipboardItem', async () => {
    mockCanvas();
    const clipboard = { write: vi.fn((items) => items[0].items['image/png']) };
    secureClipboard(clipboard);
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Copy PNG' }));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalledWith(t('analytics.share.copiedPng')));
    const blob = await clipboard.write.mock.calls[0][0][0].items['image/png'];
    expect(blob.type).toBe('image/png');
    expect(downloads).toEqual([]);
  });

  it('downloads the PNG in a non-secure context, and says so', async () => {
    mockCanvas();
    noClipboard();
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Copy PNG' }));
    await waitFor(() => expect(mocks.app.showSuccess).toHaveBeenCalled());
    expect(downloads).toEqual([expect.stringMatching(/^traffic.*\.png$/)]);
    expect(mocks.app.showSuccess.mock.calls[0][0]).toContain(downloads[0]);
  });

  it('shows an error when the image cannot be made', async () => {
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(() => null);
    secureClipboard({ write: vi.fn((items) => items[0].items['image/png']) });
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Copy PNG' }));
    await waitFor(() => expect(mocks.app.showError).toHaveBeenCalledWith(t('analytics.share.pngFailed')));
  });

  it('downloads CSV and PNG files named for the chart', async () => {
    mockCanvas();
    frame();
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Download CSV' }));
    openMenu();
    fireEvent.click(screen.getByRole('menuitem', { name: 'Download PNG' }));
    await waitFor(() => expect(downloads).toHaveLength(2));
    expect(downloads[0]).toMatch(/^traffic.*\.csv$/);
    expect(downloads[1]).toMatch(/^traffic.*\.png$/);
  });
});

describe('ActivityChart share menu', () => {
  it('has the same share button and names its files with the window end', async () => {
    const now = Date.UTC(2026, 11, 8, 7, 45, 20);
    render(<ActivityChart data={[]} rangeId="hour" nowMs={now} title="Request activity" exportName="request-activity" />);
    fireEvent.click(screen.getByRole('button', { name: 'Share chart: Request activity' }));
    expect(screen.getAllByRole('menuitem')).toHaveLength(4);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Download CSV' }));
    expect(downloads).toEqual(['request-activity-2026-12-08T0745Z.csv']);
  });
});
