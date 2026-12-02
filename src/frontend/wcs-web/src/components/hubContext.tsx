import { createContext, useContext, useId, useLayoutEffect, type ReactNode } from 'react'

/**
 * CR-105: the link between a hub (PageTabs / LogsHubPage) and the title block of the page inside it. Kept free of any other import so the shared page parts stay light.
 * The hub provides the tab strip as an element; the page's title block (PageHeader, or HubTabsHere after a bare h1) draws it right below the title.
 */
export interface HubScopeValue { node: ReactNode; owner: string | null; claim: (id: string) => void; release: (id: string) => void }
export const HubContext = createContext<HubScopeValue | null>(null)

/** The tab strip of the hub the page is in, drawn where this is placed (right below the page title). Nothing outside a hub. */
export function HubTabsHere() {
  const hub = useContext(HubContext)
  const id = useId()
  const claim = hub?.claim, release = hub?.release
  useLayoutEffect(() => {
    if (!claim || !release) return
    claim(id)
    return () => release(id)
  }, [claim, release, id])
  return hub && hub.owner === id ? <>{hub.node}</> : null
}
