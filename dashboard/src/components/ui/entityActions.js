import { createElement } from 'react';
import { Eye, Code, Copy, Pencil, Trash } from './Icons';

// Builds a standard entity action list for <ActionMenu items={...} />.
// Pass the i18n `t` function so labels are resolved by the caller.
//
//   entityActions(t, { onView, onViewJson, onEdit, onDuplicate, onDelete, canEdit, canDelete, extra, entity })
//
// `entity` (optional, already translated, e.g. "origin server") is named in each item's tooltip;
// without it the tooltips say "this item".
//
// Order: View, ...extra, View JSON, Edit (hidden when !canEdit), Duplicate (hidden when !canEdit; opens the
// create form filled from the row), divider, Delete (danger, hidden when !canDelete).
export function entityActions(
  t,
  { onView, onViewJson, onEdit, onDuplicate, onDelete, canEdit = true, canDelete = true, extra = [], entity } = {}
) {
  const items = [];
  const what = entity || t('actions.thisItem');

  if (onView) {
    items.push({
      key: 'view',
      label: t('common.view'),
      tooltip: t('actions.viewTip', { entity: what }),
      icon: createElement(Eye, { size: 16 }),
      onClick: onView,
    });
  }

  for (const item of extra) {
    if (item) items.push(item);
  }

  if (onViewJson) {
    items.push({
      key: 'viewJson',
      label: t('common.viewJson'),
      tooltip: t('actions.viewJsonTip', { entity: what }),
      icon: createElement(Code, { size: 16 }),
      onClick: onViewJson,
    });
  }

  if (onEdit) {
    items.push({
      key: 'edit',
      label: t('common.edit'),
      tooltip: t('actions.editTip', { entity: what }),
      icon: createElement(Pencil, { size: 16 }),
      onClick: onEdit,
      hidden: !canEdit,
    });
  }

  if (onDuplicate) {
    items.push({
      key: 'duplicate',
      label: t('common.duplicate'),
      tooltip: t('actions.duplicateTip', { entity: what }),
      icon: createElement(Copy, { size: 16 }),
      onClick: onDuplicate,
      hidden: !canEdit,
    });
  }

  if (onDelete) {
    items.push({ key: 'delete-divider', divider: true, hidden: !canDelete });
    items.push({
      key: 'delete',
      label: t('common.delete'),
      tooltip: t('actions.deleteTip', { entity: what }),
      icon: createElement(Trash, { size: 16 }),
      onClick: onDelete,
      danger: true,
      hidden: !canDelete,
    });
  }

  return items;
}

export default entityActions;
