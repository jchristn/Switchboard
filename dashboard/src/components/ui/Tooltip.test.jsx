// The styled tooltip of icon-only controls: hover delay, keyboard focus, Escape, aria-describedby, one at a time,
// placement (flip and clamp, RTL), and its use on the Analytics chart frame's table toggle and share button.
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, createEvent, act } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import i18n from '../../i18n';
import Tooltip, { HIDE_DELAY_MS, SHOW_DELAY_MS, computeTooltipPosition } from './Tooltip';
import ChartFrame from '../analytics/ChartFrame';

const t = (key, opts) => i18n.t(key, opts);

function rect(left, top, width, height) {
  return { left, top, width, height, right: left + width, bottom: top + height, x: left, y: top, toJSON: () => ({}) };
}

function IconButton({ label = 'Refresh', tip = 'Reload the data now.', ...props }) {
  return (
    <Tooltip tip={tip}>
      <button type="button" aria-label={label} title="native" {...props}>
        <svg />
      </button>
    </Tooltip>
  );
}

const hover = (el) => fireEvent.pointerEnter(el, { pointerType: 'mouse' });
const tabTo = (el) => {
  fireEvent.keyDown(document.body, { key: 'Tab' });
  fireEvent.focus(el);
};

beforeEach(() => {
  i18n.changeLanguage('en');
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('Tooltip', () => {
  it('drops the native title and shows nothing until asked', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    expect(button).not.toHaveAttribute('title');
    expect(button).not.toHaveAttribute('aria-describedby');
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('shows after the hover delay, not before, and hides on leave', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    hover(button);
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS - 50));
    expect(screen.queryByRole('tooltip')).toBeNull();
    act(() => vi.advanceTimersByTime(50));
    expect(screen.getByRole('tooltip')).toHaveTextContent('Reload the data now.');
    fireEvent.pointerLeave(button, { pointerType: 'mouse' });
    act(() => vi.advanceTimersByTime(HIDE_DELAY_MS));
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('cancels the show when the pointer leaves before the delay, and ignores touch', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    hover(button);
    fireEvent.pointerLeave(button, { pointerType: 'mouse' });
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS * 2));
    expect(screen.queryByRole('tooltip')).toBeNull();
    // jsdom has no PointerEvent, so set pointerType on the event React turns into pointerenter.
    const touch = createEvent.pointerOver(button);
    Object.defineProperty(touch, 'pointerType', { value: 'touch' });
    fireEvent(button, touch);
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS * 2));
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('stays while the pointer moves onto the tooltip itself', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    hover(button);
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS));
    fireEvent.pointerLeave(button, { pointerType: 'mouse' });
    fireEvent.pointerEnter(screen.getByRole('tooltip'), { pointerType: 'mouse' });
    act(() => vi.advanceTimersByTime(HIDE_DELAY_MS * 3));
    expect(screen.getByRole('tooltip')).toBeInTheDocument();
  });

  it('shows at once on keyboard focus, not on a click focus, and hides on blur', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    fireEvent.pointerDown(document.body);
    fireEvent.focus(button);
    expect(screen.queryByRole('tooltip')).toBeNull();
    fireEvent.blur(button);
    tabTo(button);
    expect(screen.getByRole('tooltip')).toHaveTextContent('Reload the data now.');
    fireEvent.blur(button);
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('describes the control by the tooltip while shown, keeping the aria-label as the name', () => {
    render(<IconButton />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    tabTo(button);
    const tip = screen.getByRole('tooltip');
    expect(button).toHaveAttribute('aria-describedby', tip.id);
    expect(button).toHaveAccessibleName('Refresh');
    expect(button).toHaveAccessibleDescription('Reload the data now.');
  });

  it('does not describe the control when the tip repeats its name', () => {
    render(<IconButton label="Copy to clipboard" tip="Copy to clipboard" />);
    const button = screen.getByRole('button', { name: 'Copy to clipboard' });
    tabTo(button);
    expect(screen.getByRole('tooltip')).toBeInTheDocument();
    expect(button).not.toHaveAttribute('aria-describedby');
  });

  it('hides on Escape and lets Escape through to the surrounding handlers', () => {
    const onKeyDown = vi.fn();
    render(
      <div onKeyDown={onKeyDown}>
        <IconButton />
      </div>
    );
    const button = screen.getByRole('button', { name: 'Refresh' });
    tabTo(button);
    fireEvent.keyDown(button, { key: 'Escape' });
    expect(screen.queryByRole('tooltip')).toBeNull();
    expect(onKeyDown).toHaveBeenCalled();
  });

  it('shows one tooltip at a time', () => {
    render(
      <>
        <IconButton label="One" tip="First tip" />
        <IconButton label="Two" tip="Second tip" />
      </>
    );
    tabTo(screen.getByRole('button', { name: 'One' }));
    hover(screen.getByRole('button', { name: 'Two' }));
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS));
    const tips = screen.getAllByRole('tooltip');
    expect(tips).toHaveLength(1);
    expect(tips[0]).toHaveTextContent('Second tip');
  });

  it('hides when a menu button is clicked open, and stays hidden while its menu is open', () => {
    function Menu() {
      return (
        <Tooltip tip="Share this chart.">
          <button type="button" aria-label="Share" aria-haspopup="menu" aria-expanded="false" onClick={(e) => e.currentTarget.setAttribute('aria-expanded', 'true')}>
            <svg />
          </button>
        </Tooltip>
      );
    }
    render(<Menu />);
    const button = screen.getByRole('button', { name: 'Share' });
    hover(button);
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS));
    expect(screen.getByRole('tooltip')).toBeInTheDocument();
    fireEvent.click(button);
    expect(screen.queryByRole('tooltip')).toBeNull();
    tabTo(button);
    expect(screen.queryByRole('tooltip')).toBeNull();
  });

  it('keeps the child handlers', () => {
    const onClick = vi.fn();
    const onFocus = vi.fn();
    render(<IconButton onClick={onClick} onFocus={onFocus} />);
    const button = screen.getByRole('button', { name: 'Refresh' });
    tabTo(button);
    fireEvent.click(button);
    expect(onFocus).toHaveBeenCalledTimes(1);
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it('renders in a portal on <body>, positioned from the control and clamped inside the viewport', () => {
    const { container } = render(
      <div style={{ overflow: 'hidden' }}>
        <IconButton />
      </div>
    );
    const button = screen.getByRole('button', { name: 'Refresh' });
    // A button hugging the top-right corner: no room above, and centering would push the tooltip off the right.
    button.getBoundingClientRect = () => rect(1000, 2, 24, 24);
    const original = HTMLElement.prototype.getBoundingClientRect;
    HTMLElement.prototype.getBoundingClientRect = function getRect() {
      return this.getAttribute('role') === 'tooltip' ? rect(0, 0, 200, 30) : original.call(this);
    };
    try {
      Object.defineProperty(document.documentElement, 'clientWidth', { configurable: true, value: 1024 });
      Object.defineProperty(document.documentElement, 'clientHeight', { configurable: true, value: 768 });
      tabTo(button);
      const tip = screen.getByRole('tooltip');
      expect(container.contains(tip)).toBe(false);
      expect(tip.parentElement).toBe(document.body);
      expect(tip.style.left).toBe(`${1024 - 200 - 8}px`);
      expect(tip.style.top).toBe(`${2 + 24 + 6}px`);
      expect(tip).toHaveAttribute('data-side', 'bottom');
    } finally {
      HTMLElement.prototype.getBoundingClientRect = original;
      delete document.documentElement.clientWidth;
      delete document.documentElement.clientHeight;
    }
  });
});

