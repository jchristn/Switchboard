import { createElement, useEffect, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Icons, CopyButton, ActionMenu, Tooltip } from '../ui';
import { ChangePasswordModal } from '../ChangePassword';
import LanguageSelector from './LanguageSelector';
import { useApp } from '../../context/AppContext';
import { useAuth } from '../../context/AuthContext';
import { metaForPath } from './navConfig';
import { INSTANCE_STATE_EVENT } from '../views/InstancePanel';
import './Topbar.css';

const GITHUB_URL = 'https://github.com/jchristn/switchboard';
const DISCORD_URL = 'https://discord.gg/tRAN8HgvK5';

// The badge's label and tooltip keys per health state; anything else is still checking.
const HEALTH_TEXT = {
  healthy: ['topbar.healthy', 'topbar.healthyTip'],
  draining: ['topbar.draining', 'topbar.drainingTip'],
  unreachable: ['topbar.unreachable', 'topbar.unreachableTip'],
};

// The width at which Topbar.css hides the GitHub and Discord links; below it they are items in the user menu.
const PHONE_QUERY = '(max-width: 560px)';

/** Whether the viewport matches PHONE_QUERY, kept current as it is resized. */
function usePhoneWidth() {
  const [phone, setPhone] = useState(() => Boolean(window.matchMedia?.(PHONE_QUERY).matches));
  useEffect(() => {
    if (!window.matchMedia) return undefined;
    const query = window.matchMedia(PHONE_QUERY);
    const update = () => setPhone(query.matches);
    update();
    query.addEventListener('change', update);
    return () => query.removeEventListener('change', update);
  }, []);
  return phone;
}

