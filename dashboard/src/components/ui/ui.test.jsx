import { describe, it, expect } from 'vitest';
import { render } from '@testing-library/react';
import { StatusBadge, MethodBadge } from './Badge';
import { entityActions } from './entityActions';

const t = (k) => k;

describe('StatusBadge', () => {
  it('colors numeric HTTP status by class', () => {
    expect(render(<StatusBadge status={200} />).container.querySelector('.sb-badge--success')).toBeTruthy();
    expect(render(<StatusBadge status={404} />).container.querySelector('.sb-badge--warning')).toBeTruthy();
    expect(render(<StatusBadge status={500} />).container.querySelector('.sb-badge--danger')).toBeTruthy();
  });

  it('colors known status strings', () => {
    expect(render(<StatusBadge status="healthy" />).container.querySelector('.sb-badge--success')).toBeTruthy();
    expect(render(<StatusBadge status="failed" />).container.querySelector('.sb-badge--danger')).toBeTruthy();
  });
});

describe('MethodBadge', () => {
  it('renders the method and a tone', () => {
    const { container, getByText } = render(<MethodBadge method="get" />);
    expect(getByText('GET')).toBeTruthy();
    expect(container.querySelector('.sb-badge--method-get')).toBeTruthy();
  });

  it('gives every method its own class and a tooltip explaining it', () => {
    for (const m of ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS']) {
      const { container } = render(<MethodBadge method={m} />);
      const el = container.querySelector(`.sb-badge--method-${m.toLowerCase()}`);
      expect(el).toBeTruthy();
      expect(el.getAttribute('title')).toMatch(new RegExp(`^${m}:`));
    }
  });

  it('falls back to neutral for unknown methods, and honors a caller title', () => {
    const { container } = render(<MethodBadge method="PROPFIND" />);
    expect(container.querySelector('.sb-badge--neutral').getAttribute('title')).toContain('PROPFIND');
    const r = render(<MethodBadge method="GET" title="custom" />);
    expect(r.container.querySelector('.sb-badge').getAttribute('title')).toBe('custom');
  });
});

describe('entityActions', () => {
  it('includes only actions whose handler is provided, in order', () => {
    const items = entityActions(t, { onView: () => {}, onViewJson: () => {}, onDelete: () => {} });
    const keys = items.filter((i) => !i.divider).map((i) => i.key);
    expect(keys).toEqual(['view', 'viewJson', 'delete']);
    expect(items.find((i) => i.key === 'edit')).toBeUndefined();
    expect(items.find((i) => i.key === 'delete').danger).toBe(true);
    expect(items.find((i) => i.key === 'delete').tooltip).toBe('actions.deleteTip');
  });

  it('supports extra actions and edit gating', () => {
    const items = entityActions(t, {
      onEdit: () => {},
      onDelete: () => {},
      canDelete: false,
      extra: [{ key: 'regen', label: 'Regenerate', onClick: () => {} }],
    });
    expect(items.find((i) => i.key === 'regen')).toBeTruthy();
    expect(items.find((i) => i.key === 'delete').hidden).toBe(true);
  });

  it('puts Duplicate after Edit and before Delete, gated like Edit', () => {
    const items = entityActions(t, {
      onView: () => {},
      onViewJson: () => {},
      onEdit: () => {},
      onDuplicate: () => {},
      onDelete: () => {},
    });
    expect(items.filter((i) => !i.divider).map((i) => i.key)).toEqual(['view', 'viewJson', 'edit', 'duplicate', 'delete']);
    expect(items.find((i) => i.key === 'duplicate').tooltip).toBe('actions.duplicateTip');
    const readOnly = entityActions(t, { onEdit: () => {}, onDuplicate: () => {}, canEdit: false });
    expect(readOnly.find((i) => i.key === 'duplicate').hidden).toBe(true);
  });
});
