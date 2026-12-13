import { useCallback, useEffect, useState, type ReactNode, type SyntheticEvent } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import { api } from '../api/client'
import { StartupResetDialog } from './StartupResetDialog'
import { hasRole, useAuth } from '../auth/AuthContext'
import { DEMO_MODE } from '../config'
import { DemoDock } from '../demo/DemoDock'
import { useApi } from '../hooks/useApi'
import { useClock } from '../hooks/useClock'
import { formatDate, formatTime } from '../i18n/format'
import { useT, type MsgKey } from '../i18n'
import { LangSwitch } from './LangSwitch'
import { UserMenu } from './UserMenu'
import { VersionBadge } from './VersionBadge'
import { FleetProvider } from '../fleet/FleetProvider'
import { useFleet } from '../fleet/fleetState'
import { plcView, rcsView, type LinkView } from './linkStatus'
import { useRealtime } from '../realtime/RealtimeProvider'
import { usePreferences } from '../preferences/PreferencesContext'
import { IconAgv, IconPanelLeftClose, IconPanelLeftOpen, IconUser, IconLog, IconOverview, IconPlc, IconSettings, IconSupport, IconTasks, IconUsers, IconWarehouse } from './icons'

const SITE_NAME = (import.meta.env.VITE_SITE_NAME as string | undefined)?.trim()

// CR-102: related pages are tabs of one entry (see App.tsx); an entry is active on any of its pages (`match`)
const NAV: NavItem[] = [
  { to: '/', label: 'nav.dashboard', end: true, icon: <IconOverview /> },
  ...(DEMO_MODE ? [] : [{ to: '/op', label: 'nav.op' as MsgKey, match: ['/op'], icon: <IconAgv /> }]),   // CR-156: the operator screen (the existing pages as tabs)
  { to: '/agvs', label: 'nav.agv', icon: <IconAgv /> },
  { to: '/tasks', label: 'nav.hubOrders', match: ['/tasks', '/routing', '/operations'], icon: <IconTasks /> },
  { to: '/inventory', label: 'nav.inventory', icon: <IconWarehouse /> },
  { to: '/plc', label: 'nav.plcMonitor', end: true, icon: <IconPlc /> },
  { to: '/support', label: 'nav.support', icon: <IconSupport /> },   // CR-139: operations support (Admin and Operator)
]

// Configuration. Admin only; the API enforces the same rule.
const NAV_PLC: NavItem[] = [
  ...(DEMO_MODE ? [] : [{ to: '/processes', label: 'nav.hubProcess' as MsgKey, match: ['/processes', '/rcs-plans'], icon: <IconSettings /> }]),   // CR-010 route configuration (not part of the browser-only simulation)
  { to: '/plc/connections', label: 'nav.hubPlc', match: ['/plc/connections', '/plc/io-mapping', '/plc-simulation'], icon: <IconPlc /> },
  { to: '/config', label: 'nav.config', match: ['/config', '/runtime-settings', '/config-transfer'], icon: <IconSettings /> },
]

// Shown to Admin only. Hiding them is a convenience: the API and the routes enforce the same rule independently.
// Personal group (every role): the signed-in user's own page, kept apart from the WCS operation / configuration groups.
const NAV_PERSONAL: NavItem[] = [
  { to: '/account', label: 'nav.userConfig', icon: <IconUser /> },
]

const NAV_SYSTEM: NavItem[] = [
  { to: '/users', label: 'nav.users', icon: <IconUsers /> },
  { to: '/logs-diagnostics', label: 'nav.logsDiagnostics', match: ['/logs-diagnostics'], icon: <IconLog /> },   // logs, diagnostics, trace and RCS test trips: tabs of one page (Admin)
]

