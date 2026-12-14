import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Badge } from '../ui';
import { activePolicyBadges, endpointMatchSummary } from '../../utils/policies';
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
        <Badge key={b.key} tone={b.tone} data-policy={b.key} title={badgeTip(t, b.key, endpoint)}>
          {t(`policies.badges.${b.key}`)}
        </Badge>
      ))}
    </span>
  );
}

// The match badge's tip spells out the conditions (flat list and expression) as one readable line.
function badgeTip(t, key, endpoint) {
  if (key === 'match') return t('policies.badgeTips.match', { summary: endpointMatchSummary(endpoint, t) });
  return t(`policies.badgeTips.${key}`);
}

PolicyBadges.propTypes = {
  endpoint: PropTypes.object,
  emptyLabel: PropTypes.node,
};
