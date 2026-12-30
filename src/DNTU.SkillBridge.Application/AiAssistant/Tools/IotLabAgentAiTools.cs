using System.Text.Json;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

/// <summary>
/// Quy tắc cấp công cụ chạy trên trình duyệt theo ứng dụng gọi (clientApp) và bề mặt đang mở (clientSurfaces).
/// Client SkillBridge giữ nguyên đúng 7 công cụ ui_* cũ; ui_drag và iot_* chỉ dành cho DNTU TeamWorkspace.
/// </summary>
public static class AiClientToolAvailability
{
    public const string TeamWorkspaceApp = "teamworkspace";
    public const string IotLabSurface = "iot-lab";
    public const string IotToolPrefix = "iot_";
    public const string NetLabSurface = "net-lab";
    public const string NetToolPrefix = "net_";
    public const string TwWorkspaceSurface = "tw-workspace";
    public const string TwToolPrefix = "tw_";
    public const string UiDragToolName = "ui_drag";

    private static readonly string[] TeamWorkspaceHiddenTools = ["navigate_and_spotlight_ui", "prefill_ui_form"];

    public static bool IsTeamWorkspace(string? clientApp) =>
        string.Equals(clientApp, TeamWorkspaceApp, StringComparison.OrdinalIgnoreCase);

