import { Children, cloneElement, isValidElement, useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import PropTypes from 'prop-types';
import './Tooltip.css';

// A styled tooltip for icon-only controls, replacing the native `title`, which appears only after about a second of
// perfectly still hover, never on keyboard focus, and cannot be themed.
//
// - Shows SHOW_DELAY_MS after the pointer enters (mouse and pen; touch never shows one), and at once on keyboard
//   focus, meaning focus moved by Tab or Shift+Tab. Focus a script moves (a dialog focusing its close button, a
//   menu handing focus back to its button) shows none, so opening a dialog never pops a tooltip.
// - Hides when the pointer leaves (after a short grace period, so the pointer can move onto the tooltip itself),
//   on blur, on Escape (which still reaches the dialog or menu around it), on scroll or resize, and when the
//   control is clicked to open a menu or toggle (aria-haspopup or aria-expanded); a menu button whose menu is open
//   shows none.
// - Rendered in a portal on <body> with position:fixed, so an overflow-hidden card never clips it and nothing
//   shifts; placed above the control by default, flipped below when there is no room, and clamped inside the
//   viewport. The 'end' placement puts it on the inline-end side (right in LTR, left in RTL).
// - Only one tooltip is visible at a time.
// - The control keeps its aria-label as its name; while the tooltip is shown the control's aria-describedby points
//   at it, unless the tip text is the same as the name (no double announcement). The child's own `title` is
//   removed so the native tooltip never shows as well.
//
// Usage: <Tooltip tip={t('x.tip')}><button aria-label={t('x.label')}><Icon /></button></Tooltip>
// or, when the trigger is built by hand, `const { triggerProps, tooltip } = useTooltip(tip)`.

export const SHOW_DELAY_MS = 300;
export const HIDE_DELAY_MS = 100;
const VIEWPORT_MARGIN = 8;
const GAP = 6;

let hideActive = null;
let keyboardModality = false;
let modalityTracked = false;

function trackModality() {
  if (modalityTracked || typeof document === 'undefined') return;
  modalityTracked = true;
  document.addEventListener(
    'keydown',
    (event) => {
      keyboardModality = event.key === 'Tab';
    },
    true
  );
  const pointer = () => {
    keyboardModality = false;
  };
  document.addEventListener('pointerdown', pointer, true);
  document.addEventListener('mousedown', pointer, true);
  document.addEventListener('touchstart', pointer, true);
}

function clamp(value, min, max) {
  return Math.min(Math.max(value, min), Math.max(min, max));
}

/**
 * Where to put a tooltip of `tip` size ({ width, height }) next to an `anchor` rect ({ top, left, bottom, right,
 * width, height }) inside a `viewport` ({ width, height }). Returns { top, left, side }, side being the side used
 * after flipping. `rtl` mirrors the 'end' placement.
 */
export function computeTooltipPosition(anchor, tip, viewport, placement = 'top', rtl = false) {
  const maxLeft = viewport.width - tip.width - VIEWPORT_MARGIN;
  const maxTop = viewport.height - tip.height - VIEWPORT_MARGIN;

  if (placement === 'end') {
    const after = rtl ? anchor.left - GAP - tip.width : anchor.right + GAP;
    const before = rtl ? anchor.right + GAP : anchor.left - GAP - tip.width;
    const fits = (left) => left >= VIEWPORT_MARGIN && left <= maxLeft;
    const side = fits(after) || !fits(before) ? 'end' : 'start';
    return {
      top: clamp(anchor.top + anchor.height / 2 - tip.height / 2, VIEWPORT_MARGIN, maxTop),
      left: clamp(side === 'end' ? after : before, VIEWPORT_MARGIN, maxLeft),
      side,
    };
  }

  const above = anchor.top - GAP - tip.height;
  const below = anchor.bottom + GAP;
  let side = placement === 'bottom' ? 'bottom' : 'top';
  if (side === 'top' && above < VIEWPORT_MARGIN && below <= maxTop) side = 'bottom';
  else if (side === 'bottom' && below > maxTop && above >= VIEWPORT_MARGIN) side = 'top';
  return {
    top: clamp(side === 'top' ? above : below, VIEWPORT_MARGIN, maxTop),
    left: clamp(anchor.left + anchor.width / 2 - tip.width / 2, VIEWPORT_MARGIN, maxLeft),
    side,
  };
}

function sameText(a, b) {
  return typeof a === 'string' && typeof b === 'string' && a.trim().toLowerCase() === b.trim().toLowerCase();
}

/**
 * The tooltip behavior for one trigger. Spread `triggerProps` on the control and render `tooltip` next to it (it is a
 * portal, so it adds nothing to the layout). `label` is the control's accessible name, used to skip
 * aria-describedby when the tip says the same thing.
 */
export function useTooltip(tip, { placement = 'top', label = null } = {}) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState(null);
  const anchorRef = useRef(null);
  const tipRef = useRef(null);
  const showTimer = useRef(null);
  const hideTimer = useRef(null);
  const hideRef = useRef(null);

  useEffect(() => {
    trackModality();
  }, []);

  const clearTimers = () => {
    clearTimeout(showTimer.current);
    clearTimeout(hideTimer.current);
    showTimer.current = null;
    hideTimer.current = null;
  };

  const hide = useCallback(() => {
    clearTimeout(showTimer.current);
    clearTimeout(hideTimer.current);
    setOpen(false);
    setPosition(null);
    if (hideActive === hideRef.current) hideActive = null;
  }, []);
  hideRef.current = hide;

  const show = (element) => {
    clearTimers();
    if (!element || !tip) return;
    if (element.getAttribute('aria-expanded') === 'true' && element.hasAttribute('aria-haspopup')) return;
    anchorRef.current = element;
    if (hideActive && hideActive !== hide) hideActive();
    hideActive = hide;
    setOpen(true);
  };

  useLayoutEffect(() => {
    if (!open || !anchorRef.current || !tipRef.current) return;
    const anchor = anchorRef.current.getBoundingClientRect();
    const box = tipRef.current.getBoundingClientRect();
    const viewport = {
      width: document.documentElement.clientWidth || window.innerWidth,
      height: document.documentElement.clientHeight || window.innerHeight,
    };
    const rtl = getComputedStyle(anchorRef.current).direction === 'rtl';
    setPosition(computeTooltipPosition(anchor, { width: box.width, height: box.height }, viewport, placement, rtl));
  }, [open, tip, placement]);

  useEffect(() => {
    if (!open) return undefined;
    const onKey = (event) => {
      if (event.key === 'Escape') hide();
    };
    document.addEventListener('keydown', onKey);
    window.addEventListener('scroll', hide, true);
    window.addEventListener('resize', hide);
    return () => {
      document.removeEventListener('keydown', onKey);
      window.removeEventListener('scroll', hide, true);
      window.removeEventListener('resize', hide);
    };
  }, [open, hide]);

  useEffect(
    () => () => {
      clearTimeout(showTimer.current);
      clearTimeout(hideTimer.current);
      if (hideActive === hideRef.current) hideActive = null;
    },
    []
  );

  useEffect(() => {
    if (!tip && open) hide();
  }, [tip, open, hide]);

  const scheduleHide = () => {
    clearTimeout(showTimer.current);
    clearTimeout(hideTimer.current);
    hideTimer.current = setTimeout(hide, HIDE_DELAY_MS);
  };

  const triggerProps = {
    onPointerEnter: (event) => {
      if (event.pointerType === 'touch') return;
      clearTimeout(hideTimer.current);
      if (open) return;
      const element = event.currentTarget;
      clearTimeout(showTimer.current);
      showTimer.current = setTimeout(() => show(element), SHOW_DELAY_MS);
    },
    onPointerLeave: () => {
      if (open) scheduleHide();
      else clearTimers();
    },
    onFocus: (event) => {
      if (keyboardModality) show(event.currentTarget);
    },
    onBlur: hide,
    onPointerDown: () => {
      clearTimeout(showTimer.current);
    },
    onClick: (event) => {
      const element = event.currentTarget;
      if (element.hasAttribute('aria-haspopup') || element.hasAttribute('aria-expanded')) hide();
    },
  };
  if (open && tip && !sameText(tip, label)) triggerProps['aria-describedby'] = id;

  const tooltip =
    open && tip && typeof document !== 'undefined'
      ? createPortal(
          <div
            ref={tipRef}
            id={id}
            role="tooltip"
            className="sb-tooltip"
            data-side={position?.side ?? placement}
            data-testid="sb-tooltip"
            style={position ? { top: position.top, left: position.left } : { top: 0, left: 0, visibility: 'hidden' }}
            onPointerEnter={() => clearTimeout(hideTimer.current)}
            onPointerLeave={scheduleHide}
          >
            {tip}
          </div>,
          document.body
        )
      : null;

  return { open, triggerProps, tooltip, hide };
}

