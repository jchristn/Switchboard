import { describe, it, expect } from 'vitest';
import { render, fireEvent, screen } from '@testing-library/react';
import DataTable from './DataTable';
import TablePagination from './TablePagination';
import ActivityChart, { describeBucket, generateBuckets, TIME_RANGES } from './ActivityChart';
import { HealthHistogram, HealthDetailModal } from './HealthHistogram';
import Modal from './Modal';
import ConfirmModal from './ConfirmModal';
import CopyButton from './CopyButton';
import ActionMenu from './ActionMenu';
import EmptyState from './EmptyState';
import { StatusBadge, HealthBadge } from './Badge';
import { tipOf } from '../../test/tooltip';

const NOW = Date.UTC(2026, 8, 29, 14, 52, 37, 123);

describe('DataTable tooltips', () => {
  const columns = [
    { key: 'name', label: 'Name', tooltip: 'The display name.', sortable: true, filterable: true },
    { key: 'n', label: 'Count' },
  ];
  const rows = [{ name: 'b', n: 2 }, { name: 'a', n: 1 }];

  it('sort buttons explain the next sort step and keep the column tooltip', () => {
    render(<DataTable columns={columns} rows={rows} rowKey={(r) => r.name} />);
    const btn = screen.getByRole('button', { name: /Name/ });
    expect(btn.title).toContain('The display name.');
    expect(btn.title).toMatch(/ascending/i);
    fireEvent.click(btn);
    expect(btn.title).toMatch(/descending/i);
    fireEvent.click(btn);
    expect(btn.title).toMatch(/clear sorting/i);
  });

  it('filter inputs name their column', () => {
    render(<DataTable columns={columns} rows={rows} rowKey={(r) => r.name} />);
    const input = screen.getByRole('textbox');
    expect(input.title).toMatch(/Name contains/);
  });

  it('the empty state has a tooltip', () => {
    const { container } = render(<DataTable columns={columns} rows={[]} />);
    expect(container.querySelector('.sb-empty').getAttribute('title')).toBeTruthy();
  });
});

describe('TablePagination tooltips', () => {
  it('every control has a descriptive title', () => {
    const { container } = render(<TablePagination total={120} pageNumber={2} pageSize={25} onRefresh={() => {}} />);
    container.querySelectorAll('button, select, input').forEach((el) => {
      expect(tipOf(el)).toBeTruthy();
    });
    expect(tipOf(screen.getByLabelText('Next page'))).toMatch(/page 2 of 5/);
  });
});

describe('ActivityChart', () => {
  it('plots at twice the original height (360 of a 400-unit viewBox)', () => {
    const { container } = render(<ActivityChart data={[]} rangeId="hour" nowMs={NOW} />);
    expect(container.querySelector('svg.sb-chart__svg').getAttribute('viewBox')).toBe('0 0 1000 400');
  });

  it('has tooltips on the title, range options, legend, and axes', () => {
    const { container } = render(
      <ActivityChart data={[]} rangeId="hour" nowMs={NOW} onRefresh={() => {}} onToggleAutoRefresh={() => {}} />
    );
    expect(container.querySelector('.sb-chart__title').title).toBeTruthy();
    container.querySelectorAll('.sb-segmented__option').forEach((el) => expect(el.title).toBeTruthy());
    container.querySelectorAll('.sb-chart__legend-item').forEach((el) => expect(el.title).toBeTruthy());
    expect(tipOf(container.querySelector('.sb-chart__refresh'))).toBeTruthy();
    expect(container.querySelector('.sb-chart__toggle').title).toBeTruthy();
    expect(container.querySelector('[data-testid="chart-y-axis"] title').textContent).toBeTruthy();
    expect(container.querySelector('.sb-chart__axis-text title')).toBeTruthy();
  });

  it('shows a bucket tooltip with range, counts, and rates on hover', () => {
    const skeleton = generateBuckets('hour', NOW);
    const target = skeleton[skeleton.length - 2];
    const data = [{ bucketStartUtc: target.bucketStartUtc, total: 10, success: 7, failure: 3 }];
    const { container } = render(<ActivityChart data={data} rangeId="hour" nowMs={NOW} onBucketClick={() => {}} />);
    const groups = container.querySelectorAll('[data-testid="chart-bucket"]');
    fireEvent.mouseEnter(groups[groups.length - 2], { clientX: 10, clientY: 10 });
    const tip = document.querySelector('.sb-chart__tooltip');
    expect(tip).toBeTruthy();
    expect(tip.textContent).toContain('70%');
    expect(tip.textContent).toContain('30%');
    expect(tip.textContent).toMatch(/Request History/);
  });

  it('describeBucket computes the bucket range and rates', () => {
    const [b] = generateBuckets('day', NOW);
    const info = describeBucket({ ...b, total: 4, success: 3, failure: 1 }, 'day', NOW);
    expect(info.endMs - info.startMs).toBe(TIME_RANGES.day.bucketMs);
    expect(info.successRate).toBe(75);
    expect(info.failureRate).toBe(25);
    expect(info.inProgress).toBe(false);
    expect(describeBucket({ ...b, total: 0 }, 'day', NOW).successRate).toBeNull();
  });
});