    public static bool IsIotTool(string? toolName) =>
        !string.IsNullOrEmpty(toolName) && toolName.StartsWith(IotToolPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsNetTool(string? toolName) =>
        !string.IsNullOrEmpty(toolName) && toolName.StartsWith(NetToolPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsTwTool(string? toolName) =>
        !string.IsNullOrEmpty(toolName) && toolName.StartsWith(TwToolPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Công cụ thực thi ở trình duyệt (ui_*, iot_*, net_* hoặc tw_*) — dùng cho nén lịch sử và nhãn trạng thái.</summary>
    public static bool IsBrowserTool(string? toolName) =>
        !string.IsNullOrEmpty(toolName)
        && (toolName.StartsWith("ui_", StringComparison.OrdinalIgnoreCase) || IsIotTool(toolName) || IsNetTool(toolName) || IsTwTool(toolName));

    public static IReadOnlyCollection<string> NormalizeSurfaces(IEnumerable<string>? surfaces) =>
        surfaces is null
            ? []
            : surfaces
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToLowerInvariant())
                .Where(s => s.Length <= 40)
                .Distinct(StringComparer.Ordinal)
                .Take(8)
                .ToArray();

    public static bool HasIotSurface(IEnumerable<string>? surfaces) =>
        surfaces?.Any(s => string.Equals(s?.Trim(), IotLabSurface, StringComparison.OrdinalIgnoreCase)) == true;

    public static bool HasNetSurface(IEnumerable<string>? surfaces) =>
        surfaces?.Any(s => string.Equals(s?.Trim(), NetLabSurface, StringComparison.OrdinalIgnoreCase)) == true;

    public static bool HasTwSurface(IEnumerable<string>? surfaces) =>
        surfaces?.Any(s => string.Equals(s?.Trim(), TwWorkspaceSurface, StringComparison.OrdinalIgnoreCase)) == true;

    // iotAlreadyUsedInRun / twAlreadyUsedInRun / netAlreadyUsedInRun: giữ nguyên định nghĩa để lịch sử tool-call hợp lệ với LLM.
    public static bool IsAvailable(
        IAiTool tool,
        string? clientApp,
        IEnumerable<string>? surfaces,
        bool iotAlreadyUsedInRun = false,
        bool twAlreadyUsedInRun = false,
        bool netAlreadyUsedInRun = false)
    {
        var teamWorkspace = IsTeamWorkspace(clientApp);
        if (teamWorkspace && TeamWorkspaceHiddenTools.Any(n => string.Equals(n, tool.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (string.Equals(tool.Name, UiDragToolName, StringComparison.OrdinalIgnoreCase))
        {
            return teamWorkspace;
        }

        if (IsIotTool(tool.Name))
        {
            return teamWorkspace && (iotAlreadyUsedInRun || HasIotSurface(surfaces));
        }

        if (IsNetTool(tool.Name))
        {
            return teamWorkspace && (netAlreadyUsedInRun || HasNetSurface(surfaces));
        }

        if (IsTwTool(tool.Name))
        {
            return teamWorkspace && (twAlreadyUsedInRun || HasTwSurface(surfaces));
        }

        return true;
    }
}

/// <summary>Kéo thả phần tử trên giao diện TeamWorkspace (Kanban, lịch, Gantt, dashboard, sidebar).</summary>
public sealed class UiDragTool : ClientUiAgentToolBase
{
    public override string Name => AiClientToolAvailability.UiDragToolName;
    public override string Description => "Kéo thả phần tử [fromRef] sang đích [toRef] (thẻ Kanban sang cột khác, công việc sang ô ngày trên Lịch, sắp xếp lại mục) hoặc kéo lệch dx/dy pixel (thanh Gantt: dx dương = lùi ngày về sau). Phần tử kéo được có nhãn 'kéo được', đích thả có nhãn 'vùng thả' trong ảnh chụp trang. Trả về ảnh chụp trang mới để kiểm tra kết quả.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "fromRef": { "type": "integer", "description": "Số thứ tự [n] của phần tử cần kéo, lấy từ ảnh chụp trang mới nhất." },
            "toRef": { "type": "integer", "description": "Số thứ tự [n] của đích thả (cột, ô ngày, mục khác). Bỏ trống nếu dùng dx/dy." },
            "dx": { "type": "integer", "description": "Số pixel kéo theo chiều ngang (dương = sang phải). Chỉ dùng khi không có toRef." },
            "dy": { "type": "integer", "description": "Số pixel kéo theo chiều dọc (dương = xuống dưới). Chỉ dùng khi không có toRef." },
            "position": { "type": "string", "enum": ["before", "after", "inside"], "description": "Vị trí thả so với đích: trước, sau hoặc vào trong (mặc định inside)." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về thao tác kéo thả." }
          },
          "required": ["fromRef"]
        }
        """);
}

public sealed class IotReadTool : ClientUiAgentToolBase
{
    public override string Name => "iot_read";
    public override string Description => "Đọc trạng thái IoT Lab đang mở: tổng quan (board, linh kiện, dây, net, file, trạng thái mô phỏng, tóm tắt mô hình 3D), mô hình 3D chi tiết (vật thể, toạ độ, khe nối, linh kiện chưa gắn), trạng thái 3D trực tiếp lúc vận hành (môi trường, cảm biến, chấp hành, khí/khói, mực nước), code theo số dòng, log biên dịch, serial, mức chân GPIO, kết quả chấm bài. Luôn gọi trước khi sửa mạch/mô hình/code để biết id linh kiện, vật 3D và tên chân hiện có.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "sections": {
              "type": "array",
              "description": "Các phần cần đọc. Mặc định ['overview'].",
              "items": { "type": "string", "enum": ["overview", "model", "model_live", "code", "build_log", "serial", "pins", "grade", "mqtt"] }
            },
            "modelQuery": { "type": "string", "description": "Từ khóa lọc vật 3D khi sections có 'model' (lọc theo id, loại, tên hoặc id linh kiện)." },
            "offset": { "type": "integer", "description": "Vị trí bắt đầu khi đọc danh sách vật 3D (mặc định 0)." },
            "limit": { "type": "integer", "description": "Số vật 3D tối đa mỗi lần đọc (mặc định 80, tối đa 150)." },
            "file": { "type": "string", "description": "Tên file cần đọc khi sections có 'code' (mặc định sketch.ino)." },
            "fromLine": { "type": "integer", "description": "Dòng bắt đầu (từ 1) khi đọc code." },
            "toLine": { "type": "integer", "description": "Dòng kết thúc khi đọc code (mỗi lần tối đa 160 dòng)." },
            "tail": { "type": "integer", "description": "Số dòng cuối cần lấy cho build_log/serial/mqtt (mặc định 40, tối đa 120)." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          }
        }
        """);
}

public sealed class IotCatalogTool : ClientUiAgentToolBase
{
    public override string Name => "iot_catalog";
    public override string Description => "Tra danh mục IoT Lab theo kind: 'parts' (mặc định — linh kiện mạch và tên chân chính xác), 'model_items' (vật thể 3D kèm kích thước cm, khe nối chấp hành slots và thông số params), 'templates' (mẫu mô hình 3D dựng sẵn), 'labs' (toàn bộ bài lab mẫu kể cả lab 3D), 'materials' (vật liệu bề mặt và tấm đế). BẮT BUỘC tra trước khi nối dây hoặc nối khe 3D chưa biết.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "kind": {
              "type": "string",
              "enum": ["parts", "model_items", "templates", "labs", "materials"],
              "description": "Loại danh mục cần tra. Mặc định 'parts'."
            },
            "category": { "type": "string", "description": "Lọc theo tên danh mục vật 3D khi kind='model_items' (hỗ trợ tiếng Việt không dấu)." },
            "query": { "type": "string", "description": "Từ khóa tìm theo tên hoặc mã loại, ví dụ 'led', 'siêu âm', 'cửa', 'biệt thự', 'fomex'." },
            "types": { "type": "array", "description": "Danh sách mã loại cần xem chi tiết (chân linh kiện nếu kind='parts'; kích thước, slots, params nếu kind='model_items').", "items": { "type": "string" } },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          }
        }
        """);
}

public sealed class IotCircuitTool : ClientUiAgentToolBase
{
    public override string Name => "iot_circuit";
    public override string Description => "Sửa mạch 2D IoT Lab theo MỘT LÔ thao tác (hệ thống tự phóng to khung Mạch 2D + cột Linh kiện để người dùng thấy rõ Cú xóa mạch cũ, kéo thả từng linh kiện và kéo dây nối chân). Khi làm lại từ đầu trên bàn đã có mạch cũ, đặt op='clear_circuit' ở ĐẦU lô rồi add_part từng linh kiện và connect (hoặc auto_wire_part kèm id của từng linh kiện, KHÔNG để trống id). Chân viết dạng 'idLinhKiện:tênChân' (ví dụ 'esp1:GPIO4', 'dht1:DAT', 'relay1:IN'). Cả lô là một bước hoàn tác.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ops": {
              "type": "array",
              "description": "Danh sách thao tác thực hiện tuần tự (tối đa 40).",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["clear_circuit", "add_part", "move_part", "remove_part", "set_prop", "connect", "disconnect", "auto_wire_part", "auto_layout"], "description": "Loại thao tác (dùng clear_circuit ở đầu lô khi người dùng yêu cầu xóa mạch cũ làm lại từ đầu)." },
                  "id": { "type": "string", "description": "Id linh kiện. Với add_part: id muốn đặt (chữ thường, số, gạch dưới; ví dụ 'led1'); bỏ trống thì tự sinh. Với auto_wire_part: id linh kiện cần tự nối dây tới board." },
                  "type": { "type": "string", "description": "Mã loại linh kiện cho add_part (lấy từ iot_catalog), ví dụ 'esp32-devkit', 'led', 'resistor', 'button'." },
                  "x": { "type": "integer", "description": "Tọa độ x trên mạch (tùy chọn; bỏ trống để tự xếp chỗ trống)." },
                  "y": { "type": "integer", "description": "Tọa độ y trên mạch (tùy chọn)." },
                  "props": { "type": "string", "description": "Thuộc tính ban đầu cho add_part, viết dạng chuỗi JSON, ví dụ '{\"color\":\"green\"}'." },
                  "prop": { "type": "string", "description": "Tên thuộc tính cho set_prop, ví dụ 'color', 'ohms', 'distance'." },
                  "value": { "type": "string", "description": "Giá trị thuộc tính cho set_prop (số viết dạng chuỗi)." },
                  "from": { "type": "string", "description": "Chân đầu của dây cho connect/disconnect, dạng 'id:chân'." },
                  "to": { "type": "string", "description": "Chân cuối của dây cho connect/disconnect, dạng 'id:chân'." },
                  "color": { "type": "string", "description": "Màu dây (mã hex) cho connect, tùy chọn." }
                },
                "required": ["op"]
              }
            },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về mục đích của lô thao tác." }
          },
          "required": ["ops"]
        }
        """);
}

