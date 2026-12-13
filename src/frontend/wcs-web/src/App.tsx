import { Navigate, Route, Routes } from 'react-router-dom'
import type { ReactNode } from 'react'
import type { Role } from './api/authTypes'
import { hasRole, useAuth } from './auth/AuthContext'
import { Layout } from './components/Layout'
import { PageTabs, type PageTab } from './components/PageTabs'
import { EmptyState, Loading } from './components/ui'
import { useLang, useT } from './i18n'
import { AgvPage } from './pages/AgvPage'
import { AuditPage } from './pages/AuditPage'
import { LogsPage } from './pages/LogsPage'
import { ChangePasswordPage } from './pages/ChangePasswordPage'
import { AccountPage } from './pages/AccountPage'
import { SupportPage } from './pages/SupportPage'
import { ConfigPage } from './pages/ConfigPage'
import { DashboardPage } from './pages/DashboardPage'
import { InventoryPage } from './pages/InventoryPage'
import { LoginPage } from './pages/LoginPage'
import { ConfigTransferPage } from './pages/ConfigTransferPage'
import { DiagnosticsPage } from './pages/DiagnosticsPage'
import { RcsDiagnosticsPage } from './pages/RcsDiagnosticsPage'
import { TracePage } from './pages/trace/TracePage'
import { LegacyHubRedirect, LogsHubIndex, LogsHubPage } from './pages/LogsHubPage'
import { PlcConnectionsPage } from './pages/PlcConnectionsPage'
import { PlcIoMappingPage } from './pages/PlcIoMappingPage'
import { PlcPage } from './pages/PlcPage'
import { PlcSimulationPage } from './pages/PlcSimulationPage'
import { ProcessesPage } from './pages/ProcessesPage'
import { RoutingPage } from './pages/RoutingPage'
import { RcsPlansPage } from './pages/RcsPlansPage'
import { RcsTripPage } from './pages/RcsTripPage'
import { RuntimeSettingsPage } from './pages/RuntimeSettingsPage'
import { TasksPage } from './pages/TasksPage'
import { OperationsConsolePage } from './pages/OperationsConsolePage'
import { UsersPage } from './pages/UsersPage'
import { OpLayout } from './pages/op/OpLayout'
import { OpStationsPage } from './pages/op/OpStationsPage'
import { OpWorkPage } from './pages/op/OpWorkPage'

/**
 * Direct URL access to an area the account may not use goes back to the home page with a message.
 * This only improves the experience: every API behind these pages is authorized again on the server.
 */
function RequireRole({ roles, children }: { roles: Role[]; children: ReactNode }) {
  const { user } = useAuth()
  if (!hasRole(user, ...roles)) {
    return <Navigate to="/" replace state={{ denied: 'nav.denied' }} />
  }
  return <>{children}</>
}

// CR-102: related pages share one sidebar entry; each keeps its own URL, component and permission
const ORDER_TABS: PageTab[] = [
  { to: '/tasks', label: 'nav.tasks' },
  { to: '/routing', label: 'routing.navRouting', hideInDemo: true },
  { to: '/operations', label: 'ops.nav', hideInDemo: true },
]
const PROCESS_TABS: PageTab[] = [
  { to: '/processes', label: 'routing.navProcesses', roles: ['Admin'] },
  { to: '/rcs-plans', label: 'nav.rcsPlans', roles: ['Admin'] },
]
const PLC_TABS: PageTab[] = [
  { to: '/plc/connections', label: 'nav.plcConnections', roles: ['Admin'] },
  { to: '/plc/io-mapping', label: 'nav.plcIoMapping', roles: ['Admin'] },
  { to: '/plc-simulation', label: 'nav.plcSimulation', roles: ['Admin'] },
]
const SYSTEM_TABS: PageTab[] = [
  { to: '/config', label: 'nav.tabGeneral', roles: ['Admin'] },
  { to: '/runtime-settings', label: 'nav.runtimeSettings', roles: ['Admin'] },
  { to: '/config-transfer', label: 'nav.configTransfer', roles: ['Admin'] },
]

