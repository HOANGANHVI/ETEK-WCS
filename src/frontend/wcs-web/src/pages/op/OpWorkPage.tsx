import { AgvPage } from '../AgvPage'
import { InventoryPage } from '../InventoryPage'
import { TasksPage } from '../TasksPage'

/**
 * CR-156 (owner 2026-12-13): the map with the AMRs and the orders on one screen. Two existing pages side by side on a wide screen (the map and the AMR list on the left, the order list
 * with the detail of the chosen order on the right), one above the other on a narrow one. Nothing new reads or decides anything.
 */
export function OpWorkPage() {
  return (
    <div className="op-work">
      <div className="op-work-map"><AgvPage compact noCreate /></div>
      <div className="op-work-orders"><TasksPage compact noCreate /></div>
      <div className="op-work-inv"><InventoryPage compact /></div>
    </div>
  )
}
