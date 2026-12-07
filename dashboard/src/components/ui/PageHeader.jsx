import PropTypes from 'prop-types';
import './PageHeader.css';

// Page title block with an optional subtitle and a right-aligned actions slot.
// `tooltip` explains the page on hover over the title; it defaults to the subtitle when that is a string.
export default function PageHeader({ title, subtitle, actions, tooltip, className = '' }) {
  const tip = tooltip || (typeof subtitle === 'string' ? subtitle : undefined);
  return (
    <div className={`sb-page-header ${className}`.trim()}>
      <div className="sb-page-header__titles">
        <h1 className="sb-page-header__title" title={tip}>
          {title}
        </h1>
        {subtitle != null && <p className="sb-page-header__subtitle">{subtitle}</p>}
      </div>
      {actions != null && <div className="sb-page-header__actions">{actions}</div>}
    </div>
  );
}

PageHeader.propTypes = {
  title: PropTypes.node,
  subtitle: PropTypes.node,
  actions: PropTypes.node,
  tooltip: PropTypes.string,
  className: PropTypes.string,
};
