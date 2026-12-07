import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge } from '../ui';
import { activePolicyBadges } from '../../utils/policies';
import './policies.css';

// Compact badges summarizing an endpoint's active policies (auth, rate limit, maintenance, ...).
export default function PolicyBadges({ endpoint, emptyLabel = null }) {
  const { t } = useTranslation();
  const badges = activePolicyBadges(endpoint);
  if (badges.length === 0) {
    return emptyLabel ? (
      <span className="pol-muted" title={t('policies.badgeTips.none')}>
        {emptyLabel}
      </span>
    ) : null;
  }
  return (
    <span className="pol-badges">
      {badges.map((b) => (
        <Badge key={b.key} tone={b.tone} data-policy={b.key} title={t(`policies.badgeTips.${b.key}`)}>
          {t(`policies.badges.${b.key}`)}
        </Badge>
      ))}
    </span>
  );
}

PolicyBadges.propTypes = {
  endpoint: PropTypes.object,
  emptyLabel: PropTypes.node,
};
