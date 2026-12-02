import type { ReactNode } from 'react'
import { NavLink, Outlet } from 'react-router-dom'
import type { Role } from '../api/authTypes'
import { hasRole, useAuth } from '../auth/AuthContext'
import { DEMO_MODE } from '../config'
import { useT, type MsgKey } from '../i18n'
import { InHubContext } from './hubContext'

/**
 * CR-102 / CR-106: one sidebar entry for related pages. Each tab is an existing page at its own URL (same component, same API, same permission); the tab strip is only navigation.
 * The hub owns the header: the menu title (h1), then the tab strip. Both depend on the hub alone, so they stay exactly where they are when a tab changes, whatever the page below
 * contains (a description, a notice, nothing). The page's own title and description follow the strip. The roles decide which tabs are shown: every route and every API still
 * enforces its own role.
 */
export interface PageTab { to: string; label: MsgKey; roles?: Role[]; hideInDemo?: boolean }
export interface HubStrip { menu: MsgKey; tabs: PageTab[] }

export function HubScope({ strip, children }: { strip: HubStrip; children: ReactNode }) {
  const t = useT()
  const { user } = useAuth()
  const shown = strip.tabs.filter((x) => (!x.roles || hasRole(user, ...x.roles)) && !(DEMO_MODE && x.hideInDemo))
  return (
    <InHubContext.Provider value>
      <header className="hub-head">
        <h1>{t(strip.menu)}</h1>
        <nav className="hub-tabs" aria-label={t(strip.menu)}>
          {shown.map((x) => <NavLink key={x.to} to={x.to} className={({ isActive }) => (isActive ? 'hub-tab active' : 'hub-tab')}>{t(x.label)}</NavLink>)}
        </nav>
      </header>
      <div className="hub-body">{children}</div>
    </InHubContext.Provider>
  )
}

export function PageTabs({ menu, tabs }: { menu: MsgKey; tabs: PageTab[] }) {
  return <HubScope strip={{ menu, tabs }}><Outlet /></HubScope>
}
