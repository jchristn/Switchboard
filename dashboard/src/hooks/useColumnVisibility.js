import { useCallback, useMemo, useState } from 'react';

const KEY_PREFIX = 'switchboard_columns_';

// A column is pinned (always shown, not listed as optional) when it says so, when it is the row action
// column, or, when no column of the table says `pinned`, when it is the first column.
export function pinnedKeys(columns) {
  const pinned = new Set(columns.filter((c) => c.pinned || c.isAction).map((c) => c.key));
  if (!columns.some((c) => c.pinned) && columns.length > 0 && !columns[0].isAction) pinned.add(columns[0].key);
  return pinned;
}

// Storage can be unavailable or throw (private windows, blocked site data), so every access is guarded and
// the table falls back to the columns' defaults.
function readChoices(tableKey) {
  if (!tableKey) return {};
  try {
    const raw = localStorage.getItem(KEY_PREFIX + tableKey);
    const parsed = raw ? JSON.parse(raw) : null;
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
      const out = {};
      for (const [k, v] of Object.entries(parsed)) if (typeof v === 'boolean') out[k] = v;
      return out;
    }
  } catch {
    // ignore and use the defaults
  }
  return {};
}

function writeChoices(tableKey, choices) {
  if (!tableKey) return;
  try {
    if (Object.keys(choices).length === 0) localStorage.removeItem(KEY_PREFIX + tableKey);
    else localStorage.setItem(KEY_PREFIX + tableKey, JSON.stringify(choices));
  } catch {
    // ignore; the choice still applies for this visit
  }
}

/**
 * Which columns of one table are shown, remembered per table (`tableKey`) across visits and reloads.
 * A column is shown by default unless it sets `defaultHidden: true`. Pinned columns (see pinnedKeys) are
 * always shown. At least one optional column stays visible when the table has no pinned data column.
 *
 * Returns { visibleColumns, options, isVisible, setVisible, reset, pinned }. `options` lists the columns the
 * user may choose from, each { key, label, pinned, visible }.
 */
export function useColumnVisibility(tableKey, columns) {
  const [choices, setChoices] = useState(() => readChoices(tableKey));
  const pinned = useMemo(() => pinnedKeys(columns), [columns]);

  const isVisible = useCallback(
    (col) => {
      if (pinned.has(col.key)) return true;
      if (Object.prototype.hasOwnProperty.call(choices, col.key)) return choices[col.key];
      return !col.defaultHidden;
    },
    [choices, pinned]
  );

  const setVisible = useCallback(
    (key, visible) => {
      setChoices((prev) => {
        const col = columns.find((c) => c.key === key);
        const next = { ...prev };
        if (col && visible === !col.defaultHidden) delete next[key];
        else next[key] = visible;
        writeChoices(tableKey, next);
        return next;
      });
    },
    [columns, tableKey]
  );

  const reset = useCallback(() => {
    setChoices({});
    writeChoices(tableKey, {});
  }, [tableKey]);

  const visibleColumns = useMemo(() => columns.filter(isVisible), [columns, isVisible]);

  const options = useMemo(() => {
    const selectable = columns.filter((c) => !c.isAction && c.label !== '' && c.label != null);
    const visibleData = selectable.filter(isVisible);
    const hasPinnedData = selectable.some((c) => pinned.has(c.key));
    return selectable.map((c) => {
      const visible = isVisible(c);
      return {
        key: c.key,
        label: c.label,
        pinned: pinned.has(c.key),
        visible,
        // Keep one data column on screen.
        locked: !pinned.has(c.key) && visible && !hasPinnedData && visibleData.length <= 1,
      };
    });
  }, [columns, isVisible, pinned]);

  return { visibleColumns, options, isVisible, setVisible, reset, pinned };
}

export default useColumnVisibility;