interface NavItem { to: string; label: MsgKey; end?: boolean; match?: string[]; icon: ReactNode }
function TopBar() {
  const t = useT()
  const now = useClock()
  const linkText = (m: LinkView['text']) => (typeof m === 'string' ? t(m) : m.raw)
  const health = useApi(useCallback(() => api.health(), []), ['TaskStateChanged'])
  const fleet = useFleet()
  const plc = plcView(health.error && !health.data ? null : health.data)
  const rcs = rcsView(fleet.data, !!fleet.error && !fleet.data)

  return (
    <header className="topbar">
      <div className="brand">
        <span className="brand-mark" aria-hidden="true">E</span>
        <span className="brand-text">ETEK <b>WCS</b></span>
      </div>
      {SITE_NAME && (
        <div className="site"><small>{t('nav.area')}</small><span>{SITE_NAME}</span></div>
      )}
      <div className="topbar-spacer" />
      {DEMO_MODE && <span className="sim-chip" title={t('nav.simChipTitle')}><i />{t('nav.simChip')}</span>}
      <div className="conn" title={t('nav.plcLink')}><span className="label">PLC</span><span className={`led ${plc.tone}`} /><strong>{linkText(plc.text)}</strong></div>
      <div className="conn" title={t('nav.rcsLink')}><span className="label">RCS</span><span className={`led ${rcs.tone}`} /><strong>{linkText(rcs.text)}</strong></div>
      <LangSwitch />
      <UserMenu />
      <div className="clock"><strong>{formatTime(now.toISOString())}</strong><span>{formatDate(now)}</span></div>
    </header>
  )
}

const RT_KEY: Record<string, MsgKey> = { connecting: 'nav.rtConnecting', connected: 'nav.rtConnected', reconnecting: 'nav.rtReconnecting', disconnected: 'nav.rtDisconnected', demo: 'nav.rtDemo' }

interface Tip { label: string; top: number; left: number }

/** CR-023: on a phone the menu is always the icon-only rail (expanded it would take half of the screen and leave the page about 200 px). The stored preference is untouched. */
function useNarrowScreen(maxWidth = 640): boolean {
  const query = `(max-width: ${maxWidth}px)`
  const [narrow, setNarrow] = useState(() => typeof window !== 'undefined' && window.matchMedia(query).matches)
  useEffect(() => {
    const m = window.matchMedia(query)
    const on = () => setNarrow(m.matches)
    m.addEventListener('change', on)
    return () => m.removeEventListener('change', on)
  }, [query])
  return narrow
}

function SideBar() {
  const t = useT()
  const { user } = useAuth()
  const { status } = useRealtime()
  const { sidebarCollapsed: preferCollapsed, update } = usePreferences()
  const narrow = useNarrowScreen()
  const collapsed = preferCollapsed || narrow
  const [tip, setTip] = useState<Tip | null>(null)
  const { pathname } = useLocation()
  const tone = status === 'connected' || status === 'demo' ? 'ok' : status === 'disconnected' ? 'bad' : 'warn'

  // Collapsed menu items show a tooltip placed with fixed coordinates, so the scrolling sidebar can never clip it.
  const showTip = (label: string) => (e: SyntheticEvent<HTMLElement>) => {
    if (!collapsed) return
    const r = e.currentTarget.getBoundingClientRect()
    setTip({ label, top: r.top + r.height / 2, left: r.right + 10 })
  }
  const hideTip = () => setTip(null)
  const toggleLabel = t(collapsed ? 'account.expandSidebar' : 'account.collapseSidebar')

  const inGroup = (n: NavItem) => !!n.match?.some((p) => pathname === p || pathname.startsWith(p + '/'))
  const item = (n: NavItem) => (
    <NavLink key={n.to} to={n.to} end={n.end} className={({ isActive }) => (isActive || inGroup(n) ? 'nav-link active' : 'nav-link')}
      aria-label={t(n.label)} title={collapsed ? undefined : t(n.label)}
      onMouseEnter={showTip(t(n.label))} onMouseLeave={hideTip} onFocus={showTip(t(n.label))} onBlur={hideTip}>
      {n.icon}<span>{t(n.label)}</span>
    </NavLink>
  )
  return (
    <aside className="sidebar">
      <button type="button" className="side-toggle" aria-label={toggleLabel} aria-expanded={!collapsed}
        title={collapsed ? undefined : toggleLabel}
        onMouseEnter={showTip(toggleLabel)} onMouseLeave={hideTip} onFocus={showTip(toggleLabel)} onBlur={hideTip}
        onClick={() => { hideTip(); void update({ sidebarCollapsed: !collapsed }) }}>
        {collapsed ? <IconPanelLeftOpen /> : <IconPanelLeftClose />}
      </button>
      <nav aria-label={t('nav.mainNav')}>
        <div className="nav-title">{t('nav.groupOps')}</div>
        {NAV.map(item)}
        {hasRole(user, 'Admin') && <div className="nav-title">{t('nav.groupPlc')}</div>}
        {hasRole(user, 'Admin') && NAV_PLC.map(item)}
        {hasRole(user, 'Admin') && <div className="nav-title">{t('nav.groupSystem')}</div>}
        {hasRole(user, 'Admin') && NAV_SYSTEM.map(item)}
        <div className="nav-title">{t('nav.groupPersonal')}</div>
        {NAV_PERSONAL.map(item)}
      </nav>
      <div className="side-foot" title={collapsed ? t('nav.realtime', { status: t(RT_KEY[status]) }) : undefined}>
        <div className="row"><i className={`led ${tone}`} /><span>{t('nav.realtime', { status: t(RT_KEY[status]) })}</span></div>
        <span>ETEK WCS</span>
        <VersionBadge />
      </div>
      {tip && <div className="side-tip" role="tooltip" style={{ top: tip.top, left: tip.left }}>{tip.label}</div>}
    </aside>
  )
}

