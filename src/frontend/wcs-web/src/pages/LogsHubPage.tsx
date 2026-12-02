import { useMemo } from 'react'
import { Navigate, Outlet, useLocation } from 'react-router-dom'
import { HubScope, type PageTab } from '../components/PageTabs'
import { HUB_BASE, useAllowedTabs, type HubTab } from './logsHub'

/** The tab is part of the URL (/logs-diagnostics/<tab>): a link opens that tab directly, a refresh keeps it and Back / Forward move between tabs. */
export function LogsHubPage() {
  const tabs = useAllowedTabs()
  const strip = useMemo(() => ({ menu: 'nav.logsDiagnostics' as const, tabs: tabs.map<PageTab>((x) => ({ to: `${HUB_BASE}/${x.path}`, label: x.label })) }), [tabs])
  if (tabs.length === 0) return <Navigate to="/" replace state={{ denied: 'nav.denied' }} />
  return <HubScope strip={strip}><Outlet /></HubScope>   // CR-106: the hub draws the fixed header (title, tabs); the tab's page follows
}

/** /logs-diagnostics (no tab): the first tab the account may use. */
export function LogsHubIndex() {
  const first = useAllowedTabs()[0]
  return <Navigate to={first ? `${HUB_BASE}/${first.path}` : '/'} replace />
}

/** An old route (/audit, /logs, /diagnostics, /rcs-diagnostics) goes to its tab; the query string and hash are kept, so old bookmarks and links still work. */
export function LegacyHubRedirect({ tab }: { tab: HubTab['path'] }) {
  const { search, hash } = useLocation()
  return <Navigate to={{ pathname: `${HUB_BASE}/${tab}`, search, hash }} replace />
}