describe('computeTooltipPosition', () => {
  const viewport = { width: 1280, height: 800 };
  const tip = { width: 120, height: 30 };

  it('centers above the control by default', () => {
    expect(computeTooltipPosition(rect(500, 400, 40, 40), tip, viewport)).toEqual({ top: 400 - 6 - 30, left: 520 - 60, side: 'top' });
  });

  it('flips below when there is no room above, and back above when there is no room below', () => {
    expect(computeTooltipPosition(rect(500, 10, 40, 40), tip, viewport).side).toBe('bottom');
    expect(computeTooltipPosition(rect(500, 760, 40, 30), tip, viewport, 'bottom').side).toBe('top');
  });

  it('clamps to the viewport margin on both edges', () => {
    expect(computeTooltipPosition(rect(0, 400, 20, 20), tip, viewport).left).toBe(8);
    expect(computeTooltipPosition(rect(1270, 400, 10, 20), tip, viewport).left).toBe(1280 - 120 - 8);
  });

  it('puts an end tooltip on the right in LTR and on the left in RTL, flipping when there is no room', () => {
    const anchor = rect(10, 300, 40, 40);
    expect(computeTooltipPosition(anchor, tip, viewport, 'end', false)).toMatchObject({ left: 56, side: 'end' });
    const rtlAnchor = rect(1230, 300, 40, 40);
    expect(computeTooltipPosition(rtlAnchor, tip, viewport, 'end', true)).toMatchObject({ left: 1230 - 6 - 120, side: 'end' });
    expect(computeTooltipPosition(anchor, tip, viewport, 'end', true)).toMatchObject({ left: 56, side: 'start' });
  });
});

describe('chart frame icon buttons', () => {
  const table = { columns: [{ key: 'value', label: 'Requests' }], rows: [{ id: 1, value: 5 }] };

  function frame() {
    return render(
      <MemoryRouter>
        <ChartFrame title="Requests" exportName="traffic" table={table}>
          <svg />
        </ChartFrame>
      </MemoryRouter>
    );
  }

  it('gives the data table toggle the styled tooltip in place of the native title', () => {
    frame();
    const toggle = screen.getByRole('button', { name: t('analytics.chart.showTable') });
    expect(toggle).not.toHaveAttribute('title');
    hover(toggle);
    act(() => vi.advanceTimersByTime(SHOW_DELAY_MS));
    expect(screen.getByRole('tooltip')).toHaveTextContent(t('analytics.chart.tableTip'));
    expect(toggle).toHaveAccessibleDescription(t('analytics.chart.tableTip'));
  });

  it('gives the share button the styled tooltip, hidden once its menu opens', () => {
    frame();
    const share = screen.getByRole('button', { name: t('analytics.share.chartLabel', { title: 'Requests' }) });
    expect(share).not.toHaveAttribute('title');
    tabTo(share);
    expect(screen.getByRole('tooltip')).toHaveTextContent(t('analytics.share.chartTip'));
    expect(share).toHaveAccessibleDescription(t('analytics.share.chartTip'));
    fireEvent.click(share);
    expect(screen.queryByRole('tooltip')).toBeNull();
    expect(screen.getAllByRole('menuitem').length).toBeGreaterThan(0);
  });
});
