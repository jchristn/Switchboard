// A share menu (AN-38): an icon button (aria-haspopup="menu") that opens a role="menu" with its items, such as
// "Copy link to this view", "Copy link to this exact window", and a chart's "Copy CSV" and "Copy PNG". Focus moves to the
// first item on open; Up/Down/Home/End move between items; Escape closes and returns focus to the button; Tab or
// a click outside closes. The menu is fixed-positioned from the button so a card's overflow never clips it.
// Modeled on PepperX `components/analytics/ShareMenu.jsx`.

import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Share } from '../ui/Icons';
import Tooltip from '../ui/Tooltip';

const MENU_WIDTH = 240;

export default function ShareMenu({ items, label = null, tip = null, buttonClassName = 'sb-an-icon-btn' }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState({ top: 0, left: 0 });
  const buttonRef = useRef(null);
  const menuRef = useRef(null);
  const menuId = useId();
  const visible = (items || []).filter(Boolean);
  const name = label || t('analytics.share.label');

  const focusItem = (index) => {
    const elements = menuRef.current ? [...menuRef.current.querySelectorAll('[role="menuitem"]')] : [];
    if (!elements.length) return;
    elements[(index + elements.length) % elements.length].focus({ preventScroll: true });
  };

  useLayoutEffect(() => {
    if (!open || !buttonRef.current) return;
    const rect = buttonRef.current.getBoundingClientRect();
    const height = 44 * visible.length + 12;
    const left = Math.max(8, Math.min(rect.right - MENU_WIDTH, window.innerWidth - MENU_WIDTH - 8));
    const top = window.innerHeight - rect.bottom < height + 8 ? Math.max(8, rect.top - height - 4) : rect.bottom + 4;
    setPosition({ top, left });
  }, [open, visible.length]);

  useEffect(() => {
    if (!open) return undefined;
    focusItem(0);
    const close = () => setOpen(false);
    const onPointerDown = (event) => {
      if (buttonRef.current?.contains(event.target) || menuRef.current?.contains(event.target)) return;
      setOpen(false);
    };
    window.addEventListener('mousedown', onPointerDown);
    window.addEventListener('touchstart', onPointerDown);
    window.addEventListener('scroll', close, true);
    window.addEventListener('resize', close);
    return () => {
      window.removeEventListener('mousedown', onPointerDown);
      window.removeEventListener('touchstart', onPointerDown);
      window.removeEventListener('scroll', close, true);
      window.removeEventListener('resize', close);
    };
  }, [open]);

  if (!visible.length) return null;

  const close = (refocus = true) => {
    setOpen(false);
    if (refocus) buttonRef.current?.focus();
  };

  const onMenuKeyDown = (event) => {
    const elements = [...menuRef.current.querySelectorAll('[role="menuitem"]')];
    const index = elements.indexOf(document.activeElement);
    if (event.key === 'ArrowDown') focusItem(index + 1);
    else if (event.key === 'ArrowUp') focusItem(index - 1);
    else if (event.key === 'Home') focusItem(0);
    else if (event.key === 'End') focusItem(elements.length - 1);
    else if (event.key === 'Escape') close(true);
    else if (event.key === 'Tab') {
      setOpen(false);
      return;
    } else return;
    event.preventDefault();
    event.stopPropagation();
  };

  return (
    <div className="sb-an-share">
      <Tooltip tip={tip || name}>
        <button
          ref={buttonRef}
          type="button"
          className={buttonClassName}
          aria-label={name}
          aria-haspopup="menu"
          aria-expanded={open}
          aria-controls={open ? menuId : undefined}
          onClick={() => setOpen((value) => !value)}
          onKeyDown={(event) => {
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
              event.preventDefault();
              setOpen(true);
            }
          }}
        >
          <Share size={16} />
        </button>
      </Tooltip>
      {open ? (
        <div
          ref={menuRef}
          id={menuId}
          className="sb-action-menu"
          role="menu"
          aria-label={name}
          onKeyDown={onMenuKeyDown}
          style={{ position: 'fixed', top: position.top, left: position.left, width: MENU_WIDTH }}
        >
          {visible.map((item) => (
            <button
              key={item.key}
              type="button"
              role="menuitem"
              tabIndex={-1}
              className="sb-action-menu__item"
              title={item.title}
              onClick={() => {
                close(true);
                item.onSelect();
              }}
            >
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
