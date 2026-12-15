import { useState, useEffect, useCallback, useMemo, useRef, useId } from 'react';
import PropTypes from 'prop-types';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import { useApp } from '../../context/AppContext';
import {
  PageHeader,
  ConfirmModal,
  JsonViewerModal,
  JsonField,
  Badge,
  ErrorBanner,
  Icons,
} from '../ui';
import './SettingsView.css';
import { unfinishedText } from '../../utils/exactJson';
import {
  validateGlobalPolicies,
  buildSettingsPayload,
  normalizeCertificateSettings,
  onDemandGateState,
  defaultIssuerRule,
  isPlainObject,
  LETS_ENCRYPT_PRODUCTION,
  MAX_HOOK_BUFFER_TOTAL_BYTES,
} from '../../utils/policies';
import {
  ForwardingSettingsEditor,
  GlobalCorsEditor,
  ErrorResponsesEditor,
  AffinitySecretEditor,
  HistoryRedactionEditor,
} from '../policies/GlobalPolicySettings';
import { ValidationList } from '../policies/PolicyControls';
import ResponseCachePanel from '../policies/ResponseCachePanel';
import AcmePanel from '../policies/AcmePanel';
import InstancePanel from './InstancePanel';
import ListenersEditor from './ListenersEditor';
import {
  validateListeners,
  issuesFromError,
  issuesByField,
  issueSummaries,
  listenerIds,
  listenerRenames,
  renameCounts,
  renameConflicts,
  renameKey,
} from '../../utils/listeners';
import { STORAGE_SETTING_PATHS, settingAnchor, storageEffect } from '../../utils/storage';
import { useScrollToHash } from '../../hooks/useScrollToHash';
import { useFormatters } from '../../hooks/useFormatters';

// Metadata arrays the server returns alongside the config tree. They describe the
// tree but are not part of it, so they must be stripped before PUTting settings back.
// Since 7.2.0 the server may add the host-supplied store names and a note when the host application supplies the
// shared state store; they describe the instance, not the configuration.
const META_KEYS = [
  'restartRequiredSettings',
  'runtimeEditableSettings',
  'sharedStateStoreInUse',
  'learnedAffinityStoreInUse',
  'restartRequiredNote',
  // Read only: the server takes scripts from its settings file alone (7.5.0).
  'scripting',
];

// Literal the server uses to mask stored secrets. Left untouched, it tells the
// server to keep the currently stored value.
const SECRET_MASK = '********';

// Field visibility for the DNS-01 settings (7.4.0): `showWhen(draft)` hides a field that does not apply.
const isDns01 = (draft) => draft?.acme?.challengeType === 'Dns01';
const dnsProviderIs = (provider) => (draft) => isDns01(draft) && draft?.acme?.dns?.provider === provider;
// The Certificates sections (7.4.0) show only when the server sends the section; an older server has none.
const hasCertificates = (draft) => isPlainObject(draft?.certificates);

