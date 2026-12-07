/**
 * CR-139: the advice shown by the operator support page. Static content written from chapter 4 of the user guide; it is shown inside the app (no file to open).
 * The text is Vietnamese only (it is operating instructions for the site), whatever the interface language.
 * Every entry is a suggestion for a person: nothing here runs a command. `codes` link it to the findings of the automatic diagnosis (SUP_*, never translated).
 */
export type SupportGroup = 'Rcs' | 'Plc' | 'Agv' | 'Task' | 'Inventory' | 'System'

export interface SupportAdvice {
  id: string
  group: SupportGroup
  /** The symptom as the operator sees it. */
  title: string
  /** Diagnosis codes this advice answers (see the backend SupportCodes). */
  codes: string[]
  /** Which area the targeted diagnosis checks when the operator picks this symptom (Rcs, Plc, Agv, Task, Inventory, Log, System). */
  area?: string
  meaning: string
  causes: string[]
  checks: string[]
  fixes: string[]
  /** What the operator must NOT do. */
  doNot: string[]
  /** When to call the technician. */
  escalate: string
  /** Where to read more in the user guide. */
  guide: string
}

const SAFETY = 'Không bấm nút làm AMR di chuyển thật hoặc ghi PLC thật chỉ để thử.'

export const GROUP_LABEL: Record<SupportGroup, string> = {
  Rcs: 'RCS', Plc: 'PLC', Agv: 'AMR và bản đồ', Task: 'Nhiệm vụ và yêu cầu', Inventory: 'Tồn kho', System: 'Hệ thống và đăng nhập',
}

