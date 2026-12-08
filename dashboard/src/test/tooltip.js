import { fireEvent } from '@testing-library/react';

// The hover text of a control: its native `title`, or, for an icon-only control wrapped in the styled <Tooltip>
// (which drops the title), the tooltip's text, read by giving the control keyboard focus (a Tab, then focus) and
// blurring it again.
export function tipOf(element) {
  const title = (element.getAttribute('title') || '').trim();
  if (title) return title;
  fireEvent.keyDown(document.body, { key: 'Tab' });
  fireEvent.focus(element);
  const tip = document.querySelector('[role="tooltip"]');
  const text = tip ? tip.textContent : '';
  fireEvent.blur(element);
  return text;
}
