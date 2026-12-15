import { Routes, Route, Navigate, useLocation } from 'react-router-dom';
import { useAuth } from './context/AuthContext';
import Login from './components/Login';
import { ForcedPasswordChange, DefaultPasswordPrompt } from './components/ChangePassword';
import Dashboard from './components/Dashboard';
import OverviewView from './components/views/OverviewView';
import OriginsView from './components/views/OriginsView';
import EndpointsView from './components/views/EndpointsView';
import TcpEndpointsView from './components/views/TcpEndpointsView';
import ListenersView from './components/views/ListenersView';
import AnalyticsView from './components/views/AnalyticsView';
import SettingsView from './components/views/SettingsView';
import UsersView from './components/views/UsersView';
import CredentialsView from './components/views/CredentialsView';
import RewritesView from './components/views/RewritesView';
import BlockedHeadersView from './components/views/BlockedHeadersView';
import ApiExplorerView from './components/views/ApiExplorerView';
import ObservabilityView from './components/views/ObservabilityView';
import CertificatesView from './components/views/CertificatesView';
import ScriptsView from './components/views/ScriptsView';

function ProtectedRoute({ children }) {
  const { isAuthenticated, isRestoring, mustChangePassword, usingDefaultPassword } = useAuth();

  // Don't flash the login screen while a stored session is being validated.
  if (isRestoring) {
    return <div className="sb-route-loading" />;
  }
  if (!isAuthenticated) {
    return <Navigate to="/" replace />;
  }
  // A session that must change its password can do nothing else until it does.
  if (mustChangePassword) {
    return <ForcedPasswordChange />;
  }
  // Signed in with the default administrator password: suggest a change, which may be skipped.
  if (usingDefaultPassword) {
    return <DefaultPasswordPrompt />;
  }
  return children;
}

// Request History moved into Analytics as its first tab (AD6); the old address keeps working, query string included.
export function HistoryRedirect() {
  const location = useLocation();
  return <Navigate to={`/dashboard/analytics/requests${location.search}`} replace />;
}

// The Management API page moved into Analytics as an administrator tab; the old address keeps working too.
export function ManagementHistoryRedirect() {
  const location = useLocation();
  return <Navigate to={`/dashboard/analytics/management${location.search}`} replace />;
}

// The TCP Sessions page moved into Analytics as a history tab; the old address keeps working, query string included.
export function TcpSessionsRedirect() {
  const location = useLocation();
  return <Navigate to={`/dashboard/analytics/tcp-sessions${location.search}`} replace />;
}

function App() {
  return (
    <Routes>
      <Route path="/" element={<Login />} />
      <Route
        path="/dashboard"
        element={
          <ProtectedRoute>
            <Dashboard />
          </ProtectedRoute>
        }
      >
        <Route index element={<OverviewView />} />
        <Route path="origins" element={<OriginsView />} />
        <Route path="endpoints" element={<EndpointsView />} />
        <Route path="tcp-endpoints" element={<TcpEndpointsView />} />
        <Route path="listeners" element={<ListenersView />} />
        <Route path="certificates" element={<CertificatesView />} />
        <Route path="scripts" element={<ScriptsView />} />
        <Route path="rewrites" element={<RewritesView />} />
        <Route path="analytics" element={<AnalyticsView />} />
        <Route path="analytics/:view" element={<AnalyticsView />} />
        <Route path="history" element={<HistoryRedirect />} />
        <Route path="management-history" element={<ManagementHistoryRedirect />} />
        <Route path="tcp-sessions" element={<TcpSessionsRedirect />} />
        <Route path="observability" element={<ObservabilityView />} />
        <Route path="users" element={<UsersView />} />
        <Route path="credentials" element={<CredentialsView />} />
        <Route path="blocked-headers" element={<BlockedHeadersView />} />
        <Route path="api-explorer" element={<ApiExplorerView />} />
        <Route path="settings" element={<SettingsView />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

export default App;
