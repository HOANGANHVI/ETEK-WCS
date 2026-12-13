import { defineMessages } from '../core'

/** CR-156 – "OP vận hành": one screen for the floor operator, built from the existing pages (map and AMRs, orders, reconciliation, stations, locations and stock). */
export default defineMessages({
  tabMap: 'Bản đồ & AMR',
  tabOrders: 'Lệnh',
  tabRecon: 'Đối soát',
  tabStations: 'Trạm',
  tabInventory: 'Vị trí & tồn kho',
  stripLabel: 'Tình hình vận hành',
  running: 'Đang chạy',
  waiting: 'Đang chờ',
  recon: 'Cần đối soát',
  stations: 'Trạm cần xử lý',
  amrFault: 'AMR báo lỗi',
  openTab: 'Mở: {tab}',
  stationsTitle: 'Trạm PLC và hàng đợi',
  noData: '–',
}, {
  tabMap: 'Map & AMRs',
  tabOrders: 'Orders',
  tabRecon: 'Reconciliation',
  tabStations: 'Stations',
  tabInventory: 'Locations & stock',
  stripLabel: 'Operating situation',
  running: 'Running',
  waiting: 'Waiting',
  recon: 'Need reconciliation',
  stations: 'Stations to handle',
  amrFault: 'AMRs with a fault',
  openTab: 'Open: {tab}',
  stationsTitle: 'PLC stations and queue',
  noData: '–',
})