/** CR-026: shown to everyone while the system is in Maintenance, so a refused "create task" has an obvious reason. Read-only; only an Admin switches the flag (on the transfer page). */
function MaintenanceBanner() {
  const t = useT()
  const { user } = useAuth()
  const m = useApi(useCallback(() => api.maintenance(), []), ['MaintenanceChanged'])
  if (m.data?.enabled !== true) return null
  return (
    <div className="notice notice-warn maint-banner" role="status">
      <strong>{t('transfer.banner')}</strong>
      {m.data.reason && <span> {t('transfer.bannerReason', { reason: m.data.reason })}</span>}
      {hasRole(user, 'Admin') && <> <NavLink to="/config-transfer">{t('transfer.bannerLink')}</NavLink></>}
    </div>
  )
}

/** CR-083: a permanent warning (Admin) while simulated PLC signals may move real AMRs. */
function SimulatedRealBanner() {
  const t = useT()
  const [on, setOn] = useState(false)
  useEffect(() => {
    const load = () => { api.simStatus().then((s) => setOn(s.active && s.executionMode === 'Real' && !!s.realAmrConfirmed)).catch(() => { /* a banner only */ }) }
    load()
    const timer = window.setInterval(load, 10000)
    return () => window.clearInterval(timer)
  }, [])
  return on ? <div className="notice notice-bad" role="alert" data-sim-real-banner>{t('rcsPlan.simBanner')}</div> : null
}

export function Layout() {
  const t = useT()
  const { user } = useAuth()
  const location = useLocation()
  const { sidebarCollapsed: preferCollapsed } = usePreferences()
  const narrow = useNarrowScreen()
  const sidebarIsCollapsed = preferCollapsed || narrow
  const deniedKey = (location.state as { denied?: MsgKey } | null)?.denied
  const denied = deniedKey ? t(deniedKey) : null
  return (
    <FleetProvider>
    <div className="app" data-sidebar={sidebarIsCollapsed ? 'collapsed' : 'expanded'}>
      <TopBar />
      <SideBar />
      <main className="main">
        <MaintenanceBanner />
        {!DEMO_MODE && hasRole(user, 'Admin') && <StartupResetDialog />}
        {!DEMO_MODE && hasRole(user, 'Admin') && <SimulatedRealBanner />}
        {denied && <div className="notice notice-warn" role="alert">{denied}</div>}
        <Outlet />
      </main>
      {DEMO_MODE && hasRole(user, 'Admin') && <DemoDock />}
    </div>
    </FleetProvider>
  )
}