describe('HealthHistogram', () => {
  it('titles every slot with its result and time, and summarizes the strip', () => {
    const history = [
      { timestampUtc: '2026-09-29T14:00:00Z', success: true },
      { timestampUtc: '2026-09-29T14:01:00Z', success: false },
    ];
    const { container } = render(<HealthHistogram history={history} slots={4} />);
    const slots = container.querySelectorAll('[data-testid="hh-slot"]');
    expect(slots).toHaveLength(4);
    expect(slots[0].title).toMatch(/No health check/);
    expect(slots[2].title).toMatch(/passed/);
    expect(slots[3].title).toMatch(/failed/);
    expect(container.querySelector('.sb-hh').title).toMatch(/1 passed, 1 failed/);
  });
});

describe('HealthDetailModal instances', () => {
  it('lists the DNS instances of an expanded origin with health, HealthFrom partner, and drain state', () => {
    const health = {
      identifier: 'resp',
      isHealthy: true,
      history: [],
      instances: [
        { identifier: 'resp@10.0.0.1', isHealthy: true, healthFrom: 'web@10.0.0.1', draining: false },
        { identifier: 'resp@10.0.0.2', isHealthy: false, healthFrom: null, draining: true },
      ],
    };
    render(<HealthDetailModal open onClose={() => {}} health={health} />);
    const rows = screen.getAllByTestId('health-instance');
    expect(rows).toHaveLength(2);
    expect(screen.getByText('Instances (2)').title).toMatch(/ExpandAddresses/);
    expect(rows[0].textContent).toContain('resp@10.0.0.1');
    expect(rows[0].textContent).toContain('health from web@10.0.0.1');
    expect(rows[0].textContent).toContain('Healthy');
    expect(rows[1].textContent).toContain('Unhealthy');
    expect(rows[1].textContent).toContain('Draining');
  });

  it('counts every instance from instanceCount when the server lists only the first 100', () => {
    const instances = Array.from({ length: 100 }, (_, n) => ({ identifier: `big@10.0.0.${n}`, isHealthy: true, draining: false }));
    render(<HealthDetailModal open onClose={() => {}} health={{ identifier: 'big', history: [], instances, instanceCount: 130 }} />);
    expect(screen.getByText('Instances (130)')).toBeTruthy();
    expect(screen.getAllByTestId('health-instance')).toHaveLength(100);
    expect(screen.getByTestId('health-instances-more').textContent).toContain('30 more not shown');
  });

  it('shows an expanded origin as a summary of its instances, with healthy instances in place of the check counters', () => {
    const health = {
      identifier: 'pool',
      isHealthy: true,
      history: [],
      healthyInstanceCount: 1,
      instanceCount: 2,
      instances: [
        { identifier: 'pool@10.0.0.1', isHealthy: true, draining: false },
        { identifier: 'pool@10.0.0.2', isHealthy: false, draining: false },
      ],
    };
    const { unmount } = render(<HealthDetailModal open onClose={() => {}} health={health} />);
    expect(screen.getByTestId('health-healthy-instances').textContent).toContain('1 of 2');
    expect(screen.getByTestId('health-healthy-instances').title).toMatch(/still in DNS/);
    expect(screen.getByTestId('health-expanded-summary').textContent).toMatch(/summarize its instances/);
    expect(screen.queryByText('Consecutive OK')).toBeNull();
    expect(screen.queryByText('Consecutive Fail')).toBeNull();
    unmount();

    render(<HealthDetailModal open onClose={() => {}} health={{ identifier: 'plain', history: [], consecutiveSuccesses: 4, consecutiveFailures: 0 }} />);
    expect(screen.getByText('Consecutive OK')).toBeTruthy();
    expect(screen.queryByTestId('health-healthy-instances')).toBeNull();
    expect(screen.queryByTestId('health-expanded-summary')).toBeNull();
  });

  it('says so when no address has resolved yet, and shows nothing for an origin that is not expanded', () => {
    const { unmount } = render(<HealthDetailModal open onClose={() => {}} health={{ identifier: 'x', history: [], instances: [] }} />);
    expect(screen.getByText('No addresses resolved yet.')).toBeTruthy();
    unmount();
    render(<HealthDetailModal open onClose={() => {}} health={{ identifier: 'y', history: [] }} />);
    expect(screen.queryByTestId('health-instance')).toBeNull();
    expect(screen.queryByText(/^Instances/)).toBeNull();
  });
});

describe('misc control tooltips', () => {
  it('modal close, confirm buttons, copy, action menu, badges', () => {
    render(
      <ConfirmModal open title="Delete?" message="m" onCancel={() => {}} onConfirm={() => {}} />
    );
    expect(tipOf(screen.getByLabelText('Close'))).toMatch(/Escape/);
    expect(screen.getByText('Confirm').closest('button').title).toMatch(/cannot be undone/);
    expect(screen.getByText('Cancel').closest('button').title).toBeTruthy();

    const { container } = render(
      <div>
        <CopyButton value="abc" />
        <ActionMenu items={[{ key: 'x', label: 'X', onClick: () => {} }]} />
        <EmptyState message="none" />
        <StatusBadge status={503} />
        <HealthBadge healthy />
        <Modal open={false} />
      </div>
    );
    expect(tipOf(container.querySelector('.sb-copy-btn'))).toMatch(/clipboard/);
    expect(tipOf(container.querySelector('.sb-action-menu__trigger'))).toMatch(/actions/i);
    expect(container.querySelector('.sb-empty').title).toBeTruthy();
    expect(container.querySelector('.sb-badge--danger').title).toMatch(/server error/);
    expect(container.querySelector('.sb-badge--success').title).toMatch(/health checks/);
  });
});
