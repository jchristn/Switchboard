// The Analytics view selector: a native, labelled <select> with the views in <optgroup>s, as PepperX's
// `AnalyticsViewSelect`. A native select gets keyboard, screen reader, and touch behavior from the platform;
// changing it navigates to `/dashboard/analytics/<view>` and keeps the query string, so the view stays in the
// route and back and forward work. The select is named by aria-labelledby so its accessible name is the label
// alone. The selection is held in local state, set synchronously on change: until navigation lands React would
// put the old view back, and native type-ahead would fire change on every keystroke.

import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ANALYTICS_VIEW_GROUPS } from '../../utils/analytics';

/** @param {string[]} available The view keys that have a panel (pending history tabs are left out). */
export default function AnalyticsViewSelect({ value, onChange, available }) {
  const { t } = useTranslation();
  const [selected, setSelected] = useState(value);
  const [shown, setShown] = useState(value);
  if (value !== shown) {
    setShown(value);
    setSelected(value);
  }
  const choose = (next) => {
    if (next === selected) return;
    setSelected(next);
    onChange(next);
  };
  return (
    <label className="sb-an-field sb-an-view-select" htmlFor="analytics-view" title={t('analytics.viewSelect.tip')}>
      <span className="sb-an-field__label" id="analytics-view-label">
        {t('analytics.viewSelect.label')}
      </span>
      <select
        id="analytics-view"
        className="sb-input"
        aria-labelledby="analytics-view-label"
        value={selected}
        onChange={(event) => choose(event.target.value)}
      >
        {ANALYTICS_VIEW_GROUPS.map((group) => {
          const views = group.views.filter((view) => available.includes(view));
          if (!views.length) return null;
          return (
            <optgroup key={group.key} label={t(`analytics.viewGroups.${group.key}`)}>
              {views.map((view) => (
                <option key={view} value={view}>
                  {t(`analytics.views.${view}.title`)}
                </option>
              ))}
            </optgroup>
          );
        })}
      </select>
    </label>
  );
}