public sealed class IotModelTool : ClientUiAgentToolBase
{
    public override string Name => "iot_model";
    public override string Description => "Điều khiển toàn quyền Xưởng mô hình 3D IoT theo MỘT LÔ thao tác (tối đa 60 thao tác; người dùng thấy Cú kéo thả vật 3D, gắn thiết bị và nối khe chấp hành trực tiếp trên khung 3D với hiệu ứng mượt). Hỗ trợ nạp mẫu, chỉnh tấm đế, thêm/sửa/dời/xoay/xoá/nhân bản/nhóm/dán vật 3D, gắn linh kiện mạch lên 3D (kể cả cắm que đo nước/đất hoặc treo siêu âm bằng insertInto), gom board/relay/nguồn vào hộp iot-hub, nối khe chấp hành 3D↔mạch (link_slot) và đổi khung nhìn/camera/mặt cắt/vận hành/đi trong nhà (set_view). Kiểm tra hợp lệ toàn bộ lô trước khi áp dụng; cả lô là một bước hoàn tác Ctrl+Z.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ops": {
              "type": "array",
              "description": "Danh sách thao tác mô hình 3D thực hiện tuần tự (tối đa 60).",
              "items": {
                "type": "object",
                "properties": {
                  "op": {
                    "type": "string",
                    "enum": ["set_base", "clear_model", "load_template", "add_item", "update_item", "move_item", "rotate_item", "remove_item", "duplicate_item", "group_items", "ungroup_items", "weld_items", "mount_part", "mount_all_parts", "gather_hub", "link_slot", "unlink_slot", "show_all", "set_view"],
                    "description": "Loại thao tác trên mô hình 3D."
                  },
                  "id": { "type": "string", "description": "Id vật 3D (tự đặt cho add_item, hoặc id đích cho update/move/rotate/remove/link_slot/unlink_slot)." },
                  "ids": { "type": "array", "description": "Danh sách id vật 3D cho remove_item, duplicate_item, group_items, ungroup_items, weld_items.", "items": { "type": "string" } },
                  "type": { "type": "string", "description": "Mã loại vật dụng 3D cho add_item (lấy từ iot_catalog kind='model_items')." },
                  "name": { "type": "string", "description": "Tên hiển thị tùy chỉnh cho vật 3D." },
                  "templateId": { "type": "string", "description": "Mã mẫu mô hình 3D cho load_template (lấy từ iot_catalog kind='templates')." },
                  "w": { "type": "number", "description": "Chiều rộng tấm đế (cm, 10–200) cho set_base/clear_model." },
                  "d": { "type": "number", "description": "Chiều sâu tấm đế (cm, 10–200) cho set_base/clear_model." },
                  "mat": { "type": "string", "description": "Mã vật liệu cho tấm đế hoặc vật 3D (lấy từ iot_catalog kind='materials')." },
                  "color": { "type": "string", "description": "Màu hex '#rrggbb' cho vật 3D." },
                  "p": { "type": "array", "description": "Toạ độ [x, y, z] đơn vị cm (tâm đáy vật; tâm bàn = [0,0,0], mặt đất y=0).", "items": { "type": "number" } },
                  "dp": { "type": "array", "description": "Độ dịch chuyển [dx, dy, dz] đơn vị cm cho move_item/duplicate_item.", "items": { "type": "number" } },
                  "r": { "type": "array", "description": "Góc xoay [rx, ry, rz] độ theo thứ tự YXZ. Cảm biến nhìn theo trục +Y riêng.", "items": { "type": "number" } },
                  "yaw": { "type": "number", "description": "Góc xoay quanh trục đứng Y (độ), viết tắt cho r=[0,yaw,0]." },
                  "deg": { "type": "number", "description": "Số độ xoay cộng thêm quanh trục đứng Y cho rotate_item." },
                  "s": { "type": "array", "description": "Kích thước [rộng, cao, sâu] đơn vị cm.", "items": { "type": "number" } },
                  "params": { "type": "string", "description": "Thông số vật dạng chuỗi JSON object, ví dụ '{\"dw\":8,\"open\":40,\"text\":\"GARA\"}'." },
                  "links": { "type": "string", "description": "Khe nối chấp hành ban đầu dạng chuỗi JSON object, ví dụ '{\"drive\":\"servo1\"}'." },
                  "group": { "type": "string", "description": "Tên/mã nhóm cho group_items hoặc add_item/update_item." },
                  "hidden": { "type": "boolean", "description": "Ẩn/hiện vật 3D." },
                  "locked": { "type": "boolean", "description": "Khoá/mở khoá vị trí vật 3D." },
                  "drop": { "type": "boolean", "description": "Tự hạ vật xuống chạm mặt đỡ bên dưới (giống phím G)." },
                  "stand": { "type": "boolean", "description": "Dựng đứng / đặt nằm vật cho rotate_item (giống phím T)." },
                  "moveGroup": { "type": "boolean", "description": "Dời cả khối dán cùng group cho move_item." },
                  "rotateGroup": { "type": "boolean", "description": "Xoay cả khối dán cùng group cho rotate_item." },
                  "part": { "type": "string", "description": "Id linh kiện trong mạch cho mount_part hoặc link_slot." },
                  "slot": { "type": "string", "description": "Tên khe chấp hành cho link_slot/unlink_slot (tra bằng iot_catalog kind='model_items')." },
                  "insertInto": { "type": "string", "description": "Id bình nước/luống đất để cắm cảm biến nước/ẩm đất hoặc treo siêu âm phía trên miệng bình." },
                  "scale": { "type": "number", "description": "Tỉ lệ hiển thị linh kiện trên 3D so với cỡ thật (10–100%)." },
                  "auto": { "type": "boolean", "description": "Cho phép cảm biến tự đo từ vật thể và môi trường 3D." },
                  "range": { "type": "number", "description": "Khoảng phát hiện (cm, 2–30) cho cảm biến ir-obstacle." },
                  "gatherHub": { "type": "boolean", "description": "Gom board/relay/nguồn vào hộp iot-hub sau khi gắn toàn bộ linh kiện (mount_all_parts)." },
                  "bench": { "type": "string", "enum": ["circuit", "model", "both"], "description": "Khung hiển thị cho set_view." },
                  "operate": { "type": "boolean", "description": "Chế độ Vận hành (true) hoặc Lắp ghép (false) cho set_view." },
                  "camera": { "type": "string", "enum": ["iso", "top", "front", "side", "focus"], "description": "Góc nhìn camera 3D cho set_view." },
                  "zoom": { "type": "number", "description": "Hệ số khoảng cách camera (0.3–2.0; ví dụ 0.5 để zoom sát cận cảnh thiết bị)." },
                  "focusIds": { "type": "array", "description": "Danh sách id vật để phóng camera tới khi camera='focus'.", "items": { "type": "string" } },
                  "expand": { "type": "boolean", "description": "Phóng to khu test toàn màn hình (true) hoặc thu nhỏ (false) cho set_view." },
                  "inspector": { "type": "boolean", "description": "Hiện/ẩn bảng thông số bên phải xưởng 3D cho set_view." },
                  "liftRoof": { "type": "boolean", "description": "Nhấc mái nhà để nhìn vào bên trong." },
                  "showWires": { "type": "boolean", "description": "Hiện/ẩn dây cáp 3D." },
                  "cutAxis": { "type": "string", "enum": ["off", "x", "y", "z"], "description": "Bật/tắt mặt cắt mô hình 3D." },
                  "cutAt": { "type": "number", "description": "Vị trí mặt cắt (cm)." },
                  "cutFlip": { "type": "boolean", "description": "Đảo phía nhìn mặt cắt (chỉ x/z)." },
                  "walk": { "type": "boolean", "description": "Bật/tắt chế độ đi bộ góc nhìn thứ nhất trong nhà." }
                },
                "required": ["op"]
              }
            },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về mục đích của lô thao tác 3D." }
          },
          "required": ["ops"]
        }
        """);
}

public sealed class IotCodeTool : ClientUiAgentToolBase
{
    public override string Name => "iot_code";
    public override string Description => "Sửa code Arduino trong IoT Lab theo MỘT LÔ thao tác (người dùng thấy Cú gõ code vào trình soạn thảo). Dùng write_file cho file mới hoặc ngắn (tối đa khoảng 120 dòng mỗi lần; file dài hơn thì viết phần đầu rồi dùng append). Dùng replace_text (tìm–thay đúng một chỗ) hoặc replace_lines để sửa một đoạn mà không ghi lại cả file. Trong chuỗi C dùng \\n như code Arduino bình thường. Kết quả trả về số dòng từng file và lỗi nếu thao tác không khớp.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ops": {
              "type": "array",
              "description": "Danh sách thao tác thực hiện tuần tự (tối đa 12).",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["write_file", "append", "replace_text", "replace_lines", "delete_file", "open_file", "set_libs"], "description": "Loại thao tác." },
                  "file": { "type": "string", "description": "Tên file (mặc định sketch.ino). File mới chỉ gồm chữ, số, dấu chấm, gạch; đuôi .ino/.h/.cpp." },
                  "content": { "type": "string", "description": "Nội dung cho write_file (toàn bộ file), append (nối vào cuối) hoặc replace_lines (đoạn thay thế)." },
                  "find": { "type": "string", "description": "Đoạn văn bản cần tìm cho replace_text — phải khớp chính xác và chỉ xuất hiện đúng một lần." },
                  "replace": { "type": "string", "description": "Đoạn thay thế cho replace_text." },
                  "fromLine": { "type": "integer", "description": "Dòng bắt đầu (từ 1) cho replace_lines." },
                  "toLine": { "type": "integer", "description": "Dòng kết thúc (bao gồm) cho replace_lines." },
                  "libs": { "type": "string", "description": "Danh sách thư viện Arduino cho set_libs, cách nhau bởi dấu phẩy, ví dụ 'Servo,DHT sensor library'." }
                },
                "required": ["op"]
              }
            },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về thay đổi code." }
          },
          "required": ["ops"]
        }
        """);
}