const COMPOSED = ['onPointerEnter', 'onPointerLeave', 'onFocus', 'onBlur', 'onPointerDown', 'onClick'];

/**
 * Wraps one control (a button, link, or a component that forwards its props to one) and gives it the styled tooltip
 * `tip`. With no `tip` the child renders unchanged. The child's own handlers still run; its `title` is dropped.
 */
export default function Tooltip({ tip = null, placement = 'top', children }) {
  const child = Children.only(children);
  const label = isValidElement(child) ? child.props['aria-label'] : null;
  const { triggerProps, tooltip } = useTooltip(tip, { placement, label });
  if (!tip || !isValidElement(child)) return child;

  const props = { title: undefined };
  COMPOSED.forEach((key) => {
    const own = child.props[key];
    const ours = triggerProps[key];
    props[key] = (event) => {
      own?.(event);
      ours(event);
    };
  });
  if (triggerProps['aria-describedby']) {
    props['aria-describedby'] = [child.props['aria-describedby'], triggerProps['aria-describedby']].filter(Boolean).join(' ');
  }
  return (
    <>
      {cloneElement(child, props)}
      {tooltip}
    </>
  );
}

Tooltip.propTypes = {
  tip: PropTypes.node,
  placement: PropTypes.oneOf(['top', 'bottom', 'end']),
  children: PropTypes.element.isRequired,
};