function App() {
  useLang() // re-render the whole route tree when the language changes
  const t = useT()
  const { status, user } = useAuth()
  if (status === 'loading') return <div className="boot"><Loading label={t('auth.checkingSession')} /></div>
  if (status === 'anonymous') return <LoginPage />
  if (user?.mustChangePassword) return <ChangePasswordPage forced />

  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<DashboardPage />} />
        <Route path="agvs" element={<AgvPage />} />
        {/* CR-156: the operator screen; each tab is an existing page */}
        <Route path="op" element={<OpLayout />}>
          <Route index element={<Navigate to="work" replace />} />
          <Route path="work" element={<OpWorkPage />} />
          <Route path="map" element={<Navigate to="/op/work" replace />} />
          <Route path="orders" element={<Navigate to="/op/work" replace />} />
          <Route path="recon" element={<TasksPage initialReconOnly noCreate />} />
          <Route path="stations" element={<OpStationsPage />} />
          <Route path="inventory" element={<InventoryPage />} />
        </Route>
        <Route element={<PageTabs menu="nav.hubOrders" tabs={ORDER_TABS} />}>
          <Route path="tasks" element={<TasksPage />} />
          <Route path="routing" element={<RoutingPage />} />
          <Route path="operations" element={<OperationsConsolePage />} />
        </Route>
        <Route path="inventory" element={<InventoryPage />} />
        <Route element={<PageTabs menu="nav.hubProcess" tabs={PROCESS_TABS} />}>
          <Route path="processes" element={<RequireRole roles={['Admin']}><ProcessesPage /></RequireRole>} />
          <Route path="rcs-plans" element={<RequireRole roles={['Admin']}><RcsPlansPage /></RequireRole>} />
        </Route>
        <Route path="plc" element={<PlcPage />} />
        <Route element={<PageTabs menu="nav.hubPlc" tabs={PLC_TABS} />}>
          <Route path="plc/connections" element={<RequireRole roles={['Admin']}><PlcConnectionsPage /></RequireRole>} />
          <Route path="plc/io-mapping" element={<RequireRole roles={['Admin']}><PlcIoMappingPage /></RequireRole>} />
          <Route path="plc-simulation" element={<RequireRole roles={['Admin']}><PlcSimulationPage /></RequireRole>} />
        </Route>
        <Route path="support" element={<SupportPage />} />   {/* CR-139 */}
        <Route path="account" element={<AccountPage />} />
        <Route path="account/password" element={<Navigate to="/account" replace />} />
        <Route element={<PageTabs menu="nav.config" tabs={SYSTEM_TABS} />}>
          <Route path="config" element={<RequireRole roles={['Admin']}><ConfigPage /></RequireRole>} />
          <Route path="runtime-settings" element={<RequireRole roles={['Admin']}><RuntimeSettingsPage /></RequireRole>} />
          <Route path="config-transfer" element={<RequireRole roles={['Admin']}><ConfigTransferPage /></RequireRole>} />
        </Route>
        <Route path="rcs-trips" element={<LegacyHubRedirect tab="trips" />} />
        <Route path="users" element={<RequireRole roles={['Admin']}><UsersPage /></RequireRole>} />
        {/* Logs & Diagnostics: one menu entry, four tabs (each tab is the existing page). The old routes redirect to their tab. */}
        <Route path="logs-diagnostics" element={<LogsHubPage />}>
          <Route index element={<LogsHubIndex />} />
          <Route path="audit" element={<RequireRole roles={['Admin']}><AuditPage /></RequireRole>} />
          <Route path="system" element={<RequireRole roles={['Admin']}><LogsPage /></RequireRole>} />
          <Route path="plc" element={<RequireRole roles={['Admin']}><DiagnosticsPage /></RequireRole>} />
          <Route path="rcs" element={<RequireRole roles={['Admin']}><RcsDiagnosticsPage /></RequireRole>} />
          <Route path="trace" element={<RequireRole roles={['Admin']}><TracePage /></RequireRole>} />
          <Route path="trips" element={<RequireRole roles={['Admin']}><RcsTripPage /></RequireRole>} />
        </Route>
        <Route path="audit" element={<LegacyHubRedirect tab="audit" />} />
        <Route path="logs" element={<LegacyHubRedirect tab="system" />} />
        <Route path="diagnostics" element={<LegacyHubRedirect tab="plc" />} />
        <Route path="rcs-diagnostics" element={<LegacyHubRedirect tab="rcs" />} />
        <Route path="*" element={<EmptyState title={t('common.notFound')} />} />
      </Route>
    </Routes>
  )
}

export default App
