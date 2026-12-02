import { createContext, useContext } from 'react'

/**
 * CR-106: true for a page shown inside a hub (a menu entry with tabs). The hub draws ONE fixed header - the menu title (h1) and the tab strip - so the strip never moves when a tab changes.
 * The page keeps its own title and description, drawn below the strip as the heading of the tab. Kept free of any other import so the shared page parts stay light.
 */
export const InHubContext = createContext(false)
export const useInHub = () => useContext(InHubContext)