export const SUPPORT_ADVICE: SupportAdvice[] = [
  {
    id: 'rcs-disconnected', group: 'Rcs', title: 'RCS mất kết nối', codes: ['SUP_RCS_NOT_CONNECTED', 'SUP_RCS_FLEET_DISCONNECTED'], area: 'Rcs',
    meaning: 'WCS không gửi được lệnh hoặc không nhận được danh sách AMR từ RCS. Nhãn RCS ở thanh trên có màu đỏ hoặc cam.',
    causes: ['Máy chủ RCS tắt hoặc treo', 'Mạng giữa WCS và RCS bị đứt', 'Công tắc "Bật kết nối RCS" đang tắt hoặc kết nối thật chưa được cho phép', 'Hệ thống đang ở chế độ mô phỏng'],
    checks: ['Mở Nhiệm vụ & lệnh → Vận hành RCS: xem "Lỗi gần nhất" và "RCS trả lời thành công lần gần nhất"', 'Xem khung "Chưa cho phép tạo yêu cầu": mỗi dòng là một lý do', 'Hỏi người phụ trách RCS máy chủ RCS còn chạy không'],
    fixes: ['Báo người phụ trách RCS khôi phục máy chủ RCS hoặc mạng', 'Nhờ Admin kiểm tra cấu hình kết nối RCS và công tắc bật kết nối', 'Khi RCS đã nối lại, bấm "Chẩn đoán tự động" lần nữa để xác nhận'],
    doNot: ['Không tạo thêm nhiệm vụ khi RCS chưa kết nối', 'Không tạo lại cùng một yêu cầu nhiều lần', SAFETY],
    escalate: 'RCS mất kết nối kéo dài, hoặc nối rồi mất liên tục (nghi mạng chập chờn).', guide: 'Hướng dẫn mục 4.3 – RCS mất kết nối',
  },
  {
    id: 'rcs-no-amr', group: 'Rcs', title: 'Không thấy AMR hoặc dữ liệu AMR cũ', codes: ['SUP_RCS_FLEET_STALE'], area: 'Rcs',
    meaning: 'Có kết nối RCS nhưng danh sách AMR trống hoặc không được cập nhật gần đây.',
    causes: ['Đội xe trên RCS đang trống', 'Mã bản đồ của AMR khác mã đã cấu hình', 'Dữ liệu chậm hoặc RCS không trả về trạng thái mới'],
    checks: ['Giám sát AGV: xem dòng "AMR được vẽ khi mapCode là…"', 'Vận hành RCS: xem "Nguồn danh sách xe"', 'So với số AMR thực tế đang bật'],
    fixes: ['Chờ một chu kỳ cập nhật rồi chẩn đoán lại', 'Nhờ Admin kiểm tra nguồn danh sách xe và mã bản đồ'],
    doNot: [SAFETY], escalate: 'Danh sách AMR vẫn trống khi các AMR thực tế đang chạy.', guide: 'Hướng dẫn mục 4.3 và 4.8',
  },
  {
    id: 'plc-link', group: 'Plc', title: 'PLC mất kết nối hoặc bị tắt', codes: ['SUP_PLC_DISCONNECTED', 'SUP_PLC_DISABLED'], area: 'Plc',
    meaning: 'WCS không đọc được dữ liệu từ PLC (hoặc kết nối PLC đó chưa được bật).',
    causes: ['PLC tắt nguồn, dây mạng đứt hoặc PLC chặn địa chỉ của máy WCS', 'Sai địa chỉ hoặc cổng kết nối', 'Hệ thống đang ở chế độ mô phỏng hoặc chưa cho phép kết nối thật', 'Admin chưa bật kết nối của PLC đó'],
    checks: ['Giám sát PLC: xem thẻ PLC và dòng trạng thái', 'Giám sát PLC → Nhật ký giao tiếp: lọc theo PLC, đọc các sự kiện gần nhất', 'Xem các PLC khác có bình thường không (chỉ một PLC lỗi thường là sự cố riêng của PLC đó)'],
    fixes: ['Nhờ kỹ sư PLC kiểm tra nguồn, dây mạng và danh sách địa chỉ được phép', 'Admin dùng "Kiểm tra kết nối" ở Cấu hình PLC', 'Khi PLC lên lại, chẩn đoán lại để xác nhận'],
    doNot: ['Không ghi tín hiệu ra PLC để thử kết nối', 'Không tự đổi tham số giao thức', SAFETY],
    escalate: 'Một hoặc nhiều PLC mất kết nối kéo dài, hoặc tất cả PLC cùng mất.', guide: 'Hướng dẫn mục 4.6 – PLC mất kết nối',
  },
  {
    id: 'plc-config', group: 'Plc', title: 'PLC thiếu cấu hình', codes: ['SUP_PLC_NEEDS_CONFIG'], area: 'Plc',
    meaning: 'Kết nối của PLC còn thiếu tham số bắt buộc nên WCS chưa mở kết nối (WCS không tự đoán giá trị).',
    causes: ['Chưa nhập đủ thông tin kết nối PLC'],
    checks: ['Cấu hình PLC (Admin): xem các tham số còn trống của PLC'],
    fixes: ['Nhờ Admin nhập thông tin do kỹ sư PLC cung cấp'],
    doNot: ['Không tự điền địa chỉ đoán trước'], escalate: 'Chưa có thông tin cấu hình từ kỹ sư PLC.', guide: 'Hướng dẫn mục 3.3 và 4.6',
  },
  {
    id: 'plc-heartbeat', group: 'Plc', title: 'HeartBit bị chặn hoặc lỗi', codes: ['SUP_PLC_HEARTBEAT'], area: 'Plc',
    meaning: 'WCS đang bật HeartBit cho PLC này nhưng không ghi được ra PLC.',
    causes: ['Tín hiệu HeartBit chưa có địa chỉ hoặc trùng địa chỉ thanh ghi PLC → WCS', 'Ghi PLC thất bại', 'Kết nối PLC chập chờn'],
    checks: ['Cấu hình địa chỉ IO: tìm tín hiệu HeartBit', 'Nhật ký giao tiếp PLC: tìm lỗi ghi'],
    fixes: ['Nhờ Admin sửa địa chỉ HeartBit theo IO Map', 'Nếu PLC chưa có chương trình nhận HeartBit, Admin để công tắc HeartBit ở trạng thái Tắt'],
    doNot: ['Không ghi tín hiệu an toàn hoặc liên động để thử'], escalate: 'Ghi PLC báo kết quả không rõ ràng.', guide: 'Hướng dẫn mục 4.7',
  },
  {
    id: 'amr-battery', group: 'Agv', title: 'AMR pin thấp', codes: ['SUP_AMR_LOW_BATTERY'], area: 'Agv',
    meaning: 'Có AMR báo mức pin dưới ngưỡng cảnh báo.',
    causes: ['AMR đã chạy lâu chưa sạc', 'Trạm sạc không hoạt động'],
    checks: ['Giám sát AGV: xem pin và nhiệm vụ đang chạy của AMR đó'],
    fixes: ['Để AMR hoàn thành lệnh hiện tại rồi về trạm sạc theo quy định tại hiện trường', 'Báo người phụ trách đội xe nếu AMR không tự đi sạc'],
    doNot: ['Không dừng AMR đang mang rack giữa đường', SAFETY], escalate: 'Pin thấp lặp lại nhiều lần ở cùng AMR.', guide: 'Hướng dẫn mục 2.3',
  },
  {
    id: 'amr-map', group: 'Agv', title: 'AMR không hiện hoặc sai vị trí trên bản đồ', codes: [], area: 'Rcs',
    meaning: 'AMR không có trên bản đồ, màu xám, hoặc vị trí lệch thực tế.',
    causes: ['RCS mất kết nối hoặc dữ liệu cũ', 'Mã bản đồ khác cấu hình', 'Quy đổi tọa độ chưa được xác nhận bằng AMR thật'],
    checks: ['Giám sát AGV: xem chú giải và dòng "AMR được vẽ khi mapCode là…"', 'Xem cảnh báo "Quy đổi tọa độ chưa xác nhận"'],
    fixes: ['Xử lý kết nối RCS trước nếu có', 'Nhờ Admin kiểm tra mã bản đồ và hiệu chỉnh quy đổi tọa độ'],
    doNot: ['Không dựa vào vị trí trên bản đồ khi chưa xác nhận quy đổi để quyết định an toàn'], escalate: 'Vị trí lệch rõ rệt dù đã xác nhận.', guide: 'Hướng dẫn mục 4.8',
  },
  {
    id: 'task-cannot-create', group: 'Task', title: 'Không tạo được nhiệm vụ hoặc nhiệm vụ không được gửi', codes: [], area: 'Rcs',
    meaning: 'Nút tạo bị mờ, hoặc có thông báo "Chưa cho phép tạo yêu cầu".',
    causes: ['Chưa chọn đủ quy trình và trạm yêu cầu', 'RCS chưa kết nối hoặc thiếu cấu hình chạy thật', 'Không có quy trình nào đã Publish và đang bật', 'Hệ thống đang ở chế độ bảo trì'],
    checks: ['Vận hành RCS: đọc từng dòng lý do trong khung "Chưa cho phép tạo yêu cầu"', 'Xem thanh thông báo bảo trì (nếu có)'],
    fixes: ['Xử lý từng lý do theo dòng (thường là kết nối RCS)', 'Nhờ Admin Publish hoặc bật quy trình nếu danh sách quy trình trống'],
    doNot: ['Không bấm tạo lặp nhiều lần'], escalate: 'Mọi điều kiện đã đủ mà vẫn không tạo được.', guide: 'Hướng dẫn mục 4.4',
  },
  {
    id: 'task-stuck', group: 'Task', title: 'Nhiệm vụ đứng yên lâu', codes: ['SUP_TASK_STUCK'], area: 'Task',
    meaning: 'Có nhiệm vụ chưa kết thúc nhưng không đổi trạng thái quá ngưỡng thời gian.',
    causes: ['Chờ AMR rảnh (mỗi AMR một nhiệm vụ)', 'Vị trí đích đang có rack hoặc đang được giữ', 'Chờ tín hiệu cho phép từ PLC của trạm', 'RCS chậm hoặc mất kết nối'],
    checks: ['Tra trạng thái nhiệm vụ ở Quản lý nhiệm vụ', 'Giám sát AGV: AMR có đang rảnh không', 'Giám sát PLC → Giám sát I/O: lọc trạm liên quan', 'Vị trí và tồn kho: vị trí đích còn rack hoặc đang được giữ chỗ không'],
    fixes: ['Xử lý nguyên nhân theo trạng thái (RCS, PLC, vị trí đích)', 'Hỏi Admin trước khi huỷ hoặc tạo lại nhiệm vụ'],
    doNot: ['Không tạo lại nhiều lần cùng một nhiệm vụ', 'Không giải phóng vị trí khi chưa kiểm tra rack thực tế'],
    escalate: 'Nhiệm vụ đứng yên dù RCS, PLC và AMR đều bình thường.', guide: 'Hướng dẫn mục 4.4 và 4.5',
  },
  {
    id: 'task-failed', group: 'Task', title: 'Nhiệm vụ thất bại', codes: ['SUP_TASK_FAILED'], area: 'Task',
    meaning: 'Có nhiệm vụ chuyển sang Thất bại trong 24 giờ gần đây.',
    causes: ['RCS từ chối hoặc báo lỗi', 'AMR gặp sự cố', 'PLC báo thất bại', 'Hết thời gian chờ'],
    checks: ['Mở nhiệm vụ để đọc lý do', 'Admin: Truy vết theo mã nhiệm vụ'],
    fixes: ['Xử lý nguyên nhân gốc (xe, PLC, RCS)', 'Kiểm tra vị trí rack thực tế rồi mới tạo lại nhiệm vụ'],
    doNot: ['Không tạo lại ngay khi chưa biết rack đang ở đâu'], escalate: 'Cùng một lỗi lặp lại.', guide: 'Hướng dẫn mục 4.10',
  },
  {
    id: 'station-held', group: 'Task', title: 'Trạm đáp ứng nhưng không chạy, hoặc bị giữ bởi lệnh cũ', codes: ['SUP_STATION_HELD'], area: 'Task',
    meaning: 'Một trạm đang bị giữ bởi giao dịch chưa kết thúc quá lâu, nên yêu cầu mới của trạm đó (hoặc của trạm đối ứng) bị từ chối với "STATION_REQUEST_OPEN" hoặc "PORT_BUSY".',
    causes: ['Lệnh cũ còn ở trạng thái "AMR đã được gán" dù bên RCS lệnh đã kết thúc hoặc đã bị hủy', 'Mất kết nối RCS lúc lệnh đang chạy nên WCS không nhận được kết quả', 'AMR hoặc PLC dừng giữa chừng'],
    checks: ['Xem dòng chẩn đoán: trạm, trạng thái, số phút bị giữ, mã lệnh', 'Nhiệm vụ & lệnh: tìm lệnh có mã trạm đó chưa kết thúc', 'Hỏi người phụ trách RCS lệnh đó còn trên RCS không', 'Kiểm tra rack thực tế tại trạm'],
    fixes: ['Admin hủy lệnh kẹt ở Nhiệm vụ & lệnh; nếu RCS báo lệnh đã kết thúc thì hủy cưỡng bức', 'Hủy không tự di chuyển rack hay sửa tồn kho: đối chiếu và điều chỉnh có ghi lý do nếu lệch', 'Quan trọng: yêu cầu đã bị từ chối khi trạm còn bị giữ sẽ KHÔNG tự được nhận lại. Tại trạm, hủy yêu cầu rồi đặt lại (tín hiệu yêu cầu về 0 rồi lên 1 hoặc 2)'],
    doNot: ['Không tự đánh dấu rack đã đến đích khi chưa thấy tận nơi', 'Không hủy lệnh đang có AMR mang rack giữa đường khi chưa hỏi người phụ trách hiện trường', SAFETY],
    escalate: 'Nhiều trạm cùng bị giữ, hoặc lệnh kẹt lặp lại nhiều lần.', guide: 'Hướng dẫn mục 4.4, 4.5 và 4.10',
  },
  {
    id: 'order-orphan', group: 'Task', title: 'Lệnh chờ ghép cặp nhưng trạm đã bỏ yêu cầu', codes: ['SUP_ORDER_ORPHAN'], area: 'Task',
    meaning: 'Có lệnh đang chờ (chưa tạo chặng, chưa gửi RCS) nhưng trạm tạo ra nó không còn đặt đúng yêu cầu đó nữa. Lệnh này không còn ai cần và có thể giữ chỗ trong hàng đợi.',
    causes: ['Trạm bỏ yêu cầu rồi chuyển sang yêu cầu khác (ví dụ từ đưa rack sang nhận rack)', 'Người vận hành tại trạm hủy yêu cầu'],
    checks: ['Xem dòng chẩn đoán: trạm, số phút chờ, mã lệnh', 'Giám sát PLC → Giám sát I/O: giá trị yêu cầu hiện tại của trạm'],
    fixes: ['Bản mới của WCS tự rút các lệnh loại này sau vài giây khi trạm bỏ yêu cầu', 'Với lệnh còn sót lại: Admin hủy lệnh ở Nhiệm vụ & lệnh (lệnh chưa gửi RCS nên hủy an toàn)'],
    doNot: ['Không hủy lệnh đã có AMR đang chạy', SAFETY],
    escalate: 'Lệnh mồ côi xuất hiện lặp lại sau khi đã cập nhật bản mới.', guide: 'Hướng dẫn mục 4.5',
  },
  {
    id: 'buffer-mismatch', group: 'Inventory', title: 'Buffer lệch giữa tồn kho và cảm biến rack', codes: ['SUP_BUFFER_MISMATCH'], area: 'Inventory',
    meaning: 'Tồn kho của WCS và cảm biến "có rack" của buffer nói khác nhau quá thời gian ổn định (mặc định 10 giây) trong lúc không có lệnh nào đang chạy tới buffer đó. WCS đã ghi một yêu cầu đối soát và đánh dấu buffer "cần đối soát" nên lệnh mới không được gửi tới đó.',
    causes: ['Có người lấy rack khỏi buffer hoặc đặt rack vào buffer bằng tay', 'Tồn kho nhập sai hoặc chưa cập nhật sau khi xử lý thủ công', 'Cảm biến hoặc bit PLC cấu hình sai (sai PLC hoặc sai địa chỉ bit)'],
    checks: ['Xem dòng chẩn đoán: buffer, tồn kho nói gì, cảm biến nói gì, số phút', 'Nhìn rack thực tế tại buffer', 'Cấu hình IO PLC → mục Buffer: PLC và bit của buffer đó đã đúng chưa', 'Tồn kho: buffer đang ghi có rack hay trống'],
    fixes: ['Nếu rack thực tế đã bị lấy đi hoặc thêm vào: Admin điều chỉnh tồn kho ở màn hình Tồn kho, có ghi lý do', 'Sau khi cảm biến khớp lại với tồn kho, Admin bấm "Đã xử lý" ở lịch sử đối soát buffer để mở lại buffer', 'Nếu thực tế đúng nhưng cảm biến sai: nhờ kỹ thuật kiểm tra bit và cảm biến'],
    doNot: ['Không tự xoá tồn kho để cho khớp với cảm biến', 'Không di chuyển rack khi AMR đang tới buffer đó', SAFETY],
    escalate: 'Lệch lặp lại ở cùng một buffer dù tồn kho và rack thực tế đã khớp (nghi cảm biến hoặc cấu hình bit).', guide: 'Hướng dẫn mục Tồn kho',
  },
  {
    id: 'request-confirm', group: 'Task', title: 'Yêu cầu chờ xử lý hoặc chờ xác nhận tạo lại', codes: [], area: 'Task',
    meaning: 'Ở trang Quy trình RCS theo PLC có số trong "Cần xử lý" hoặc "Chờ xác nhận tạo lại".',
    causes: ['Có bước cần người quyết định', 'Yêu cầu đã mất trên RCS hoặc sau khi khởi động lại'],
    checks: ['Mở từng dòng và đọc nội dung bước', 'Nhật ký thao tác: tìm "Nhận lại tín hiệu yêu cầu PLC"'],
    fixes: ['Kiểm tra rack thực tế tại trạm', 'Chỉ xác nhận tạo lại khi chắc chắn không có lệnh trùng; nếu không rõ, hỏi Admin'],
    doNot: ['Không xác nhận tạo lại khi chưa kiểm tra rack'], escalate: 'Không xác định được rack đang ở đâu.', guide: 'Hướng dẫn mục 4.5',
  },
  {
    id: 'reconcile', group: 'Inventory', title: 'Cần đối soát rack', codes: ['SUP_RECONCILE'], area: 'Inventory',
    meaning: 'Có nhiệm vụ mà hệ thống không chắc rack đã được giao đúng nên giữ lại chờ người xác nhận.',
    causes: ['Mất kết nối giữa chừng', 'Khởi động lại khi nhiệm vụ đang chạy', 'PLC báo hoàn thành nhưng chưa đủ bằng chứng rack đúng chỗ'],
    checks: ['Quản lý nhiệm vụ: bật bộ lọc "Cần đối soát"', 'Đến trạm xem rack thực tế đang ở đâu'],
    fixes: ['Xác minh rack tại chỗ rồi đối soát theo hướng dẫn của Admin (Admin là người xác nhận)'],
    doNot: ['Không bỏ qua và không xác nhận khi chưa thấy rack tận nơi'], escalate: 'Nhiều nhiệm vụ cần đối soát cùng lúc, hoặc không rõ nguyên nhân.', guide: 'Hướng dẫn mục 4.10',
  },
  {
    id: 'inventory-mismatch', group: 'Inventory', title: 'Tồn kho hoặc vị trí không khớp thực tế', codes: [], area: 'Inventory',
    meaning: 'Hệ thống báo vị trí có rack nhưng thực tế trống (hoặc ngược lại).',
    causes: ['Rack được chuyển tay', 'Nhiệm vụ lỗi giữa chừng', 'Chưa xác nhận lấy hoặc thả rack'],
    checks: ['Vị trí và tồn kho: bấm ô vị trí, xem "Nhật ký hoạt động gần nhất"', 'Nhiệm vụ liên quan có đang kẹt không'],
    fixes: ['Kiểm tra thực tế tại chỗ rồi điều chỉnh thủ công (có ghi nhật ký); hỏi Admin nếu không chắc'],
    doNot: ['Không điều chỉnh khi chưa nhìn thấy rack thực tế'], escalate: 'Lệch hàng loạt, không rõ nguyên nhân.', guide: 'Hướng dẫn mục 4.9',
  },
  {
    id: 'system-core', group: 'System', title: 'Cơ sở dữ liệu, bộ lập lịch hoặc lỗi hệ thống', codes: ['SUP_DB_DOWN', 'SUP_SCHEDULER_STALE', 'SUP_RECENT_ERRORS'], area: 'System,Log',
    meaning: 'Máy chủ WCS không truy cập được cơ sở dữ liệu, bộ lập lịch không chạy, hoặc nhật ký hệ thống có lỗi mới.',
    causes: ['Cơ sở dữ liệu dừng hoặc mất kết nối', 'Phần mềm mới chưa áp dụng cập nhật cơ sở dữ liệu', 'Máy chủ đang khởi động lại'],
    checks: ['Tổng quan: khối "Trạng thái vận hành trực tiếp"', 'Admin: Nhật ký hệ thống, nhóm Cơ sở dữ liệu'],
    fixes: ['Chờ vài phút nếu vừa khởi động lại rồi chẩn đoán lại', 'Nếu vẫn lỗi, báo kỹ thuật ngay và dừng tạo nhiệm vụ mới'],
    doNot: ['Không tự xoá dữ liệu hoặc khởi động lại cơ sở dữ liệu'], escalate: 'Báo ngay: lỗi cơ sở dữ liệu ảnh hưởng toàn bộ người dùng.', guide: 'Hướng dẫn mục 4.11',
  },
  {
    id: 'login', group: 'System', title: 'Không đăng nhập được hoặc bị đăng xuất', codes: [], 
    meaning: 'Không vào được hệ thống, hoặc bị đăng xuất bất ngờ.',
    causes: ['Gõ sai mật khẩu, Caps Lock hoặc bộ gõ tiếng Việt', 'Tài khoản bị khoá hoặc ngừng', 'Admin vừa đặt lại mật khẩu (các phiên khác bị đăng xuất)'],
    checks: ['Bấm "Hiện" để xem mật khẩu đang gõ', 'Hỏi Admin tình trạng tài khoản'],
    fixes: ['Tắt bộ gõ tiếng Việt khi nhập mật khẩu và thử lại', 'Nhờ Admin đặt lại mật khẩu (Operator không tự đặt lại được)'],
    doNot: ['Không dùng chung tài khoản; không gửi mật khẩu qua tin nhắn'], escalate: 'Cả nhóm cùng không đăng nhập được.', guide: 'Hướng dẫn mục 4.1',
  },
  {
    id: 'ui-stale', group: 'System', title: 'Giao diện chậm, trắng hoặc số liệu không cập nhật', codes: [], 
    meaning: 'Trang không tải, hoặc số liệu có vẻ cũ.',
    causes: ['Mất kênh "Thời gian thực" (mạng hoặc máy chủ khởi động lại)', 'Mất kết nối RCS hoặc PLC nên không có dữ liệu mới'],
    checks: ['Xem dòng "Thời gian thực" ở chân thanh bên', 'Xem hai nhãn PLC và RCS ở thanh trên'],
    fixes: ['Tải lại trang (F5)', 'Nếu nhãn PLC/RCS lỗi, làm theo đề xuất của mục tương ứng'],
    doNot: [], escalate: 'Cả nhóm cùng không vào được trang.', guide: 'Hướng dẫn mục 4.2',
  },
]

export const adviceForCode = (code: string): SupportAdvice | undefined => SUPPORT_ADVICE.find((a) => a.codes.includes(code))
