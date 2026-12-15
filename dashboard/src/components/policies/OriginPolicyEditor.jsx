import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { Collapsible } from '../ui';
import { ORIGIN_PROTOCOLS, RANGES, normalizeOriginPolicies, setIn, defaultOriginSrv } from '../../utils/policies';
import { TextField, NumberField, KeyValueEditor, SelectField, CheckboxField, StringListEditor } from './PolicyControls';
import './policies.css';

// Health check rules and connection settings for an origin. `form` is the whole origin object;
// `setForm` is a React state setter. A Tcp origin is checked with a TCP connect and relays raw TCP, so only the
// settings the server uses for it are shown: DNS refresh and address expansion. Its connect timeout
// (HealthCheckRules.TimeoutMs) is edited in the origin form's health section. The hidden values are kept.
// Without `section` the three parts are collapsible blocks; with `section` ('health', 'connection', or 'tls') only that
// part is rendered, open, under a heading (the origin form shows one part per pane).
export default function OriginPolicyEditor({ form, setForm, readOnly = false, section = null }) {
  const { t } = useTranslation();
  const p = normalizeOriginPolicies(form);
  const tcp = p.type === 'Tcp';
  const h = p.healthCheckRules;
  const c = p.connection;
  const tls = c.tls;
  const set = (path, value) => setForm((prev) => setIn(normalizeOriginPolicies(prev), path, value));
  // A plain function, not a component, so the fields are not remounted (and do not lose focus) on every render.
  const part = (id, title, body) => {
    if (section == null) {
      return (
        <Collapsible title={title} defaultOpen={false}>
          {body}
        </Collapsible>
      );
    }
    if (section !== id) return null;
    return (
      <div className="pol-origin__part" data-testid={`origin-part-${id}`}>
        <h4 className="pol-origin__title">{title}</h4>
        {body}
      </div>
    );
  };

  return (
    <div className={section == null ? 'pol-origin' : 'pol-origin pol-origin--pane'}>
      {!tcp &&
        part(
          'health',
          <span title={t('policies.origin.healthRulesTip')}>{t('policies.origin.healthRules')}</span>,
          <>
          <div className="pol-grid">
            <TextField
              label={t('policies.origin.expectedStatusCodes')}
              value={h.expectedStatusCodes}
              mono
              placeholder="200-299,301"
              hint={t('policies.origin.expectedStatusCodesHint')}
              tip={t('policies.origin.expectedStatusCodesTip')}
              readOnly={readOnly}
              onChange={(v) => set('healthCheckRules.expectedStatusCodes', v)}
            />
            <TextField
              label={t('policies.origin.bodyContains')}
              value={h.bodyContains}
              tip={t('policies.origin.bodyContainsTip')}
              mono
              readOnly={readOnly}
              onChange={(v) => set('healthCheckRules.bodyContains', v)}
            />
            <TextField
              label={t('policies.origin.hostHeader')}
              value={h.hostHeader}
              mono
              placeholder="internal.example.com"
              tip={t('policies.origin.hostHeaderTip')}
              readOnly={readOnly}
              onChange={(v) => set('healthCheckRules.hostHeader', v)}
            />
            <NumberField
              label={t('policies.origin.probePort')}
              value={h.port}
              range={RANGES['healthCheckRules.port']}
              hint={t('policies.origin.probePortHint')}
              tip={t('policies.origin.probePortTip')}
              readOnly={readOnly}
              onChange={(v) => set('healthCheckRules.port', v)}
            />
            <NumberField
              label={t('policies.origin.probeTimeoutMs')}
              value={h.timeoutMs}
              range={RANGES['healthCheckRules.timeoutMs']}
              tip={t('policies.origin.probeTimeoutMsTip')}
              readOnly={readOnly}
              onChange={(v) => set('healthCheckRules.timeoutMs', v)}
            />
          </div>
          <KeyValueEditor
            label={t('policies.origin.probeHeaders')}
            value={h.headers}
            keyLabel={t('policies.headers.name')}
            valueLabel={t('policies.headers.value')}
            tip={t('policies.origin.probeHeadersTip')}
            keyTip={t('policies.origin.probeHeaderNameTip')}
            valueTip={t('policies.origin.probeHeaderValueTip')}
            readOnly={readOnly}
            onChange={(v) => set('healthCheckRules.headers', v)}
          />
          </>,
        )}
      {part(
        'connection',
        <span title={tcp ? t('policies.origin.connectionTcpTip') : t('policies.origin.connectionTip')}>
          {tcp ? t('policies.origin.connectionTcp') : t('policies.origin.connection')}
        </span>,
        <>
        <div className="pol-grid">
          <NumberField
            label={t('policies.origin.dnsRefreshSeconds')}
            value={c.dnsRefreshSeconds}
            range={RANGES['connection.dnsRefreshSeconds']}
            // UT-08: with Expand DNS addresses on, the value is the re-resolve interval (0 resolves once); each
            // instance's pool also recycles connections at it (OriginAddressExpansionService, OriginHttpClientCache).
            hint={
              c.expandAddresses === true
                ? t('policies.origin.dnsRefreshExpandHint')
                : tcp
                  ? t('policies.origin.dnsRefreshTcpHint')
                  : t('policies.origin.dnsRefreshHint')
            }
            tip={
              c.expandAddresses === true
                ? t('policies.origin.dnsRefreshSecondsExpandTip')
                : tcp
                  ? t('policies.origin.dnsRefreshSecondsTcpTip')
                  : t('policies.origin.dnsRefreshSecondsTip')
            }
            readOnly={readOnly}
            onChange={(v) => set('connection.dnsRefreshSeconds', v)}
          />
          {!tcp && (
            <>
              <NumberField
                label={t('policies.origin.idleConnectionSeconds')}
                value={c.idleConnectionSeconds}
                range={RANGES['connection.idleConnectionSeconds']}
                tip={t('policies.origin.idleConnectionSecondsTip')}
                readOnly={readOnly}
                onChange={(v) => set('connection.idleConnectionSeconds', v)}
              />
              <NumberField
                label={t('policies.origin.maxConnections')}
                value={c.maxConnections}
                range={RANGES['connection.maxConnections']}
                hint={t('policies.origin.maxConnectionsHint')}
                tip={t('policies.origin.maxConnectionsTip')}
                readOnly={readOnly}
                onChange={(v) => set('connection.maxConnections', v)}
              />
              <SelectField
                label={t('policies.origin.protocol')}
                value={c.protocol}
                readOnly={readOnly}
                hint={c.protocol === 'Http3' && !p.ssl ? t('policies.v.http3NeedsSsl') : t('policies.origin.protocolHint')}
                tip={t('policies.origin.protocolTip')}
                options={ORIGIN_PROTOCOLS.map((v) => ({ value: v, label: t(`policies.origin.protocols.${v}`), tip: t(`policies.origin.protocolTips.${v}`) }))}
                onChange={(v) => set('connection.protocol', v)}
              />
              <CheckboxField
                label={t('policies.origin.protocolFallback')}
                checked={c.protocolFallback}
                readOnly={readOnly || c.protocol === 'Http11' || c.protocol === 'MatchClient'}
                hint={t('policies.origin.protocolFallbackHint')}
                tip={t('policies.origin.protocolFallbackTip')}
                onChange={(v) => set('connection.protocolFallback', v)}
              />
            </>
          )}
          <CheckboxField
            label={t('policies.origin.expandAddresses')}
            checked={c.expandAddresses === true}
            readOnly={readOnly}
            hint={
              !tcp && c.expandAddresses === true && c.protocol === 'Http3'
                ? t('policies.origin.expandAddressesHttp3')
                : t('policies.origin.expandAddressesHint')
            }
            tip={tcp ? t('policies.origin.expandAddressesTcpTip') : t('policies.origin.expandAddressesTip')}
            onChange={(v) => set('connection.expandAddresses', v)}
          />
          <CheckboxField
            label={t('policies.origin.srv')}
            checked={c.srv != null}
            readOnly={readOnly}
            hint={c.srv != null && c.expandAddresses === true ? t('policies.v.srvWithExpand') : t('policies.origin.srvHint')}
            tip={t('policies.origin.srvTip')}
            onChange={(v) => set('connection.srv', v ? defaultOriginSrv() : null)}
          />
        </div>
        {c.srv != null && (
          <div className="pol-grid pol-grid--srv">
            <TextField
              label={t('policies.origin.srvName')}
              value={c.srv.name ?? ''}
              mono
              placeholder="_http._tcp.api.example.com"
              tip={t('policies.origin.srvNameTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.srv.name', v)}
            />
            <StringListEditor
              label={t('policies.origin.srvResolvers')}
              values={c.srv.resolvers}
              placeholder="10.0.0.53:53"
              hint={t('policies.origin.srvResolversHint')}
              tip={t('policies.origin.srvResolversTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.srv.resolvers', v)}
            />
            {['minRefreshSeconds', 'maxRefreshSeconds', 'timeoutMs'].map((k) => (
              <NumberField
                key={k}
                label={t(`policies.origin.srv${k[0].toUpperCase()}${k.slice(1)}`)}
                value={c.srv[k]}
                range={RANGES[`connection.srv.${k}`]}
                tip={t(`policies.origin.srv${k[0].toUpperCase()}${k.slice(1)}Tip`)}
                readOnly={readOnly}
                onChange={(v) => set(`connection.srv.${k}`, v)}
              />
            ))}
          </div>
        )}
        </>,
      )}
      {!tcp &&
        part(
          'tls',
          <span title={t('policies.origin.tlsTip')}>{t('policies.origin.tls')}</span>,
          <>
          {!p.ssl && <p className="pol-muted">{t('policies.origin.tlsHttpOnly')}</p>}
          <div className="pol-grid">
            <CheckboxField
              label={t('policies.origin.validateCertificate')}
              checked={tls.validateCertificate !== false}
              readOnly={readOnly}
              hint={t('policies.origin.validateCertificateHint')}
              tip={t('policies.origin.validateCertificateTip')}
              onChange={(v) => set('connection.tls.validateCertificate', v)}
            />
            <TextField
              label={t('policies.origin.trustedCaCertificateFile')}
              value={tls.trustedCaCertificateFile ?? ''}
              mono
              placeholder="/certs/private-ca.pem"
              hint={t('policies.origin.trustedCaCertificateFileHint')}
              tip={t('policies.origin.trustedCaCertificateFileTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.tls.trustedCaCertificateFile', v)}
            />
            <TextField
              label={t('policies.origin.serverName')}
              value={tls.serverName ?? ''}
              mono
              placeholder="api.internal.example.com"
              hint={t('policies.origin.serverNameHint')}
              tip={t('policies.origin.serverNameTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.tls.serverName', v)}
            />
            <TextField
              label={t('policies.origin.clientCertificateFile')}
              value={tls.clientCertificateFile ?? ''}
              mono
              placeholder="/certs/gateway.pem"
              hint={t('policies.origin.clientCertificateFileHint')}
              tip={t('policies.origin.clientCertificateFileTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.tls.clientCertificateFile', v)}
            />
            <TextField
              label={t('policies.origin.clientKeyFile')}
              value={tls.clientKeyFile ?? ''}
              mono
              placeholder="/certs/gateway.key"
              hint={t('policies.origin.clientKeyFileHint')}
              tip={t('policies.origin.clientKeyFileTip')}
              readOnly={readOnly}
              onChange={(v) => set('connection.tls.clientKeyFile', v)}
            />
          </div>
          </>,
        )}
    </div>
  );
}

OriginPolicyEditor.propTypes = {
  form: PropTypes.object.isRequired,
  setForm: PropTypes.func.isRequired,
  readOnly: PropTypes.bool,
  section: PropTypes.oneOf(['health', 'connection', 'tls']),
};
