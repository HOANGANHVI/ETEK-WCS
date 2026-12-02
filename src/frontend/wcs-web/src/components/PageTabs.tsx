import { NavLink, Outlet } from 'react-router-dom'
import type { Role } from '../api/authTypes'
import { hasRole, useAuth } from '../auth/AuthContext'
import { DEMO_MODE } from '../config'
import { useT, type MsgKey } from '../i18n'
import '../styles/hub.css'

/**
 * CR-102: one sidebar entry for related pages. Each tab is an existing page at its own URL (same component, same API, same permission); this only adds the tab strip above it.
 * The roles decide which tabs are shown: every route and every API still enforces its own role.
 */
export interface PageTab { to: string; label: MsgKey; roles?: Role[]; hideInDemo?: boolean }

export function PageTabs({ menu, tabs }: { menu: MsgKey; tabs: PageTab[] }) {
  const t = useT()
  const { user } = useAuth()
  const shown = tabs.filter((x) => (!x.roles || hasRole(user, ...x.roles)) && !(DEMO_MODE && x.hideInDemo))
  return (
    <>
      <nav className="hub-tabs" aria-label={t(menu)}>
        {shown.map((x) => <NavLink key={x.to} to={x.to} className={({ isActive }) => (isActive ? 'hub-tab active' : 'hub-tab')}>{t(x.label)}</NavLink>)}
      </nav>
      <Outlet />
    </>
  )
}
