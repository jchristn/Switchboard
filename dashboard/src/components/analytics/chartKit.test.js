import { describe, expect, it } from 'vitest';
import { allIntegers, niceTicks } from './chartKit';

describe('niceTicks', () => {
  it('keeps fractional steps for continuous values', () => {
    expect(niceTicks(1)).toEqual({ ceiling: 1, ticks: [0, 0.25, 0.5, 0.75, 1] });
    expect(niceTicks(0.8).ceiling).toBeCloseTo(0.8);
  });

  it('uses whole-number steps for counts, so a peak of 1 does not repeat rounded labels', () => {
    expect(niceTicks(1, 4, { integer: true })).toEqual({ ceiling: 1, ticks: [0, 1] });
    expect(niceTicks(3, 4, { integer: true })).toEqual({ ceiling: 3, ticks: [0, 1, 2, 3] });
    expect(niceTicks(10, 4, { integer: true })).toEqual({ ceiling: 10, ticks: [0, 5, 10] });
    expect(niceTicks(0, 4, { integer: true })).toEqual({ ceiling: 1, ticks: [0, 1] });
    const big = niceTicks(1234, 4, { integer: true });
    expect(big.ticks.every(Number.isInteger)).toBe(true);
    expect(new Set(big.ticks).size).toBe(big.ticks.length);
  });

  it('treats a series as a count when every reading is whole, ignoring gaps', () => {
    expect(allIntegers([0, 1, null, 3])).toBe(true);
    expect(allIntegers([0.5, 1])).toBe(false);
    expect(allIntegers([])).toBe(true);
  });
});