public sealed class IotSimTool : ClientUiAgentToolBase
{
    public override string Name => "iot_sim";
    public override string Description => "Điều khiển mô phỏng IoT Lab: run (biên dịch và chạy — chờ tới khi chạy hoặc lỗi, trả về lỗi biên dịch dạng file:dòng nếu có; nếu dự án có mô hình 3D sẽ tự mở khung 3D ở chế độ Vận hành), stop, restart, status (xem đang biên dịch/chạy/lỗi), grade (chấm bài theo tiêu chí bài lab 2D hoặc 3D đang nạp, chỉ khi đang chạy), save (lưu lên máy chủ), load_lab (nạp bài lab mẫu 2D hoặc 3D như 'model-parking', 'model-tank', 'model-house', 'model-home' — GHI ĐÈ toàn bộ mạch, mô hình 3D và code, hệ thống sẽ hỏi người dùng), undo, redo.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["run", "stop", "restart", "status", "grade", "save", "load_lab", "undo", "redo"], "description": "Hành động cần thực hiện." },
            "labId": { "type": "string", "description": "Mã bài lab mẫu (2D hoặc 3D) cho load_lab hoặc để chấm theo tiêu chí bài đó khi grade (ví dụ 'blink', 'btn-led', 'model-parking', 'model-tank', 'model-house', 'model-home')." },
            "waitSeconds": { "type": "integer", "description": "Số giây tối đa chờ kết quả cho run/restart (mặc định 75, tối đa 100). Nếu hết thời gian mà vẫn đang biên dịch, gọi lại với action='status'." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          },
          "required": ["action"]
        }
        """);
}

public sealed class IotInteractTool : ClientUiAgentToolBase
{
    public override string Name => "iot_interact";
    public override string Description => "Tác động lên linh kiện mạch và thế giới mô hình 3D như người dùng thật theo một lô hành động: nhấn nút, đặt giá trị cảm biến, bật/tắt cảm biến số, bấm phím keypad, bấm nút remote hồng ngoại, quẹt thẻ RFID, gửi serial, publish MQTT, chờ, đo điện áp; cùng các hành động thế giới 3D: set_env (ánh sáng, mưa, nhiệt độ, độ ẩm), move_model_item (kéo xe/người/vật cản/lửa tới vị trí 3D mới có hoạt ảnh), toggle_model_item (châm/dập lửa, mở/khoá bình ga, bật/tắt cửa/đèn tay), reset_world (đưa thế giới 3D về ban đầu). Kết quả trả về các dòng serial mới, mức chân GPIO và trạng thái 3D live.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "actions": {
              "type": "array",
              "description": "Danh sách hành động thực hiện tuần tự (tối đa 12).",
              "items": {
                "type": "object",
                "properties": {
                  "type": { "type": "string", "enum": ["press_button", "set_value", "toggle", "keypad", "ir_remote", "rfid_tap", "serial_write", "mqtt_publish", "wait", "measure", "set_env", "move_model_item", "toggle_model_item", "reset_world"], "description": "Loại hành động." },
                  "part": { "type": "string", "description": "Id linh kiện bị tác động (nút, cảm biến, keypad, thẻ RFID...)." },
                  "item": { "type": "string", "description": "Id vật 3D cho move_model_item hoặc toggle_model_item (ví dụ xe, người, đám cháy, bình ga, cửa)." },
                  "p": { "type": "array", "description": "Toạ độ [x, y, z] (cm) đích cho move_model_item.", "items": { "type": "number" } },
                  "light": { "type": "number", "description": "Ánh sáng môi trường 3D (0–100%, 10=đêm, 80=ngày) cho set_env." },
                  "rain": { "type": "number", "description": "Cường độ mưa môi trường 3D (0–100%) cho set_env." },
                  "temp": { "type": "number", "description": "Nhiệt độ môi trường 3D (0–60 °C) cho set_env." },
                  "hum": { "type": "number", "description": "Độ ẩm không khí môi trường 3D (0–100%) cho set_env." },
                  "prop": { "type": "string", "description": "Tên thuộc tính cho set_value/toggle, ví dụ 'distance', 'temp', 'hum', 'value', 'lux', 'on'." },
                  "value": { "type": "string", "description": "Giá trị cho set_value (số viết dạng chuỗi) hoặc mã hex NEC cho ir_remote." },
                  "key": { "type": "string", "description": "Phím cho keypad (0-9, A-D, *, #) hoặc nhãn nút remote cho ir_remote." },
                  "text": { "type": "string", "description": "Chuỗi gửi vào serial cho serial_write." },
                  "topic": { "type": "string", "description": "Topic MQTT cho mqtt_publish." },
                  "payload": { "type": "string", "description": "Nội dung MQTT cho mqtt_publish." },
                  "ms": { "type": "integer", "description": "Số mili-giây: thời gian giữ nút cho press_button (mặc định 250) hoặc thời gian chờ cho wait (tối đa 5000)." },
                  "pin": { "type": "string", "description": "Chân đo que đỏ cho measure, dạng 'id:chân'." },
                  "pin2": { "type": "string", "description": "Chân đo que đen cho measure (bỏ trống = so với GND)." }
                },
                "required": ["type"]
              }
            },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          },
          "required": ["actions"]
        }
        """);
}
