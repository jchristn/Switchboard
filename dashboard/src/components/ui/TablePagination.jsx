import { useState } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { ChevronLeft, ChevronRight, Refresh } from './Icons';
import { formatNumber } from '../../i18n/formatters';
import './TablePagination.css';
import Tooltip from './Tooltip';

const PAGE_SIZES = [10, 25, 50, 100, 250, 500, 1000];

// Above-table toolbar: left slot for filters/add controls, right side for paging.
export default function TablePagination({
  total = 0,
  pageNumber = 1,
  pageSize = 25,
  onPageChange,
  onPageSizeChange,
  onRefresh,
  pageSizeOptions = PAGE_SIZES,
  loading = false,
  children,
}) {
  const { t } = useTranslation();
  const [jumpValue, setJumpValue] = useState('');

  const totalPages = Math.max(1, Math.ceil(total / pageSize));
  const current = Math.min(Math.max(1, pageNumber), totalPages);
  const from = total === 0 ? 0 : (current - 1) * pageSize + 1;
  const to = Math.min(current * pageSize, total);

  const goTo = (page) => {
    const clamped = Math.min(Math.max(1, page), totalPages);
    if (clamped !== current) onPageChange?.(clamped);
  };

  const submitJump = (e) => {
    e.preventDefault();
    const n = parseInt(jumpValue, 10);
    if (!Number.isNaN(n)) goTo(n);
    setJumpValue('');
  };

  return (
    <div className="sb-pagination" aria-busy={loading || undefined}>
      <div className="sb-pagination__left">{children}</div>
      <div className="sb-pagination__right">
        <span
          className="sb-pagination__showing"
          title={t('table.showingTip', { from: formatNumber(from), to: formatNumber(to), total: formatNumber(total) })}
        >
          {t('table.showing', {
            from: formatNumber(from),
            to: formatNumber(to),
            total: formatNumber(total),
          })}
        </span>

        <label className="sb-pagination__pagesize" title={t('table.pageSizeTip')}>
          <span className="sb-pagination__pagesize-label">{t('table.pageSize')}</span>
          <select
            className="sb-pagination__select"
            value={pageSize}
            onChange={(e) => onPageSizeChange?.(Number(e.target.value))}
            aria-label={t('table.pageSize')}
            title={t('table.pageSizeTip')}
          >
            {pageSizeOptions.map((size) => (
              <option key={size} value={size}>
                {size}
              </option>
            ))}
          </select>
        </label>

        <div className="sb-pagination__pager">
          <Tooltip tip={t('table.firstTip', { page: current, pages: totalPages })}>
            <button
              type="button"
              className="sb-pagination__btn"
              onClick={() => goTo(1)}
              disabled={current <= 1}
              aria-label={t('table.first')}
            >
              <ChevronLeft size={14} />
              <ChevronLeft size={14} className="sb-pagination__btn-stack" />
            </button>
          </Tooltip>
          <Tooltip tip={t('table.prevTip', { page: current, pages: totalPages })}>
            <button
              type="button"
              className="sb-pagination__btn"
              onClick={() => goTo(current - 1)}
              disabled={current <= 1}
              aria-label={t('table.prev')}
            >
              <ChevronLeft size={16} />
            </button>
          </Tooltip>

          <form className="sb-pagination__jump" onSubmit={submitJump}>
            <input
              type="text"
              inputMode="numeric"
              className="sb-pagination__jump-input"
              value={jumpValue}
              onChange={(e) => setJumpValue(e.target.value.replace(/[^0-9]/g, ''))}
              placeholder={String(current)}
              aria-label={t('table.jump')}
              title={t('table.jumpTip', { pages: totalPages })}
            />
            <span className="sb-pagination__page-of" title={t('table.pageOfTip', { page: current, pages: totalPages })}>
              {t('table.page', { page: current, pages: totalPages })}
            </span>
          </form>

          <Tooltip tip={t('table.nextPageTip', { page: current, pages: totalPages })}>
            <button
              type="button"
              className="sb-pagination__btn"
              onClick={() => goTo(current + 1)}
              disabled={current >= totalPages}
              aria-label={t('table.nextPage')}
            >
              <ChevronRight size={16} />
            </button>
          </Tooltip>
          <Tooltip tip={t('table.lastTip', { page: current, pages: totalPages })}>
            <button
              type="button"
              className="sb-pagination__btn"
              onClick={() => goTo(totalPages)}
              disabled={current >= totalPages}
              aria-label={t('table.last')}
            >
              <ChevronRight size={14} />
              <ChevronRight size={14} className="sb-pagination__btn-stack" />
            </button>
          </Tooltip>
        </div>

        {onRefresh && (
          <Tooltip tip={t('table.refreshTip')}>
            <button
              type="button"
              className={`sb-pagination__btn sb-pagination__refresh${loading ? ' is-loading' : ''}`}
              onClick={onRefresh}
              aria-label={t('common.refresh')}
            >
              <Refresh size={16} />
            </button>
          </Tooltip>
        )}
      </div>
    </div>
  );
}

TablePagination.propTypes = {
  total: PropTypes.number,
  pageNumber: PropTypes.number,
  pageSize: PropTypes.number,
  onPageChange: PropTypes.func,
  onPageSizeChange: PropTypes.func,
  onRefresh: PropTypes.func,
  pageSizeOptions: PropTypes.arrayOf(PropTypes.number),
  loading: PropTypes.bool,
  children: PropTypes.node,
};