function Topbar() {
  const { t } = useTranslation();
  const location = useLocation();
  const { toggleSidebar, sidebarCollapsed, theme, toggleTheme } = useApp();
  const { serverUrl, currentUser, isAdmin, apiClient, disconnect, signOut, isSession } = useAuth();
  const { showSuccess } = useApp();
  const [health, setHealth] = useState('checking');
  const [changingPassword, setChangingPassword] = useState(false);
  const phone = usePhoneWidth();
  const doSignOut = signOut || disconnect;
  const userLabel = currentUser?.username || currentUser?.email || '';

  const meta = metaForPath(location.pathname);
  // Keep the browser tab title in sync with the active page; the page title/subtitle themselves are
  // rendered in the page workspace (PageHeader), so they are intentionally not repeated in the topbar.
  const title = meta?.titleKey ? t(meta.titleKey) : t('app.name');

  useEffect(() => {
    document.title = `${title} · ${t('app.name')}`;
  }, [title, t]);

  useEffect(() => {
    if (!apiClient) return undefined;
    let active = true;
    const check = async () => {
      try {
        await apiClient.getHealth();
      } catch {
        if (active) setHealth('unreachable');
        return;
      }
      // UT-04: Draining while this instance is drained (readiness 503 on every listener). A server without
      // /instance, or a failed read, keeps the plain Healthy.
      let drained = false;
      try {
        const status = typeof apiClient.getInstanceStatus === 'function' ? await apiClient.getInstanceStatus() : null;
        drained = status?.state === 'Drained';
      } catch {
        drained = false;
      }
      if (active) setHealth(drained ? 'draining' : 'healthy');
    };
    check();
    const id = setInterval(check, 30000);
    window.addEventListener(INSTANCE_STATE_EVENT, check);
    return () => {
      active = false;
      clearInterval(id);
      window.removeEventListener(INSTANCE_STATE_EVENT, check);
    };
  }, [apiClient]);

  const [healthLabelKey, healthTipKey] = HEALTH_TEXT[health] ?? ['topbar.checking', 'topbar.checkingTip'];
  const healthLabel = t(healthLabelKey);
  const healthTip = t(healthTipKey);

  return (
    <header className="sb-topbar">
      <div className="sb-topbar-left">
        <Tooltip tip={sidebarCollapsed ? t('nav.expandTip') : t('nav.collapseTip')}>
          <button
            type="button"
            className="sb-icon-btn"
            onClick={toggleSidebar}
            aria-label={sidebarCollapsed ? t('nav.expand') : t('nav.collapse')}
            aria-expanded={!sidebarCollapsed}
          >
            <Icons.Menu size={20} />
          </button>
        </Tooltip>

        {serverUrl && (
          <span className="sb-topbar-chip" data-testid="topbar-server">
            <code className="sb-chip-value" title={t('topbar.serverTip', { url: serverUrl })}>
              {serverUrl}
            </code>
            <CopyButton value={serverUrl} title={t('topbar.copyServerTip', { url: serverUrl })} size={14} />
          </span>
        )}
      </div>

      <div className="sb-topbar-right">
        <span className={`sb-health sb-health--${health}`} title={healthTip}>
          <span className="sb-health-dot" aria-hidden="true" />
          <span className="sb-health-label">{healthLabel}</span>
        </span>

        {currentUser && (
          <span
            className={`sb-role-pill${isAdmin ? ' is-admin' : ''}`}
            title={isAdmin ? t('topbar.roleAdminTip') : t('topbar.roleReadOnlyTip')}
          >
            {isAdmin ? t('topbar.roleAdmin') : t('topbar.roleReadOnly')}
          </span>
        )}

        {currentUser && (
          <ActionMenu
            label={t('topbar.userMenu')}
            triggerTip={isSession ? t('topbar.userMenuSessionTip', { name: userLabel }) : t('topbar.userMenuTokenTip', { name: userLabel })}
            buttonClassName="sb-user-menu"
            trigger={
              <>
                <Icons.User size={16} />
                {userLabel && <span className="sb-user-menu__name">{userLabel}</span>}
              </>
            }
            items={[
              {
                key: 'github',
                label: t('topbar.github'),
                tooltip: t('topbar.githubTip'),
                icon: createElement(Icons.Github, { size: 16 }),
                href: GITHUB_URL,
                hidden: !phone,
              },
              {
                key: 'discord',
                label: t('topbar.discord'),
                tooltip: t('topbar.discordTip'),
                icon: createElement(Icons.Discord, { size: 16 }),
                href: DISCORD_URL,
                hidden: !phone,
              },
              { key: 'communityDivider', divider: true, hidden: !phone },
              {
                key: 'changePassword',
                label: t('topbar.changePassword'),
                tooltip: t('topbar.changePasswordTip'),
                icon: createElement(Icons.Lock, { size: 16 }),
                onClick: () => setChangingPassword(true),
                hidden: !isSession,
              },
              {
                key: 'signOut',
                label: t('topbar.logout'),
                tooltip: t('topbar.logoutTip'),
                icon: createElement(Icons.Logout, { size: 16 }),
                onClick: doSignOut,
                danger: true,
              },
            ]}
          />
        )}

        <Tooltip tip={t('topbar.githubTip')}>
          <a
            className="sb-icon-btn sb-topbar-community"
            href={GITHUB_URL}
            target="_blank"
            rel="noreferrer"
            aria-label={t('topbar.github')}
          >
            <Icons.Github size={18} />
          </a>
        </Tooltip>

        <Tooltip tip={t('topbar.discordTip')}>
          <a
            className="sb-icon-btn sb-topbar-community"
            href={DISCORD_URL}
            target="_blank"
            rel="noreferrer"
            aria-label={t('topbar.discord')}
          >
            <Icons.Discord size={18} />
          </a>
        </Tooltip>

        <LanguageSelector compact />

        <Tooltip tip={theme === 'dark' ? t('topbar.toLightTip') : t('topbar.toDarkTip')}>
          <button
            type="button"
            className="sb-icon-btn"
            onClick={toggleTheme}
            aria-label={t('topbar.toggleTheme')}
          >
            {theme === 'dark' ? <Icons.Sun size={18} /> : <Icons.Moon size={18} />}
          </button>
        </Tooltip>

        <Tooltip tip={t('topbar.logoutTip')}>
          <button
            type="button"
            className="sb-icon-btn sb-icon-btn--danger"
            onClick={doSignOut}
            aria-label={t('topbar.logout')}
          >
            <Icons.Logout size={18} />
          </button>
        </Tooltip>
      </div>
      <ChangePasswordModal
        open={changingPassword}
        onClose={() => setChangingPassword(false)}
        onDone={() => {
          setChangingPassword(false);
          showSuccess?.(t('changePassword.done'));
        }}
      />
    </header>
  );
}

export default Topbar;