// Section + field registry. Field `path` is the camelCase dotted location of the
// value in the settings tree; `restartPath` (defaults to `path`) is what we match
// against the server's restartRequiredSettings metadata.
const SECTIONS = [
  {
    // v7: the management API, OpenAPI, and Swagger UI listen on a port of their own. Gateway traffic uses
    // Listeners (shown read-only below). Every bind setting is read at startup, so changes need a restart.
    key: 'managementListener',
    titleKey: 'settings.sectionManagementListener',
    tipKey: 'settings.sectionManagementListenerTip',
    fields: [
      { path: 'management.hostname', restartAlways: true, labelKey: 'settings.fieldMgmtHostname', tipKey: 'settings.fieldMgmtHostnameTip', type: 'text', placeholder: '*' },
      { path: 'management.port', restartAlways: true, labelKey: 'settings.fieldMgmtPort', tipKey: 'settings.fieldMgmtPortTip', type: 'number', min: 1, max: 65535 },
      { path: 'management.ssl.enable', restartAlways: true, labelKey: 'settings.fieldSslEnable', tipKey: 'settings.fieldMgmtSslEnableTip', type: 'toggle' },
      { path: 'management.ssl.mutuallyAuthenticate', restartAlways: true, labelKey: 'policies.settings.mutuallyAuthenticate', tipKey: 'policies.settings.mutuallyAuthenticateTip', type: 'toggle' },
    ],
  },
  {
    key: 'logging',
    titleKey: 'settings.sectionLogging',
    tipKey: 'settings.sectionLoggingTip',
    fields: [
      { path: 'logging.minimumSeverity', labelKey: 'settings.fieldMinimumSeverity', tipKey: 'settings.fieldMinimumSeverityTip', type: 'number', min: 0, max: 7 },
      { path: 'logging.consoleLogging', labelKey: 'settings.fieldConsoleLogging', tipKey: 'settings.fieldConsoleLoggingTip', type: 'toggle' },
      { path: 'logging.enableColors', labelKey: 'settings.fieldEnableColors', tipKey: 'settings.fieldEnableColorsTip', type: 'toggle' },
      { path: 'logging.logDirectory', labelKey: 'settings.fieldLogDirectory', tipKey: 'settings.fieldLogDirectoryTip', type: 'text', placeholder: './logs/' },
      { path: 'logging.logFilename', labelKey: 'settings.fieldLogFilename', tipKey: 'settings.fieldLogFilenameTip', type: 'text', placeholder: 'switchboard.log' },
    ],
  },
  {
    key: 'database',
    titleKey: 'settings.sectionDatabase',
    tipKey: 'settings.sectionDatabaseTip',
    fields: [
      {
        path: 'database.type',
        labelKey: 'settings.fieldDbType',
        tipKey: 'settings.fieldDbTypeTip',
        type: 'select',
        options: [
          { value: 'Sqlite', labelKey: 'settings.dbSqlite', tipKey: 'settings.dbSqliteTip' },
          { value: 'Postgres', labelKey: 'settings.dbPostgres', tipKey: 'settings.dbPostgresTip' },
        ],
      },
      { path: 'database.filename', labelKey: 'settings.fieldDbFilename', tipKey: 'settings.fieldDbFilenameTip', type: 'text', placeholder: 'switchboard.db' },
      { path: 'database.hostname', labelKey: 'settings.fieldDbHostname', tipKey: 'settings.fieldDbHostnameTip', type: 'text' },
      { path: 'database.port', labelKey: 'settings.fieldDbPort', tipKey: 'settings.fieldDbPortTip', type: 'number' },
      { path: 'database.databaseName', labelKey: 'settings.fieldDbName', tipKey: 'settings.fieldDbNameTip', type: 'text' },
      { path: 'database.username', labelKey: 'settings.fieldDbUsername', tipKey: 'settings.fieldDbUsernameTip', type: 'text' },
      { path: 'database.password', labelKey: 'settings.fieldDbPassword', tipKey: 'settings.fieldDbPasswordTip', type: 'password', secret: true },
    ],
  },
  {
    key: 'management',
    titleKey: 'settings.sectionManagement',
    tipKey: 'settings.sectionManagementTip',
    fields: [
      { path: 'management.enable', labelKey: 'settings.fieldMgmtEnable', tipKey: 'settings.fieldMgmtEnableTip', type: 'toggle' },
      { path: 'management.basePath', labelKey: 'settings.fieldMgmtBasePath', tipKey: 'settings.fieldMgmtBasePathTip', type: 'text', placeholder: '/_sb/v1.0' },
      { path: 'management.adminToken', labelKey: 'settings.fieldAdminToken', tipKey: 'settings.fieldAdminTokenTip', type: 'password', secret: true },
      { path: 'management.requireAuthentication', labelKey: 'settings.fieldRequireAuth', tipKey: 'settings.fieldRequireAuthTip', type: 'toggle' },
    ],
  },
  {
    key: 'requestHistory',
    titleKey: 'settings.sectionRequestHistory',
    tipKey: 'settings.sectionRequestHistoryTip',
    fields: [
      { path: 'requestHistory.enable', labelKey: 'settings.fieldHistEnable', tipKey: 'settings.fieldHistEnableTip', type: 'toggle' },
      { path: 'requestHistory.captureRequestBody', labelKey: 'settings.fieldCaptureRequestBody', tipKey: 'settings.fieldCaptureRequestBodyTip', type: 'toggle' },
      { path: 'requestHistory.captureResponseBody', labelKey: 'settings.fieldCaptureResponseBody', tipKey: 'settings.fieldCaptureResponseBodyTip', type: 'toggle' },
      { path: 'requestHistory.captureRequestHeaders', labelKey: 'settings.fieldCaptureRequestHeaders', tipKey: 'settings.fieldCaptureRequestHeadersTip', type: 'toggle' },
      { path: 'requestHistory.captureResponseHeaders', labelKey: 'settings.fieldCaptureResponseHeaders', tipKey: 'settings.fieldCaptureResponseHeadersTip', type: 'toggle' },
      { path: 'requestHistory.retentionDays', labelKey: 'settings.fieldRetentionDays', tipKey: 'settings.fieldRetentionDaysTip', type: 'number', min: 0 },
      { path: 'requestHistory.maxRecords', labelKey: 'settings.fieldMaxRecords', tipKey: 'settings.fieldMaxRecordsTip', type: 'number', min: 0 },
      { path: 'requestHistory.cleanupIntervalSeconds', labelKey: 'settings.fieldCleanupInterval', tipKey: 'settings.fieldCleanupIntervalTip', type: 'number', min: 0 },
    ],
  },
  {
    // Management API history: every field applies without a restart.
    key: 'managementHistory',
    titleKey: 'settings.sectionManagementHistory',
    tipKey: 'settings.sectionManagementHistoryTip',
    fields: [
      { path: 'managementHistory.enable', labelKey: 'settings.fieldMgmtHistEnable', tipKey: 'settings.fieldMgmtHistEnableTip', type: 'toggle' },
      { path: 'managementHistory.retentionDays', labelKey: 'settings.fieldMgmtHistRetentionDays', tipKey: 'settings.fieldMgmtHistRetentionDaysTip', type: 'number', min: 0, max: 3650 },
      { path: 'managementHistory.excludePaths', labelKey: 'settings.fieldMgmtHistExcludePaths', tipKey: 'settings.fieldMgmtHistExcludePathsTip', type: 'list', placeholder: '/_sb/v1.0/analytics*, /_sb/health' },
      { path: 'managementHistory.captureWriteRequestBodies', labelKey: 'settings.fieldMgmtHistCaptureBodies', tipKey: 'settings.fieldMgmtHistCaptureBodiesTip', type: 'toggle' },
      { path: 'managementHistory.maxRequestBodySize', labelKey: 'settings.fieldMgmtHistMaxBody', tipKey: 'settings.fieldMgmtHistMaxBodyTip', type: 'number', min: 0, max: 1048576 },
    ],
  },
  {
    // Traffic analytics (ANALYTICS.md, Settings). InstanceId and RecorderStripes are read at startup; the server
    // lists them in restartRequiredSettings. Ranges match AnalyticsSettings, which clamps out-of-range numbers.
    key: 'analytics',
    titleKey: 'settings.sectionAnalytics',
    tipKey: 'settings.sectionAnalyticsTip',
    fields: [
      { path: 'analytics.enable', labelKey: 'settings.fieldAnalyticsEnable', tipKey: 'settings.fieldAnalyticsEnableTip', type: 'toggle' },
      { path: 'analytics.instanceId', labelKey: 'settings.fieldAnalyticsInstanceId', tipKey: 'settings.fieldAnalyticsInstanceIdTip', type: 'text', placeholder: 'host-a:9000' },
      { path: 'analytics.flushIntervalSeconds', labelKey: 'settings.fieldAnalyticsFlushInterval', tipKey: 'settings.fieldAnalyticsFlushIntervalTip', type: 'number', min: 5, max: 60 },
      { path: 'analytics.sampleIntervalSeconds', labelKey: 'settings.fieldAnalyticsSampleInterval', tipKey: 'settings.fieldAnalyticsSampleIntervalTip', type: 'number', min: 10, max: 3600 },
      { path: 'analytics.minuteRetentionHours', labelKey: 'settings.fieldAnalyticsMinuteRetention', tipKey: 'settings.fieldAnalyticsMinuteRetentionTip', type: 'number', min: 1, max: 168 },
      { path: 'analytics.quarterHourRetentionDays', labelKey: 'settings.fieldAnalyticsQuarterHourRetention', tipKey: 'settings.fieldAnalyticsQuarterHourRetentionTip', type: 'number', min: 1, max: 90 },
      { path: 'analytics.hourRetentionDays', labelKey: 'settings.fieldAnalyticsHourRetention', tipKey: 'settings.fieldAnalyticsHourRetentionTip', type: 'number', min: 1, max: 400 },
      { path: 'analytics.sixHourRetentionDays', labelKey: 'settings.fieldAnalyticsSixHourRetention', tipKey: 'settings.fieldAnalyticsSixHourRetentionTip', type: 'number', min: 1, max: 3650 },
      { path: 'analytics.maxSeries', labelKey: 'settings.fieldAnalyticsMaxSeries', tipKey: 'settings.fieldAnalyticsMaxSeriesTip', type: 'number', min: 100, max: 100000 },
      { path: 'analytics.recorderStripes', labelKey: 'settings.fieldAnalyticsRecorderStripes', tipKey: 'settings.fieldAnalyticsRecorderStripesTip', type: 'number', min: 0, max: 64 },
      { path: 'analytics.excludePaths', labelKey: 'settings.fieldAnalyticsExcludePaths', tipKey: 'settings.fieldAnalyticsExcludePathsTip', type: 'list', placeholder: '/healthz, /metrics*' },
      { path: 'analytics.slowRequestThresholdMs', labelKey: 'settings.fieldAnalyticsSlowThreshold', tipKey: 'settings.fieldAnalyticsSlowThresholdTip', type: 'number', min: 1, max: 600000 },
      { path: 'analytics.slowRequestMaxPerMinute', labelKey: 'settings.fieldAnalyticsSlowMaxPerMinute', tipKey: 'settings.fieldAnalyticsSlowMaxPerMinuteTip', type: 'number', min: 0, max: 10000 },
      { path: 'analytics.slowRequestRetentionDays', labelKey: 'settings.fieldAnalyticsSlowRetention', tipKey: 'settings.fieldAnalyticsSlowRetentionTip', type: 'number', min: 1, max: 90 },
      { path: 'analytics.captureClients', labelKey: 'settings.fieldAnalyticsCaptureClients', tipKey: 'settings.fieldAnalyticsCaptureClientsTip', type: 'toggle' },
      { path: 'analytics.largeBodyThresholdBytes', labelKey: 'settings.fieldAnalyticsLargeBody', tipKey: 'settings.fieldAnalyticsLargeBodyTip', type: 'number', min: 1048576, max: 1099511627776 },
    ],
  },
  {
    // TCP session history: both fields apply without a restart.
    key: 'tcpSessionHistory',
    titleKey: 'settings.sectionTcpSessionHistory',
    tipKey: 'settings.sectionTcpSessionHistoryTip',
    fields: [
      { path: 'tcpSessionHistory.enable', labelKey: 'settings.fieldTcpSessionHistEnable', tipKey: 'settings.fieldTcpSessionHistEnableTip', type: 'toggle' },
      { path: 'tcpSessionHistory.retentionDays', labelKey: 'settings.fieldTcpSessionHistRetentionDays', tipKey: 'settings.fieldTcpSessionHistRetentionDaysTip', type: 'number', min: 0, max: 3650 },
    ],
  },
  {
    // Applies without a restart; the stop period guidance below the fields adds the two values up.
    key: 'shutdown',
    titleKey: 'settings.sectionShutdown',
    tipKey: 'settings.sectionShutdownTip',
    fields: [
      { path: 'shutdown.readinessGraceMs', labelKey: 'settings.fieldReadinessGrace', tipKey: 'settings.fieldReadinessGraceTip', type: 'number', min: 0, max: 300000 },
      { path: 'shutdown.drainTimeoutMs', labelKey: 'settings.fieldDrainTimeout', tipKey: 'settings.fieldDrainTimeoutTip', type: 'number', min: 0, max: 3600000 },
      { path: 'shutdown.closeWebSocketsAtDrainTimeout', labelKey: 'settings.fieldCloseWebSocketsAtDrainTimeout', tipKey: 'settings.fieldCloseWebSocketsAtDrainTimeoutTip', type: 'toggle' },
    ],
  },
  {
    key: 'openApi',
    titleKey: 'settings.sectionOpenApi',
    tipKey: 'settings.sectionOpenApiTip',
    fields: [
      { path: 'openApi.enable', labelKey: 'settings.fieldOpenApiEnable', tipKey: 'settings.fieldOpenApiEnableTip', type: 'toggle' },
      { path: 'openApi.enableSwaggerUi', labelKey: 'settings.fieldEnableSwaggerUi', tipKey: 'settings.fieldEnableSwaggerUiTip', type: 'toggle' },
      { path: 'openApi.title', labelKey: 'settings.fieldOpenApiTitle', tipKey: 'settings.fieldOpenApiTitleTip', type: 'text' },
      { path: 'openApi.version', labelKey: 'settings.fieldOpenApiVersion', tipKey: 'settings.fieldOpenApiVersionTip', type: 'text' },
      { path: 'openApi.description', labelKey: 'settings.fieldOpenApiDescription', tipKey: 'settings.fieldOpenApiDescriptionTip', type: 'text' },
      { path: 'openApi.schemas', labelKey: 'settings.fieldOpenApiSchemas', tipKey: 'settings.fieldOpenApiSchemasTip', type: 'json', wide: true },
    ],
  },
  {
    // The store is created when the server starts, so every change needs a restart.
    key: 'responseCache',
    titleKey: 'policies.settings.responseCache',
    tipKey: 'policies.settings.responseCacheTip',
    fields: [
      {
        path: 'responseCache.store',
        restartAlways: true,
        labelKey: 'policies.settings.cacheStore',
        tipKey: 'policies.settings.cacheStoreTip',
        type: 'select',
        options: [
          { value: 'Memory', labelKey: 'policies.settings.cacheStoreMemory', tipKey: 'policies.settings.cacheStoreMemoryTip' },
          { value: 'PepperX', labelKey: 'policies.settings.cacheStorePepperX', tipKey: 'policies.settings.cacheStorePepperXTip' },
          { value: 'Redis', labelKey: 'policies.settings.cacheStoreRedis', tipKey: 'policies.settings.cacheStoreRedisTip' },
        ],
      },
      { path: 'responseCache.memoryMaxBytes', restartAlways: true, labelKey: 'policies.settings.cacheMemoryMaxBytes', tipKey: 'policies.settings.cacheMemoryMaxBytesTip', type: 'number', min: 1048576, max: 17179869184 },
      { path: 'responseCache.pepperX.url', restartAlways: true, labelKey: 'policies.settings.cachePepperXUrl', tipKey: 'policies.settings.cachePepperXUrlTip', type: 'text', placeholder: 'http://localhost:8100' },
      { path: 'responseCache.pepperX.container', restartAlways: true, labelKey: 'policies.settings.cachePepperXContainer', tipKey: 'policies.settings.cachePepperXContainerTip', type: 'text', placeholder: 'switchboard-cache' },
      { path: 'responseCache.pepperX.timeoutMs', restartAlways: true, labelKey: 'policies.settings.cachePepperXTimeoutMs', tipKey: 'policies.settings.cachePepperXTimeoutMsTip', type: 'number', min: 100, max: 60000 },
      { path: 'responseCache.redis.endpoint', restartAlways: true, labelKey: 'policies.settings.cacheRedisEndpoint', tipKey: 'policies.settings.cacheRedisEndpointTip', type: 'text', placeholder: 'localhost:6379' },
      { path: 'responseCache.redis.password', restartAlways: true, labelKey: 'policies.settings.cacheRedisPassword', tipKey: 'policies.settings.cacheRedisPasswordTip', type: 'password', secret: true },
      { path: 'responseCache.redis.database', restartAlways: true, labelKey: 'policies.settings.cacheRedisDatabase', tipKey: 'policies.settings.cacheRedisDatabaseTip', type: 'number', min: 0, max: 255 },
      { path: 'responseCache.redis.keyPrefix', restartAlways: true, labelKey: 'policies.settings.cacheRedisKeyPrefix', tipKey: 'policies.settings.cacheRedisKeyPrefixTip', type: 'text', placeholder: 'switchboard-cache:' },
      { path: 'responseCache.redis.timeoutMs', restartAlways: true, labelKey: 'policies.settings.cacheRedisTimeoutMs', tipKey: 'policies.settings.cacheRedisTimeoutMsTip', type: 'number', min: 100, max: 60000 },
    ],
  },
  {
    // Certificates are obtained by the server from startup on, so every change needs a restart.
    key: 'acme',
    titleKey: 'policies.settings.acme',
    tipKey: 'policies.settings.acmeTip',
    fields: [
      { path: 'acme.enable', restartAlways: true, labelKey: 'policies.settings.acmeEnable', tipKey: 'policies.settings.acmeEnableTip', type: 'toggle' },
      { path: 'acme.directoryUrl', restartAlways: true, labelKey: 'policies.settings.acmeDirectoryUrl', tipKey: 'policies.settings.acmeDirectoryUrlTip', type: 'text', placeholder: LETS_ENCRYPT_PRODUCTION },
      { path: 'acme.acceptTermsOfService', restartAlways: true, labelKey: 'policies.settings.acmeAcceptTerms', tipKey: 'policies.settings.acmeAcceptTermsTip', type: 'toggle' },
      { path: 'acme.email', restartAlways: true, labelKey: 'policies.settings.acmeEmail', tipKey: 'policies.settings.acmeEmailTip', type: 'text', placeholder: 'ops@example.com' },
      { path: 'acme.hostNames', restartAlways: true, labelKey: 'policies.settings.acmeHostNames', tipKey: 'policies.settings.acmeHostNamesTip', type: 'list', placeholder: 'example.com, www.example.com' },
      { path: 'acme.includeEndpointHosts', restartAlways: true, labelKey: 'policies.settings.acmeIncludeEndpointHosts', tipKey: 'policies.settings.acmeIncludeEndpointHostsTip', type: 'toggle' },
      { path: 'acme.renewBeforeDays', restartAlways: true, labelKey: 'policies.settings.acmeRenewBeforeDays', tipKey: 'policies.settings.acmeRenewBeforeDaysTip', type: 'number', min: 1, max: 89 },
      { path: 'acme.httpChallengePort', restartAlways: true, labelKey: 'policies.settings.acmeHttpChallengePort', tipKey: 'policies.settings.acmeHttpChallengePortTip', type: 'number', min: 1, max: 65535 },
      { path: 'acme.redirectHttpToHttps', restartAlways: true, labelKey: 'policies.settings.acmeRedirect', tipKey: 'policies.settings.acmeRedirectTip', type: 'toggle' },
      { path: 'acme.httpsRedirectPort', restartAlways: true, labelKey: 'policies.settings.acmeHttpsRedirectPort', tipKey: 'policies.settings.acmeHttpsRedirectPortTip', type: 'number', min: 0, max: 65535 },
      {
        path: 'acme.keyType',
        restartAlways: true,
        labelKey: 'policies.settings.acmeKeyType',
        tipKey: 'policies.settings.acmeKeyTypeTip',
        type: 'select',
        options: [
          { value: 'EcdsaP256', labelKey: 'policies.settings.acmeKeyEcdsa', tipKey: 'policies.settings.acmeKeyEcdsaTip' },
          { value: 'Rsa2048', labelKey: 'policies.settings.acmeKeyRsa', tipKey: 'policies.settings.acmeKeyRsaTip' },
        ],
      },
      { path: 'acme.externalAccountKeyId', restartAlways: true, labelKey: 'policies.settings.acmeEabKeyId', tipKey: 'policies.settings.acmeEabKeyIdTip', type: 'text' },
      { path: 'acme.externalAccountHmacKey', restartAlways: true, labelKey: 'policies.settings.acmeEabHmacKey', tipKey: 'policies.settings.acmeEabHmacKeyTip', type: 'password', secret: true },
      { path: 'acme.trustedCaCertificateFile', restartAlways: true, labelKey: 'policies.settings.acmeTrustedCa', tipKey: 'policies.settings.acmeTrustedCaTip', type: 'text', placeholder: '/certs/private-ca.pem' },
      { path: 'acme.useRenewalInfo', restartAlways: true, labelKey: 'policies.settings.acmeUseRenewalInfo', tipKey: 'policies.settings.acmeUseRenewalInfoTip', type: 'toggle' },
      // DNS-01 (7.4.0): the provider fields show only for the challenge type and provider that use them.
      {
        path: 'acme.challengeType',
        restartAlways: true,
        labelKey: 'policies.settings.acmeChallengeType',
        tipKey: 'policies.settings.acmeChallengeTypeTip',
        type: 'select',
        options: [
          { value: 'Http01', labelKey: 'policies.settings.acmeChallengeHttp01', tipKey: 'policies.settings.acmeChallengeHttp01Tip' },
          { value: 'Dns01', labelKey: 'policies.settings.acmeChallengeDns01', tipKey: 'policies.settings.acmeChallengeDns01Tip' },
        ],
      },
      {
        path: 'acme.dns.provider',
        restartAlways: true,
        showWhen: isDns01,
        labelKey: 'policies.settings.acmeDnsProvider',
        tipKey: 'policies.settings.acmeDnsProviderTip',
        type: 'select',
        options: [
          { value: 'None', labelKey: 'policies.settings.acmeDnsNone', tipKey: 'policies.settings.acmeDnsNoneTip' },
          { value: 'Cloudflare', labelKey: 'policies.settings.acmeDnsCloudflare', tipKey: 'policies.settings.acmeDnsCloudflareTip' },
          { value: 'Route53', labelKey: 'policies.settings.acmeDnsRoute53', tipKey: 'policies.settings.acmeDnsRoute53Tip' },
          { value: 'Rfc2136', labelKey: 'policies.settings.acmeDnsRfc2136', tipKey: 'policies.settings.acmeDnsRfc2136Tip' },
          { value: 'Webhook', labelKey: 'policies.settings.acmeDnsWebhook', tipKey: 'policies.settings.acmeDnsWebhookTip' },
        ],
      },
      { path: 'acme.dns.cloudflare.apiToken', restartAlways: true, showWhen: dnsProviderIs('Cloudflare'), labelKey: 'policies.settings.acmeCloudflareApiToken', tipKey: 'policies.settings.acmeCloudflareApiTokenTip', type: 'password', secret: true },
      { path: 'acme.dns.cloudflare.zoneId', restartAlways: true, showWhen: dnsProviderIs('Cloudflare'), labelKey: 'policies.settings.acmeCloudflareZoneId', tipKey: 'policies.settings.acmeCloudflareZoneIdTip', type: 'text' },
      { path: 'acme.dns.route53.accessKeyId', restartAlways: true, showWhen: dnsProviderIs('Route53'), labelKey: 'policies.settings.acmeRoute53AccessKeyId', tipKey: 'policies.settings.acmeRoute53AccessKeyIdTip', type: 'text' },
      { path: 'acme.dns.route53.secretAccessKey', restartAlways: true, showWhen: dnsProviderIs('Route53'), labelKey: 'policies.settings.acmeRoute53SecretAccessKey', tipKey: 'policies.settings.acmeRoute53SecretAccessKeyTip', type: 'password', secret: true },
      { path: 'acme.dns.route53.sessionToken', restartAlways: true, showWhen: dnsProviderIs('Route53'), labelKey: 'policies.settings.acmeRoute53SessionToken', tipKey: 'policies.settings.acmeRoute53SessionTokenTip', type: 'password', secret: true },
      { path: 'acme.dns.route53.hostedZoneId', restartAlways: true, showWhen: dnsProviderIs('Route53'), labelKey: 'policies.settings.acmeRoute53HostedZoneId', tipKey: 'policies.settings.acmeRoute53HostedZoneIdTip', type: 'text' },
      { path: 'acme.dns.route53.region', restartAlways: true, showWhen: dnsProviderIs('Route53'), labelKey: 'policies.settings.acmeRoute53Region', tipKey: 'policies.settings.acmeRoute53RegionTip', type: 'text', placeholder: 'us-east-1' },
      { path: 'acme.dns.rfc2136.server', restartAlways: true, showWhen: dnsProviderIs('Rfc2136'), labelKey: 'policies.settings.acmeRfc2136Server', tipKey: 'policies.settings.acmeRfc2136ServerTip', type: 'text', placeholder: 'ns1.example.com:53' },
      { path: 'acme.dns.rfc2136.zone', restartAlways: true, showWhen: dnsProviderIs('Rfc2136'), labelKey: 'policies.settings.acmeRfc2136Zone', tipKey: 'policies.settings.acmeRfc2136ZoneTip', type: 'text', placeholder: 'example.com' },
      { path: 'acme.dns.rfc2136.tsigKeyName', restartAlways: true, showWhen: dnsProviderIs('Rfc2136'), labelKey: 'policies.settings.acmeRfc2136TsigKeyName', tipKey: 'policies.settings.acmeRfc2136TsigKeyNameTip', type: 'text' },
      { path: 'acme.dns.rfc2136.tsigSecret', restartAlways: true, showWhen: dnsProviderIs('Rfc2136'), labelKey: 'policies.settings.acmeRfc2136TsigSecret', tipKey: 'policies.settings.acmeRfc2136TsigSecretTip', type: 'password', secret: true },
      {
        path: 'acme.dns.rfc2136.tsigAlgorithm',
        restartAlways: true,
        showWhen: dnsProviderIs('Rfc2136'),
        labelKey: 'policies.settings.acmeRfc2136TsigAlgorithm',
        tipKey: 'policies.settings.acmeRfc2136TsigAlgorithmTip',
        type: 'select',
        options: [
          { value: 'hmac-sha256', labelKey: 'policies.settings.acmeTsigSha256' },
          { value: 'hmac-sha512', labelKey: 'policies.settings.acmeTsigSha512' },
        ],
      },
      { path: 'acme.dns.webhook.url', restartAlways: true, showWhen: dnsProviderIs('Webhook'), labelKey: 'policies.settings.acmeWebhookUrl', tipKey: 'policies.settings.acmeWebhookUrlTip', type: 'text', placeholder: 'https://dns-automation.example.com/acme' },
      { path: 'acme.dns.webhook.bearerToken', restartAlways: true, showWhen: dnsProviderIs('Webhook'), labelKey: 'policies.settings.acmeWebhookBearerToken', tipKey: 'policies.settings.acmeWebhookBearerTokenTip', type: 'password', secret: true },
      { path: 'acme.dns.resolvers', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsResolvers', tipKey: 'policies.settings.acmeDnsResolversTip', type: 'list', placeholder: '1.1.1.1, 8.8.8.8:53' },
      { path: 'acme.dns.propagationTimeoutSeconds', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsPropagationTimeout', tipKey: 'policies.settings.acmeDnsPropagationTimeoutTip', type: 'number', min: 0, max: 3600 },
      { path: 'acme.dns.propagationPollSeconds', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsPropagationPoll', tipKey: 'policies.settings.acmeDnsPropagationPollTip', type: 'number', min: 1, max: 300 },
      { path: 'acme.dns.recordTtlSeconds', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsRecordTtl', tipKey: 'policies.settings.acmeDnsRecordTtlTip', type: 'number', min: 1, max: 86400 },
      { path: 'acme.dns.skipPropagationCheck', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsSkipPropagation', tipKey: 'policies.settings.acmeDnsSkipPropagationTip', type: 'toggle' },
      { path: 'acme.dns.followCname', restartAlways: true, showWhen: isDns01, labelKey: 'policies.settings.acmeDnsFollowCname', tipKey: 'policies.settings.acmeDnsFollowCnameTip', type: 'toggle' },
    ],
  },
  {
    // Per-name certificates (7.4.0): the names to certify, the default issuer, and the issuer rules. Read at startup.
    key: 'certificates',
    titleKey: 'policies.settings.certificates',
    tipKey: 'policies.settings.certificatesTip',
    showWhen: hasCertificates,
    columns: 2,
    fields: [
      { path: 'certificates.hostNames', restartAlways: true, labelKey: 'policies.settings.certHostNames', tipKey: 'policies.settings.certHostNamesTip', type: 'list', placeholder: 'shop.example.com, *.example.com, 10.0.0.5' },
      {
        path: 'certificates.issuer',
        restartAlways: true,
        labelKey: 'policies.settings.certIssuer',
        tipKey: 'policies.settings.certIssuerTip',
        type: 'select',
        options: [
          { value: 'Acme', labelKey: 'policies.settings.certIssuerAcme', tipKey: 'policies.settings.certIssuerAcmeTip' },
          { value: 'Internal', labelKey: 'policies.settings.certIssuerInternal', tipKey: 'policies.settings.certIssuerInternalTip' },
        ],
      },
      { path: 'certificates.maxCertificates', restartAlways: true, labelKey: 'policies.settings.certMaxCertificates', tipKey: 'policies.settings.certMaxCertificatesTip', type: 'number', min: 0, max: 1000000 },
      { path: 'certificates.checkIntervalSeconds', restartAlways: true, labelKey: 'policies.settings.certCheckInterval', tipKey: 'policies.settings.certCheckIntervalTip', type: 'number', min: 10, max: 86400 },
      { path: 'certificates.issuerRules', restartAlways: true, labelKey: 'policies.settings.certIssuerRules', tipKey: 'policies.settings.certIssuerRulesTip', type: 'issuerRules', wide: true },
    ],
  },
  {
    // On-demand TLS (7.4.0): certificates issued during the TLS handshake for names no configured certificate covers.
    key: 'certificatesOnDemand',
    titleKey: 'policies.settings.certOnDemand',
    tipKey: 'policies.settings.certOnDemandTip',
    showWhen: hasCertificates,
    columns: 2,
    fields: [
      { path: 'certificates.onDemand.enable', restartAlways: true, labelKey: 'policies.settings.certOnDemandEnable', tipKey: 'policies.settings.certOnDemandEnableTip', type: 'toggle' },
      { path: 'certificates.onDemand.allowedNames', restartAlways: true, labelKey: 'policies.settings.certAllowedNames', tipKey: 'policies.settings.certAllowedNamesTip', type: 'list', placeholder: '*.example.com, 10.0.0.0/8' },
      { path: 'certificates.onDemand.askUrl', restartAlways: true, labelKey: 'policies.settings.certAskUrl', tipKey: 'policies.settings.certAskUrlTip', type: 'text', placeholder: 'https://auth.example.com/allow-tls' },
      { path: 'certificates.onDemand.askTimeoutMs', restartAlways: true, labelKey: 'policies.settings.certAskTimeout', tipKey: 'policies.settings.certAskTimeoutTip', type: 'number', min: 100, max: 60000 },
      { path: 'certificates.onDemand.handshakeTimeoutMs', restartAlways: true, labelKey: 'policies.settings.certHandshakeTimeout', tipKey: 'policies.settings.certHandshakeTimeoutTip', type: 'number', min: 500, max: 25000 },
      { path: 'certificates.onDemand.maxIssuancesPerMinute', restartAlways: true, labelKey: 'policies.settings.certMaxIssuancesPerMinute', tipKey: 'policies.settings.certMaxIssuancesPerMinuteTip', type: 'number', min: 1, max: 1000 },
      { path: 'certificates.onDemand.maxConcurrentIssuances', restartAlways: true, labelKey: 'policies.settings.certMaxConcurrentIssuances', tipKey: 'policies.settings.certMaxConcurrentIssuancesTip', type: 'number', min: 1, max: 64 },
      { path: 'certificates.onDemand.refusedCacheSeconds', restartAlways: true, labelKey: 'policies.settings.certRefusedCache', tipKey: 'policies.settings.certRefusedCacheTip', type: 'number', min: 0, max: 86400 },
      { path: 'certificates.onDemand.failureCacheSeconds', restartAlways: true, labelKey: 'policies.settings.certFailureCache', tipKey: 'policies.settings.certFailureCacheTip', type: 'number', min: 0, max: 86400 },
    ],
  },
  {
    // Internal CA (7.4.0): a private root and intermediate that issue for names an issuer rule sends to it.
    key: 'certificatesInternalCa',
    titleKey: 'policies.settings.certInternalCa',
    tipKey: 'policies.settings.certInternalCaTip',
    showWhen: hasCertificates,
    columns: 2,
    fields: [
      { path: 'certificates.internalCa.enable', restartAlways: true, labelKey: 'policies.settings.certInternalCaEnable', tipKey: 'policies.settings.certInternalCaEnableTip', type: 'toggle' },
      { path: 'certificates.internalCa.name', restartAlways: true, labelKey: 'policies.settings.certCaName', tipKey: 'policies.settings.certCaNameTip', type: 'text', placeholder: 'Switchboard Internal CA', maxLength: 60 },
      { path: 'certificates.internalCa.permittedNames', restartAlways: true, labelKey: 'policies.settings.certPermittedNames', tipKey: 'policies.settings.certPermittedNamesTip', type: 'list', placeholder: 'internal, corp.example.com, 10.0.0.0/8' },
      { path: 'certificates.internalCa.rootValidityDays', restartAlways: true, labelKey: 'policies.settings.certRootValidity', tipKey: 'policies.settings.certRootValidityTip', type: 'number', min: 365, max: 36500 },
      { path: 'certificates.internalCa.intermediateValidityDays', restartAlways: true, labelKey: 'policies.settings.certIntermediateValidity', tipKey: 'policies.settings.certIntermediateValidityTip', type: 'number', min: 7, max: 3650 },
      { path: 'certificates.internalCa.leafValidityDays', restartAlways: true, labelKey: 'policies.settings.certLeafValidity', tipKey: 'policies.settings.certLeafValidityTip', type: 'number', min: 1, max: 397 },
    ],
  },
  {
    // The store is created when the server starts, so every change needs a restart.
    key: 'sharedState',
    titleKey: 'policies.settings.sharedState',
    tipKey: 'policies.settings.sharedStateTip',
    fields: [
      {
        path: 'sharedState.store',
        restartAlways: true,
        labelKey: 'policies.settings.sharedStateStore',
        tipKey: 'policies.settings.sharedStateStoreTip',
        type: 'select',
        options: [
          { value: 'Memory', labelKey: 'policies.settings.sharedStateStoreMemory', tipKey: 'policies.settings.sharedStateStoreMemoryTip' },
          { value: 'PepperX', labelKey: 'policies.settings.sharedStateStorePepperX', tipKey: 'policies.settings.sharedStateStorePepperXTip' },
          { value: 'Redis', labelKey: 'policies.settings.sharedStateStoreRedis', tipKey: 'policies.settings.sharedStateStoreRedisTip' },
        ],
      },
      { path: 'sharedState.memoryMaxEntries', restartAlways: true, labelKey: 'policies.settings.sharedStateMemoryMaxEntries', tipKey: 'policies.settings.sharedStateMemoryMaxEntriesTip', type: 'number', min: 1000, max: 100000000 },
      { path: 'sharedState.pepperX.endpoint', restartAlways: true, labelKey: 'policies.settings.sharedStatePepperXEndpoint', tipKey: 'policies.settings.sharedStatePepperXEndpointTip', type: 'text', placeholder: 'localhost:6379' },
      { path: 'sharedState.pepperX.password', restartAlways: true, labelKey: 'policies.settings.sharedStatePepperXPassword', tipKey: 'policies.settings.sharedStatePepperXPasswordTip', type: 'password', secret: true },
      { path: 'sharedState.pepperX.database', restartAlways: true, labelKey: 'policies.settings.sharedStatePepperXDatabase', tipKey: 'policies.settings.sharedStatePepperXDatabaseTip', type: 'number', min: 0, max: 255 },
      { path: 'sharedState.pepperX.keyPrefix', restartAlways: true, labelKey: 'policies.settings.sharedStatePepperXKeyPrefix', tipKey: 'policies.settings.sharedStatePepperXKeyPrefixTip', type: 'text', placeholder: 'switchboard-state:' },
      { path: 'sharedState.pepperX.timeoutMs', restartAlways: true, labelKey: 'policies.settings.sharedStatePepperXTimeoutMs', tipKey: 'policies.settings.sharedStatePepperXTimeoutMsTip', type: 'number', min: 50, max: 60000 },
      { path: 'sharedState.redis.endpoint', restartAlways: true, labelKey: 'policies.settings.sharedStateRedisEndpoint', tipKey: 'policies.settings.sharedStateRedisEndpointTip', type: 'text', placeholder: 'localhost:6379' },
      { path: 'sharedState.redis.password', restartAlways: true, labelKey: 'policies.settings.sharedStateRedisPassword', tipKey: 'policies.settings.sharedStateRedisPasswordTip', type: 'password', secret: true },
      { path: 'sharedState.redis.database', restartAlways: true, labelKey: 'policies.settings.sharedStateRedisDatabase', tipKey: 'policies.settings.sharedStateRedisDatabaseTip', type: 'number', min: 0, max: 255 },
      { path: 'sharedState.redis.keyPrefix', restartAlways: true, labelKey: 'policies.settings.sharedStateRedisKeyPrefix', tipKey: 'policies.settings.sharedStateRedisKeyPrefixTip', type: 'text', placeholder: 'switchboard-state:' },
      { path: 'sharedState.redis.timeoutMs', restartAlways: true, labelKey: 'policies.settings.sharedStateRedisTimeoutMs', tipKey: 'policies.settings.sharedStateRedisTimeoutMsTip', type: 'number', min: 50, max: 60000 },
    ],
  },
  {
    // The hook buffer budget (7.2.0) is read when the server starts, so a change needs a restart.
    key: 'hookBuffers',
    titleKey: 'settings.sectionHookBuffers',
    tipKey: 'settings.sectionHookBuffersTip',
    fields: [
      { path: 'hookBuffers.maxTotalBytes', restartAlways: true, labelKey: 'settings.fieldHookBufferMaxTotal', tipKey: 'settings.fieldHookBufferMaxTotalTip', type: 'number', min: 0, max: MAX_HOOK_BUFFER_TOTAL_BYTES },
    ],
  },
  {
    key: 'telemetry',
    titleKey: 'settings.sectionTelemetry',
    tipKey: 'settings.sectionTelemetryTip',
    fields: [
      { path: 'telemetry.enable', labelKey: 'settings.fieldTelemetryEnable', tipKey: 'settings.fieldTelemetryEnableTip', type: 'toggle' },
      { path: 'telemetry.serviceName', labelKey: 'settings.fieldTelemetryServiceName', tipKey: 'settings.fieldTelemetryServiceNameTip', type: 'text', placeholder: 'switchboard' },
      { path: 'telemetry.grafanaUrl', labelKey: 'settings.fieldTelemetryGrafanaUrl', tipKey: 'settings.fieldTelemetryGrafanaUrlTip', type: 'text', placeholder: 'http://localhost:3001' },
      { path: 'telemetry.metrics.enable', labelKey: 'settings.fieldTelemetryMetricsEnable', tipKey: 'settings.fieldTelemetryMetricsEnableTip', type: 'toggle' },
      { path: 'telemetry.metrics.exportIntervalMs', labelKey: 'settings.fieldTelemetryExportInterval', tipKey: 'settings.fieldTelemetryExportIntervalTip', type: 'number', min: 1000, max: 300000 },
      // Native Prometheus scrape endpoint (7.4.0) on the management listener; independent of telemetry.enable.
      { path: 'telemetry.metrics.prometheus.enable', restartAlways: true, labelKey: 'settings.fieldTelemetryPrometheusEnable', tipKey: 'settings.fieldTelemetryPrometheusEnableTip', type: 'toggle' },
      { path: 'telemetry.metrics.prometheus.path', restartAlways: true, labelKey: 'settings.fieldTelemetryPrometheusPath', tipKey: 'settings.fieldTelemetryPrometheusPathTip', type: 'text', placeholder: '/metrics' },
      { path: 'telemetry.metrics.prometheus.requireAuthentication', labelKey: 'settings.fieldTelemetryPrometheusAuth', tipKey: 'settings.fieldTelemetryPrometheusAuthTip', type: 'toggle' },
      { path: 'telemetry.traces.enable', labelKey: 'settings.fieldTelemetryTracesEnable', tipKey: 'settings.fieldTelemetryTracesEnableTip', type: 'toggle' },
      { path: 'telemetry.traces.samplingRatio', labelKey: 'settings.fieldTelemetrySamplingRatio', tipKey: 'settings.fieldTelemetrySamplingRatioTip', type: 'number', min: 0, max: 1 },
      { path: 'telemetry.traces.propagateToOrigin', labelKey: 'settings.fieldTelemetryPropagate', tipKey: 'settings.fieldTelemetryPropagateTip', type: 'toggle' },
      { path: 'telemetry.logs.enable', labelKey: 'settings.fieldTelemetryLogsEnable', tipKey: 'settings.fieldTelemetryLogsEnableTip', type: 'toggle' },
      { path: 'telemetry.logs.minimumSeverity', labelKey: 'settings.fieldTelemetryLogSeverity', tipKey: 'settings.fieldTelemetryLogSeverityTip', type: 'number', min: 0, max: 7 },
      {
        path: 'telemetry.otlp.protocol',
        labelKey: 'settings.fieldTelemetryOtlpProtocol',
        tipKey: 'settings.fieldTelemetryOtlpProtocolTip',
        type: 'select',
        options: [
          { value: 'grpc', labelKey: 'settings.telemetryProtocolGrpc', tipKey: 'settings.telemetryProtocolGrpcTip' },
          { value: 'httpprotobuf', labelKey: 'settings.telemetryProtocolHttp', tipKey: 'settings.telemetryProtocolHttpTip' },
        ],
      },
      { path: 'telemetry.otlp.endpoint', labelKey: 'settings.fieldTelemetryOtlpEndpoint', tipKey: 'settings.fieldTelemetryOtlpEndpointTip', type: 'text', placeholder: 'http://localhost:4317' },
      { path: 'telemetry.otlp.timeoutMs', labelKey: 'settings.fieldTelemetryOtlpTimeout', tipKey: 'settings.fieldTelemetryOtlpTimeoutTip', type: 'number', min: 1000, max: 120000 },
      { path: 'telemetry.otlp.headers', labelKey: 'settings.fieldTelemetryOtlpHeaders', tipKey: 'settings.fieldTelemetryOtlpHeadersTip', type: 'password', secret: true },
    ],
  },
];

// v6 runtime-editable settings with dedicated editors (rendered after SECTIONS).
const POLICY_SECTIONS = [
  { key: 'forwarding', path: 'forwarding', titleKey: 'policies.settings.forwarding', tipKey: 'policies.settings.forwardingTip' },
  { key: 'cors', path: 'cors', titleKey: 'policies.settings.cors', tipKey: 'policies.settings.corsTip' },
  { key: 'errorResponses', path: 'errorResponses', titleKey: 'policies.settings.errorResponses', tipKey: 'policies.settings.errorResponsesTip' },
  { key: 'affinity', path: 'affinityCookieSecret', titleKey: 'policies.settings.affinitySecret', tipKey: 'policies.settings.affinitySecretTip' },
  // 7.4.0: request history redaction rules and hash key (RequestHistory.Redaction).
  { key: 'historyRedaction', path: 'requestHistory.redaction', titleKey: 'policies.redaction.title', tipKey: 'policies.redaction.titleTip' },
];

// Gateway listeners are edited as one subtree; they are read at startup, so any change needs a restart (D13).
const LISTENERS_FIELD = { path: 'listeners', restartAlways: true };

// Every scalar field across all sections plus the v6 policy subtrees, flattened for change detection.
// Global blocked headers are a collection of their own (GET /headers, the Blocked Headers page); the
// settings document does not carry them, and any value it does carry round-trips untouched.
const ALL_FIELDS = [
  ...SECTIONS.flatMap((s) => s.fields),
  ...POLICY_SECTIONS.map((s) => ({ path: s.path })),
  LISTENERS_FIELD,
];

// ---- nested path helpers -------------------------------------------------
function getPath(obj, path) {
  return path.split('.').reduce((o, k) => (o == null ? undefined : o[k]), obj);
}

function setPath(obj, path, value) {
  const keys = path.split('.');
  const clone = structuredClone(obj);
  let cur = clone;
  for (let i = 0; i < keys.length - 1; i++) {
    const k = keys[i];
    if (cur[k] == null || typeof cur[k] !== 'object') cur[k] = {};
    cur = cur[k];
  }
  cur[keys[keys.length - 1]] = value;
  return clone;
}

// Deep-ish equality good enough for scalars and the string[] blocked-headers list.
function valuesEqual(a, b) {
  if (a === b) return true;
  return JSON.stringify(a ?? null) === JSON.stringify(b ?? null);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function SettingsView() {
  const { apiClient, isAdmin } = useAuth();
  const { showSuccess, showError } = useApp();
  const { t } = useTranslation();
  const navigate = useNavigate();

  const [draft, setDraft] = useState(null); // full settings tree (with edits)
  const [original, setOriginal] = useState(null); // pristine snapshot for diffing
  const [restartSet, setRestartSet] = useState(() => new Set());

  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);

  const [validationErrors, setValidationErrors] = useState([]);
  const [listenerIssues, setListenerIssues] = useState([]);
  // Each listener's ID as loaded, so a changed ID is sent as a rename (ListenerRenames).
  const [loadedListenerIds, setLoadedListenerIds] = useState({ http: [], tcp: [] });
  // A save with renames waits here for confirmation: [{ from, to, endpoints, tcpEndpoints }].
  const [renamePlan, setRenamePlan] = useState(null);
  // What each rename in the form would update and what would refuse it, from the server, by renameKey(from, to).
  const [renamePreviews, setRenamePreviews] = useState({});
  const [serverError, setServerError] = useState(null);
  const [jsonOpen, setJsonOpen] = useState(false);

  // AN-70: the storage figures shown under the retention fields; null when the server has no storage route.
  const [storage, setStorage] = useState(null);

  const [confirmRestart, setConfirmRestart] = useState(false);
  const [restarting, setRestarting] = useState(false);
  const [restartPending, setRestartPending] = useState(false);

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // Storage is read beside the settings and never blocks the page: a failure (or an older server) leaves it out.
  const loadStorage = useCallback(() => {
    Promise.resolve()
      .then(() => apiClient.getAnalyticsStorage())
      .then(
        (data) => {
          if (mounted.current) setStorage(data ?? null);
        },
        () => {}
      );
  }, [apiClient]);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    loadStorage();
    try {
      const data = await apiClient.getSettings();
      const set = new Set(
        (Array.isArray(data?.restartRequiredSettings) ? data.restartRequiredSettings : []).map((p) =>
          String(p).toLowerCase()
        )
      );
      // Every Certificates member present, so the editor and the change check see the same tree.
      if (isPlainObject(data?.certificates)) data.certificates = normalizeCertificateSettings(data.certificates);
      setDraft(data);
      setOriginal(structuredClone(data));
      setRestartSet(set);
      setListenerIssues([]);
      setLoadedListenerIds(listenerIds(data?.listeners));
    } catch (err) {
      setError(err.message || t('settings.loadError'));
    } finally {
      setLoading(false);
    }
  }, [apiClient, t, loadStorage]);

  // Each rename typed in the listener form is previewed (GET /listeners/{id}/references?to=), so its hint can say
  // what a save updates or why the save would refuse it. Listener IDs never contain ">" or "|".
  const pendingRenameKeys = draft
    ? listenerRenames(draft.listeners, loadedListenerIds)
        .map((r) => renameKey(r.from, r.to))
        .join('|')
    : '';
  useEffect(() => {
    if (!pendingRenameKeys) return undefined;
    let cancelled = false;
    const timer = setTimeout(async () => {
      for (const key of pendingRenameKeys.split('|')) {
        const [from, to] = key.split('>');
        try {
          const refs = await apiClient.getListenerReferences(from, to);
          if (cancelled || !mounted.current) return;
          setRenamePreviews((previews) => ({ ...previews, [key]: refs }));
        } catch {
          // Without a preview the hint stays general; the save checks again.
        }
      }
    }, 400);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [pendingRenameKeys, apiClient]);

  useEffect(() => {
    load();
  }, [load]);

  // A tip on the Analytics page links to its field (#setting-analytics-captureClients).
  useScrollToHash(!loading && Boolean(draft));

  // The lowercased camelCase path is compared against the lowercased server metadata.
  const isRestartRequired = useCallback(
    (dottedCamelPath) => restartSet.has(String(dottedCamelPath).toLowerCase()),
    [restartSet]
  );
  const fieldNeedsRestart = useCallback(
    (f) => !!f.restartAlways || isRestartRequired(f.restartPath || f.path),
    [isRestartRequired]
  );

  const updateField = useCallback((path, value) => {
    setDraft((prev) => (prev ? setPath(prev, path, value) : prev));
  }, []);

  const listenerErrorsByField = useMemo(() => issuesByField(listenerIssues), [listenerIssues]);

  const dirty = useMemo(() => {
    if (!draft || !original) return false;
    return ALL_FIELDS.some((f) => !valuesEqual(getPath(draft, f.path), getPath(original, f.path)));
  }, [draft, original]);

  // ---- save ----
  const handleSave = async () => {
    if (!isAdmin || !draft) return;

    // Listener problems are shown at their fields and listed with the rest; the server checks the same rules again.
    const listenerProblems = validateListeners(
      draft.listeners,
      draft.management,
      original?.listeners,
      loadedListenerIds
    );
    const jsonProblems = ALL_FIELDS.filter((f) => f.type === 'json' && unfinishedText(getPath(draft, f.path)) !== null).map(
      (f) => `${t(f.labelKey)}: ${t('apiDocs.notObject')}`
    );
    const problems = [...validateGlobalPolicies(draft, t), ...jsonProblems, ...issueSummaries(listenerProblems, t)];
    setListenerIssues(listenerProblems);
    setValidationErrors(problems);
    setServerError(null);
    if (problems.length > 0) return;

    // A renamed listener: the endpoints that name it (database and settings-file ones) are renamed with it. Their
    // counts are shown before saving, and a rename the server would refuse (409) stops the save here.
    const renames = listenerRenames(draft.listeners, loadedListenerIds);
    if (renames.length === 0) {
      await save([]);
      return;
    }
    setSaving(true);
    try {
      const plan = [];
      const blocked = [];
      for (const rename of renames) {
        const refs = await apiClient.getListenerReferences(rename.from, rename.to);
        const reasons = renameConflicts(refs);
        if (reasons.length > 0) {
          blocked.push(
            t('settings.listenerEditor.renameBlocked', { from: rename.from, to: rename.to, reason: reasons.join(' ') })
          );
        }
        plan.push({ ...rename, ...renameCounts(refs) });
      }
      if (!mounted.current) return;
      if (blocked.length > 0) {
        setValidationErrors(blocked);
        return;
      }
      setRenamePlan(plan);
    } catch (err) {
      if (mounted.current) setServerError(err.message || t('settings.saveError'));
    } finally {
      if (mounted.current) setSaving(false);
    }
  };

  const confirmRenames = async () => {
    const plan = renamePlan || [];
    setRenamePlan(null);
    await save(plan.map(({ from, to }) => ({ from, to })));
  };

  const save = async (renames) => {
    // Count changed fields that require a restart to take effect.
    const changedRestart = ALL_FIELDS.filter(
      (f) => !valuesEqual(getPath(draft, f.path), getPath(original, f.path)) && fieldNeedsRestart(f)
    ).length;

    const payload = buildSettingsPayload(draft, META_KEYS);
    if (renames.length > 0) payload.listenerRenames = renames;

    setSaving(true);
    try {
      const result = await apiClient.updateSettings(payload);
      if (changedRestart > 0) {
        showSuccess(t('settings.savedRestart', { count: changedRestart }));
        setRestartPending(true);
      } else {
        showSuccess(t('settings.savedLive'));
      }
      (Array.isArray(result?.listenerRenames) ? result.listenerRenames : []).forEach((r) =>
        showSuccess(
          t('settings.listenerEditor.renamedSaved', {
            from: r.from,
            to: r.to,
            endpoints: r.endpointsUpdated ?? 0,
            tcpEndpoints: r.tcpEndpointsUpdated ?? 0,
          })
        )
      );
      await load();
    } catch (err) {
      // A rejected listener change lists each problem with its field, so it is shown in the form like a local one.
      const rejected = issuesFromError(err, draft.listeners);
      // An application that embeds Switchboard without a settings file refuses every save; say why in the
      // dashboard's language instead of showing the server's English description.
      const fileDisabled = err?.body?.error === 'SettingsFileDisabled';
      const reason = fileDisabled ? t('settings.settingsFileDisabled') : err.message || '';
      if (mounted.current && rejected.length > 0) {
        setListenerIssues(rejected);
        setValidationErrors(issueSummaries(rejected, t));
      } else if (mounted.current) {
        setServerError(reason || t('settings.saveError'));
      }
      showError(t('settings.saveError') + ': ' + reason);
    } finally {
      if (mounted.current) setSaving(false);
    }
  };

  // ---- restart ----
  const doRestart = async () => {
    setConfirmRestart(false);
    setRestarting(true);
    try {
      // The server accepts (202) then drops the connection as it exits, so a
      // rejection here is expected and not an error.
      await apiClient.restartServer();
    } catch {
      /* expected: connection dropped as the server exits */
    }

    // Poll health until the server comes back (~60s budget).
    const deadline = Date.now() + 60000;
    let backOnline = false;
    // Give the process a moment to actually go down before polling.
    await sleep(2000);
    while (Date.now() < deadline && mounted.current) {
      try {
        await apiClient.getHealth();
        backOnline = true;
        break;
      } catch {
        await sleep(2000);
      }
    }

    if (!mounted.current) return;
    setRestarting(false);
    if (backOnline) {
      setRestartPending(false);
      showSuccess(t('settings.savedLive'));
      await load();
    } else {
      showError(t('settings.restartTimeout'));
    }
  };

  // ---- render ----
  if (loading) {
    return (
      <div className="view">
        <PageHeader title={t('settings.title')} subtitle={t('settings.subtitle')} />
        <div className="view-loading">
          <div className="spinner" />
          <p>{t('common.loading')}</p>
        </div>
      </div>
    );
  }

  if (error || !draft) {
    return (
      <div className="view">
        <PageHeader title={t('settings.title')} subtitle={t('settings.subtitle')} />
        <ErrorBanner message={error || t('settings.loadError')} onRetry={load} />
      </div>
    );
  }

  return (
    <div className="view settings-view">
      <PageHeader
        title={t('settings.title')}
        subtitle={t('settings.subtitle')}
        actions={
          <div className="settings-header-actions">
            <button type="button" className="btn btn-secondary" title={t('settings.viewJsonTip')} onClick={() => setJsonOpen(true)}>
              <Icons.Code size={16} />
              {t('common.viewJson')}
            </button>
            {isAdmin && (
              <button
                type="button"
                className="btn btn-danger"
                title={t('settings.restartTip')}
                onClick={() => setConfirmRestart(true)}
                disabled={restarting}
              >
                <Icons.Power size={16} />
                {t('settings.restart')}
              </button>
            )}
          </div>
        }
      />

      {!isAdmin && (
        <div className="settings-notice" role="note" title={t('settings.readOnlyTip')}>
          {t('settings.readOnly')}
        </div>
      )}

      {restartPending && (
        <div className="settings-pending" role="status" title={t('settings.restartPendingTip')}>
          <div className="settings-pending__text">
            <strong>{t('settings.restartPending')}</strong>
            <span>{t('settings.restartPendingBody')}</span>
          </div>
          {isAdmin && (
            <button
              type="button"
              className="btn btn-danger btn-sm"
              title={t('settings.restartTip')}
              onClick={() => setConfirmRestart(true)}
              disabled={restarting}
            >
              <Icons.Power size={15} />
              {t('settings.restart')}
            </button>
          )}
        </div>
      )}

      <div className="settings-sections">
        {/* Readiness of this instance, with drain and undrain; acts on the running server, not the draft. */}
        <SettingsSection id="instancePanel" title={t('settings.instance.title')} tip={t('settings.instance.titleTip')}>
          <InstancePanel apiClient={apiClient} canDrain={isAdmin} />
        </SettingsSection>

        {SECTIONS.filter((section) => !section.showWhen || section.showWhen(draft)).map((section) => (
          <SettingsSection key={section.key} id={section.key} title={t(section.titleKey)} tip={t(section.tipKey)}>
            <div className={section.columns === 2 ? 'settings-fields settings-fields--two' : 'settings-fields'}>
              {section.fields.filter((field) => !field.showWhen || field.showWhen(draft)).map((field) => (
                <SettingField
                  key={field.path}
                  field={field}
                  value={getPath(draft, field.path)}
                  restartRequired={fieldNeedsRestart(field)}
                  readOnly={!isAdmin}
                  onChange={(v) => updateField(field.path, v)}
                  storage={STORAGE_SETTING_PATHS.includes(field.path) ? storage : null}
                  t={t}
                />
              ))}
            </div>
            {section.key === 'shutdown' && <StopGraceHint shutdown={draft.shutdown} t={t} />}
            {section.key === 'sharedState' && <HostStoreNote settings={original} t={t} />}
            {section.key === 'certificatesOnDemand' && <OnDemandGateHint certificates={draft.certificates} t={t} />}
            {section.key === 'certificates' && (
              <p className="form-hint" role="note" title={t('policies.settings.certViewTip')}>
                {t('policies.settings.certView')}{' '}
                <button type="button" className="btn btn-secondary btn-sm" onClick={() => navigate('/dashboard/certificates')} title={t('policies.settings.certViewTip')}>
                  {t('policies.settings.certOpenView')}
                </button>
              </p>
            )}
          </SettingsSection>
        ))}

        {/* v7 gateway listeners: read at startup, so saved changes take effect after a restart. */}
        <SettingsSection
          id="listeners"
          title={t('settings.sectionListeners')}
          tip={t('settings.sectionListenersTip')}
          right={
            <Badge tone="warning" title={t('settings.restartRequiredTip')}>
              {t('settings.restartRequired')}
            </Badge>
          }
        >
          <ListenersEditor
            value={draft.listeners}
            original={original?.listeners}
            originalIds={loadedListenerIds}
            renamePreviews={renamePreviews}
            readOnly={!isAdmin}
            errors={listenerErrorsByField}
            onChange={(v, ids) => {
              updateField('listeners', v);
              if (ids) setLoadedListenerIds(ids);
            }}
          />
        </SettingsSection>

        {/* v6 runtime-editable policy settings */}
        {POLICY_SECTIONS.map((section) => (
          <SettingsSection
            key={section.key}
            id={section.key}
            title={t(section.titleKey)}
            tip={t(section.tipKey)}
            right={
              <span className="settings-field__live" title={t('settings.appliesLiveTip')}>
                {t('settings.appliesLive')}
              </span>
            }
          >
            {section.key === 'forwarding' && (
              <ForwardingSettingsEditor
                value={draft.forwarding}
                readOnly={!isAdmin}
                onChange={(v) => updateField('forwarding', v)}
              />
            )}
            {section.key === 'cors' && (
              <GlobalCorsEditor value={draft.cors} readOnly={!isAdmin} onChange={(v) => updateField('cors', v)} />
            )}
            {section.key === 'errorResponses' && (
              <ErrorResponsesEditor
                value={draft.errorResponses}
                readOnly={!isAdmin}
                onChange={(v) => updateField('errorResponses', v)}
              />
            )}
            {section.key === 'affinity' && (
              <AffinitySecretEditor
                value={draft.affinityCookieSecret ?? null}
                originalValue={original?.affinityCookieSecret ?? null}
                readOnly={!isAdmin}
                onChange={(v) => updateField('affinityCookieSecret', v)}
              />
            )}
            {section.key === 'historyRedaction' && (
              <HistoryRedactionEditor
                value={draft.requestHistory?.redaction ?? null}
                originalHashKey={original?.requestHistory?.redaction?.hashKey ?? null}
                readOnly={!isAdmin}
                onChange={(v) => updateField('requestHistory.redaction', v)}
              />
            )}
          </SettingsSection>
        ))}

        {/* Response cache statistics and purging act on the running server, not on the settings draft. */}
        <SettingsSection
          id="responseCachePanel"
          title={t('policies.cachePanel.title')}
          tip={t('policies.cachePanel.titleTip')}
        >
          <ResponseCachePanel apiClient={apiClient} canPurge={isAdmin} />
        </SettingsSection>

        {/* Automatic TLS status and renewing act on the running server, not on the settings draft. */}
        <SettingsSection id="acmePanel" title={t('policies.acmePanel.title')} tip={t('policies.acmePanel.titleTip')}>
          <AcmePanel apiClient={apiClient} canRenew={isAdmin} />
        </SettingsSection>

        {/* Blocked headers live on their own paged page. */}
        <SettingsSection
          id="blockedHeaders"
          title={t('settings.sectionBlockedHeaders')}
          tip={t('settings.sectionBlockedHeadersTip')}
        >
          <p className="settings-note">{t('settings.blockedHeadersMoved')}</p>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => navigate('/dashboard/blocked-headers')}
            title={t('settings.openBlockedHeadersTip')}
          >
            <Icons.Shield size={16} />
            {t('settings.openBlockedHeaders')}
          </button>
        </SettingsSection>
      </div>

      <ValidationList title={t('policies.validationTitle')} errors={validationErrors} />
      {serverError && <ValidationList title={t('policies.serverError')} errors={[serverError]} />}

      {/* Sticky save footer */}
      <div className="settings-footer">
        {dirty && isAdmin && (
          <span className="settings-footer__dirty" title={t('settings.unsavedTip')}>
            {t('settings.unsaved')}
          </span>
        )}
        <button
          type="button"
          className="btn btn-primary"
          title={isAdmin ? t('settings.saveTip') : t('settings.readOnly')}
          onClick={handleSave}
          disabled={!isAdmin || saving || !dirty}
        >
          {saving ? t('common.saving') : t('common.save')}
        </button>
      </div>

      {jsonOpen && (
        <JsonViewerModal open onClose={() => setJsonOpen(false)} data={draft} title={t('settings.title')} />
      )}

      <ConfirmModal
        open={!!renamePlan}
        onCancel={() => setRenamePlan(null)}
        onConfirm={confirmRenames}
        title={t('settings.listenerEditor.renameConfirmTitle')}
        message={
          <>
            <ul className="settings-rename-list">
              {(renamePlan || []).map((r) => (
                <li key={`${r.from}-${r.to}`}>
                  {t('settings.listenerEditor.renameConfirmItem', {
                    from: r.from,
                    to: r.to,
                    endpoints: r.endpoints,
                    tcpEndpoints: r.tcpEndpoints,
                  })}
                </li>
              ))}
            </ul>
            <p>{t('settings.listenerEditor.renameConfirmBody')}</p>
          </>
        }
        variant="warning"
        confirmLabel={t('settings.listenerEditor.renameConfirm')}
        confirmTip={t('settings.listenerEditor.renameConfirmTip')}
      />

      <ConfirmModal
        open={confirmRestart}
        onCancel={() => setConfirmRestart(false)}
        onConfirm={doRestart}
        title={t('settings.restartConfirmTitle')}
        message={t('settings.restartConfirmBody')}
        variant="danger"
        confirmLabel={t('settings.restart')}
      />

      {restarting && (
        <div className="settings-restart-overlay" role="alert" aria-live="assertive">
          <div className="settings-restart-overlay__card">
            <div className="spinner" />
            <p>{t('settings.restarting')}</p>
          </div>
        </div>
      )}
    </div>
  );
}

// ---------------------------------------------------------------------------
// With a readiness grace period, a process manager must allow grace plus drain time before it kills the
// process: Docker Compose `stop_grace_period`, Kubernetes `terminationGracePeriodSeconds`.
export function stopGraceSeconds(shutdown) {
  const grace = Number(shutdown?.readinessGraceMs) || 0;
  const drain = shutdown?.drainTimeoutMs == null ? 10000 : Number(shutdown.drainTimeoutMs) || 0;
  return Math.ceil((Math.max(0, grace) + Math.max(0, drain)) / 1000);
}

function StopGraceHint({ shutdown, t }) {
  if (!(Number(shutdown?.readinessGraceMs) > 0)) return null;
  const seconds = stopGraceSeconds(shutdown);
  return (
    <p className="form-hint" role="note" title={t('settings.stopGraceHintTip')}>
      {t('settings.stopGraceHint', { seconds })}
    </p>
  );
}

StopGraceHint.propTypes = {
  shutdown: PropTypes.object,
  t: PropTypes.func.isRequired,
};

// 7.2.0: when the host application supplies the shared state store (or the learned affinity store), the server
// reports it as host:<Name>; the SharedState fields above are stored but do not apply to this instance.
function HostStoreNote({ settings, t }) {
  const store = settings?.sharedStateStoreInUse;
  const affinity = settings?.learnedAffinityStoreInUse;
  if (!store && !affinity) return null;
  return (
    <div className="form-hint" role="note" data-testid="host-store-note">
      {store && (
        <p title={t('policies.settings.sharedStateHostStoreTip')}>
          {t('policies.settings.sharedStateHostStore', { name: store })}
        </p>
      )}
      {affinity && affinity !== store && (
        <p title={t('policies.settings.sharedStateHostAffinityStoreTip')}>
          {t('policies.settings.sharedStateHostAffinityStore', { name: affinity })}
        </p>
      )}
      {settings?.restartRequiredNote && <p title={t('policies.settings.sharedStateHostNoteTip')}>{settings.restartRequiredNote}</p>}
    </div>
  );
}

HostStoreNote.propTypes = {
  settings: PropTypes.object,
  t: PropTypes.func.isRequired,
};

// On-demand TLS without allowed names or an ask URL issues only for names an issuer rule sends to the internal CA.
function OnDemandGateHint({ certificates, t }) {
  const state = onDemandGateState(certificates);
  if (!state) return null;
  return (
    <p className="form-hint settings-cert-hint" role="note" title={t('policies.settings.certUngatedTip')}>
      {state === 'ungated' ? t('policies.settings.certUngated') : t('policies.settings.certUngatedNothing')}
    </p>
  );
}

OnDemandGateHint.propTypes = {
  certificates: PropTypes.object,
  t: PropTypes.func.isRequired,
};

// Certificates.IssuerRules: pattern and issuer rows, first match wins.
function IssuerRulesInput({ id, value, readOnly, onChange, t }) {
  const rules = Array.isArray(value) ? value : [];
  const update = (index, patch) => onChange(rules.map((r, i) => (i === index ? { ...r, ...patch } : r)));
  const remove = (index) => onChange(rules.filter((_, i) => i !== index));
  const move = (index, delta) => {
    const next = rules.slice();
    const [rule] = next.splice(index, 1);
    next.splice(index + delta, 0, rule);
    onChange(next);
  };
  return (
    <div className="settings-rules" id={id}>
      {rules.length === 0 && <p className="settings-rules__empty">{t('policies.settings.certRulesEmpty')}</p>}
      {rules.map((rule, index) => (
        <div className="settings-rules__row" key={index}>
          <span className="settings-rules__index" title={t('policies.settings.certRuleOrderTip')}>
            {index + 1}
          </span>
          <input
            type="text"
            className="form-input"
            value={rule?.pattern ?? ''}
            placeholder="*.internal"
            aria-label={t('policies.settings.certRulePattern', { index: index + 1 })}
            title={t('policies.settings.certRulePatternTip')}
            disabled={readOnly}
            onChange={(e) => update(index, { pattern: e.target.value })}
          />
          <select
            className="form-input settings-rules__issuer"
            value={rule?.issuer ?? 'Internal'}
            aria-label={t('policies.settings.certRuleIssuer', { index: index + 1 })}
            title={t('policies.settings.certRuleIssuerTip')}
            disabled={readOnly}
            onChange={(e) => update(index, { issuer: e.target.value })}
          >
            <option value="Acme">{t('policies.settings.certIssuerAcme')}</option>
            <option value="Internal">{t('policies.settings.certIssuerInternal')}</option>
          </select>
          {!readOnly && (
            <span className="settings-rules__actions">
              <button
                type="button"
                className="btn btn-secondary btn-sm"
                aria-label={t('policies.settings.certRuleUp', { index: index + 1 })}
                title={t('policies.settings.certRuleUpTip')}
                disabled={index === 0}
                onClick={() => move(index, -1)}
              >
                <Icons.ChevronUp size={14} />
              </button>
              <button
                type="button"
                className="btn btn-secondary btn-sm"
                aria-label={t('policies.settings.certRuleDown', { index: index + 1 })}
                title={t('policies.settings.certRuleDownTip')}
                disabled={index === rules.length - 1}
                onClick={() => move(index, 1)}
              >
                <Icons.ChevronDown size={14} />
              </button>
              <button
                type="button"
                className="btn btn-secondary btn-sm"
                aria-label={t('policies.settings.certRuleRemove', { index: index + 1 })}
                title={t('policies.settings.certRuleRemoveTip')}
                onClick={() => remove(index)}
              >
                <Icons.Trash size={14} />
              </button>
            </span>
          )}
        </div>
      ))}
      {!readOnly && (
        <div>
          <button
            type="button"
            className="btn btn-secondary btn-sm"
            title={t('policies.settings.certRuleAddTip')}
            onClick={() => onChange([...rules, defaultIssuerRule()])}
          >
            <Icons.Plus size={14} />
            {t('policies.settings.certRuleAdd')}
          </button>
        </div>
      )}
    </div>
  );
}

IssuerRulesInput.propTypes = {
  id: PropTypes.string.isRequired,
  value: PropTypes.array,
  readOnly: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
  t: PropTypes.func.isRequired,
};

// ---------------------------------------------------------------------------
// Always-visible settings group: a heading (with an optional right-aligned annotation) above its body.
function SettingsSection({ id, title, tip, right, children }) {
  const headingId = `settings-section-${id}`;
  return (
    <section className="settings-section" aria-labelledby={headingId}>
      <div className="settings-section__header">
        <h2 id={headingId} className="settings-section__title" title={tip}>
          {title}
        </h2>
        {right && <div className="settings-section__right">{right}</div>}
      </div>
      <div className="settings-section__body">{children}</div>
    </section>
  );
}

SettingsSection.propTypes = {
  id: PropTypes.string.isRequired,
  title: PropTypes.node.isRequired,
  tip: PropTypes.string,
  right: PropTypes.node,
  children: PropTypes.node,
};

// ---------------------------------------------------------------------------
// A single labeled setting row with its restart-required / applies-live annotation.
function SettingField({ field, value, restartRequired, readOnly, onChange, storage = null, t }) {
  const id = useId();
  const storageNote = storage ? <StorageEffectNote storage={storage} path={field.path} value={value} t={t} /> : null;
  const { type } = field;
  const isSecret = !!field.secret;
  const tip = field.tipKey ? t(field.tipKey) : undefined;

  // Secrets arrive masked; show an empty control with a "set" placeholder until the
  // user types a replacement. Restoring to empty means "keep stored value".
  const secretUntouched = isSecret && value === SECRET_MASK;

  const annotation = restartRequired ? (
    <Badge tone="warning" title={t('settings.restartRequiredTip')}>
      {t('settings.restartRequired')}
    </Badge>
  ) : (
    <span className="settings-field__live" title={t('settings.appliesLiveTip')}>
      {t('settings.appliesLive')}
    </span>
  );

  const labelRow = (
    <div className="settings-field__labelrow">
      <label className="form-label" htmlFor={id} title={tip}>
        {t(field.labelKey)}
      </label>
      {annotation}
    </div>
  );

  if (type === 'toggle') {
    return (
      <div className="settings-field settings-field--toggle" id={settingAnchor(field.path)}>
        <div className="settings-field__labelrow">
          <label className="settings-toggle" title={tip}>
            <input
              id={id}
              type="checkbox"
              checked={!!value}
              onChange={(e) => onChange(e.target.checked)}
              disabled={readOnly}
              title={tip}
            />
            <span className="settings-toggle__track" aria-hidden="true">
              <span className="settings-toggle__thumb" />
            </span>
            <span className="settings-toggle__label">{t(field.labelKey)}</span>
          </label>
          {annotation}
        </div>
        {storageNote}
      </div>
    );
  }

  let control;
  if (type === 'select') {
    control = (
      <select
        id={id}
        className="form-input"
        value={value ?? ''}
        onChange={(e) => onChange(e.target.value)}
        disabled={readOnly}
        title={tip}
      >
        {field.options.map((opt) => (
          <option key={opt.value} value={opt.value} title={opt.tipKey ? t(opt.tipKey) : undefined}>
            {t(opt.labelKey)}
          </option>
        ))}
      </select>
    );
  } else if (type === 'number') {
    control = (
      <input
        id={id}
        type="number"
        className="form-input"
        value={value ?? ''}
        min={field.min}
        max={field.max}
        title={tip}
        onChange={(e) => {
          const v = e.target.value;
          if (v === '') return onChange(0);
          const n = Number(v);
          onChange(Number.isNaN(n) ? 0 : n);
        }}
        disabled={readOnly}
      />
    );
  } else if (type === 'issuerRules') {
    control = <IssuerRulesInput id={id} value={value} readOnly={readOnly} onChange={onChange} t={t} />;
  } else if (type === 'json') {
    control = <JsonField id={id} value={value} readOnly={readOnly} objectOnly rows={12} tip={tip} onChange={(v) => onChange(v ?? {})} />;
  } else if (type === 'list') {
    control = <ListInput id={id} value={value} placeholder={field.placeholder} readOnly={readOnly} tip={tip} onChange={onChange} />;
  } else if (type === 'password') {
    control = (
      <input
        id={id}
        type="password"
        className="form-input"
        autoComplete="new-password"
        value={secretUntouched ? '' : value ?? ''}
        title={tip}
        placeholder={isSecret ? t('settings.secretSet') : undefined}
        onChange={(e) => onChange(e.target.value === '' ? SECRET_MASK : e.target.value)}
        disabled={readOnly}
      />
    );
  } else {
    control = (
      <input
        id={id}
        type="text"
        className="form-input"
        value={value ?? ''}
        placeholder={field.placeholder}
        maxLength={field.maxLength}
        onChange={(e) => onChange(e.target.value)}
        disabled={readOnly}
        title={tip}
      />
    );
  }

  return (
    <div className={field.wide ? 'settings-field settings-field--wide' : 'settings-field'} id={settingAnchor(field.path)}>
      {labelRow}
      {control}
      {storageNote}
    </div>
  );
}

/**
 * Under a retention, CaptureClients, or MaxSeries field (AN-70): what the setting's data takes now, from
 * `GET /analytics/storage` ("Editing a setting" in ANALYTICS.md), and a note when the edited value keeps history
 * until deleted with no row cap. No growth forecast is shown (UT-15).
 */
function StorageEffectNote({ storage, path, value, t }) {
  const fmt = useFormatters();
  const effect = storageEffect(storage, path, value);
  if (!effect) return null;
  return (
    <p className="settings-storage" title={t('storage.settings.tip')} data-testid={`storage-effect-${path}`}>
      {t('storage.settings.now', { current: fmt.bytes(effect.current) })}
      {effect.unbounded ? (
        <>
          {' '}
          <span className="settings-storage__delta--more">{t('storage.settings.unbounded')}</span>
        </>
      ) : null}
    </p>
  );
}

StorageEffectNote.propTypes = {
  storage: PropTypes.object.isRequired,
  path: PropTypes.string.isRequired,
  value: PropTypes.any,
  t: PropTypes.func.isRequired,
};

// A list of strings edited as text separated by commas or spaces. The text is kept as typed, so separators
// do not vanish mid-word; the parsed list is what changes in the draft.
const splitList = (text) =>
  String(text ?? '')
    .split(/[\s,]+/)
    .map((x) => x.trim())
    .filter((x) => x !== '');

function ListInput({ id, value, placeholder, readOnly, tip, onChange }) {
  const list = Array.isArray(value) ? value : [];
  const [text, setText] = useState(() => list.join(', '));
  // Follow outside changes (load, discard) when they differ from what the text means.
  useEffect(() => {
    if (!valuesEqual(splitList(text), list)) setText(list.join(', '));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [JSON.stringify(list)]);
  return (
    <input
      id={id}
      type="text"
      className="form-input"
      value={text}
      placeholder={placeholder}
      title={tip}
      disabled={readOnly}
      onChange={(e) => {
        setText(e.target.value);
        onChange(splitList(e.target.value));
      }}
    />
  );
}

ListInput.propTypes = {
  id: PropTypes.string.isRequired,
  value: PropTypes.arrayOf(PropTypes.string),
  placeholder: PropTypes.string,
  readOnly: PropTypes.bool,
  tip: PropTypes.string,
  onChange: PropTypes.func.isRequired,
};

SettingField.propTypes = {
  storage: PropTypes.object,
  field: PropTypes.shape({
    path: PropTypes.string.isRequired,
    labelKey: PropTypes.string,
    tipKey: PropTypes.string,
    type: PropTypes.string.isRequired,
    options: PropTypes.array,
    placeholder: PropTypes.string,
    min: PropTypes.number,
    max: PropTypes.number,
    maxLength: PropTypes.number,
    wide: PropTypes.bool,
    secret: PropTypes.bool,
    restartPath: PropTypes.string,
    restartAlways: PropTypes.bool,
  }).isRequired,
  value: PropTypes.any,
  restartRequired: PropTypes.bool,
  readOnly: PropTypes.bool,
  onChange: PropTypes.func.isRequired,
  t: PropTypes.func.isRequired,
};

export default SettingsView;
