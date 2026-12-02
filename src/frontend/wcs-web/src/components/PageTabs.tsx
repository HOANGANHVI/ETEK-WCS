import { useCallback, useMemo, useState, type ReactNode } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import type { Role } from '../api/authTypes'
import { hasRole, useAuth } from '../auth/AuthContext'
import { DEMO_MODE } from '../config'
import { useT, type MsgKey } from '../i18n'
import { HubContext } from './hubContext'

/**
 * CR-102 / CR-105: one sidebar entry for related pages. Each tab is an existing page at its own URL (same component, same API, same permission); the tab strip is only navigation.
 * The page title (h1) comes first and the tab strip sits right below it: the page's own title block (PageHeader, or HubTabsHere after a bare h1) draws the strip. A page without
 * a title block gets the strip at its top. The roles decide which tabs are shown: every route and every API still enforces its own role.
 */
export interface PageTab { to: string; label: MsgKey; roles?: Role[]; hideInDemo?: boolean }
export interface HubStrip { menu: MsgKey; tabs: PageTab[] }

function TabStrip({ strip }: { strip: HubStrip }) {
  const t = useT()
  const { user } = useAuth()
  const shown = strip.tabs.filter((x) => (!x.roles || hasRole(user, ...x.roles)) && !(DEMO_MODE && x.hideInDemo))
  return (
    <nav className="hub-tabs" aria-label={t(strip.menu)}>
      {shown.map((x) => <NavLink key={x.to} to={x.to} className={({ isActive }) => (isActive ? 'hub-tab active' : 'hub-tab')}>{t(x.label)}</NavLink>)}
    </nav>
  )
}

/** Wraps the pages of one hub. Remounted for every page (keyed by the path), so each page claims the strip afresh. */
export function HubScope({ strip, children }: { strip: HubStrip; children: ReactNode }) {
  const { pathname } = useLocation()
  return <HubScopeInner key={pathname} strip={strip}>{children}</HubScopeInner>
}

function HubScopeInner({ strip, children }: { strip: HubStrip; children: ReactNode }) {
  const [owner, setOwner] = useState<string | null>(null)
  const claim = useCallback((id: string) => setOwner((o) => o ?? id), [])
  const release = useCallback((id: string) => setOwner((o) => (o === id ? null : o)), [])
  const node = useMemo(() => <TabStrip strip={strip} />, [strip])
  const value = useMemo(() => ({ node, owner, claim, release }), [node, owner, claim, release])
  return <HubContext.Provider value={value}>{owner === null && node}{children}</HubContext.Provider>
}

export function PageTabs({ menu, tabs }: { menu: MsgKey; tabs: PageTab[] }) {
  return <HubScope strip={{ menu, tabs }}><Outlet /></HubScope>
}
