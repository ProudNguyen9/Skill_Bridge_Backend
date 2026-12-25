using System.Text.Json;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed class TwReadProjectContextTool : ClientUiAgentToolBase
{
    public override string Name => "tw_read_project_context";
    public override string Description => "Đọc ngữ cảnh đầy đủ của project TeamWorkspace đang mở: thông tin project, ngày giờ hiện tại (todayIso, múi giờ +07:00), các trạng thái Kanban (states), thành viên (members), mốc bàn giao (milestones), sprint (sprints), release, công việc hiện có (items), trang Wiki (pages), lịch họp SkillBridge đã đồng bộ và quyền thao tác. LUÔN gọi tool này TRƯỚC khi đề xuất bản nháp kế hoạch, tạo task hàng loạt hoặc đặt lịch họp.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "includeItems": { "type": "boolean", "description": "Có kèm danh sách công việc hiện có không (mặc định true)." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt cho người dùng biết Cú đang đọc gì." }
          }
        }
        """);
}

public sealed class TwCommitPlanTool : ClientUiAgentToolBase
{
    public override string Name => "tw_commit_plan";
    public override string Description => "Gắn kế hoạch cộng tác (mốc bàn giao, sprint, release, công việc hàng loạt, trang Wiki và/hoặc lịch họp dự án) vào project TeamWorkspace đang mở. CHỈ gọi SAU KHI đã trình bày bản nháp kế hoạch cho người dùng, cùng người dùng tinh chỉnh (nếu có) và nhận được sự đồng ý chốt rõ ràng (ví dụ 'chốt đi', 'đồng ý', 'gắn vào dự án'). Hệ thống sẽ luôn hiện hộp xác nhận tổng hợp chi tiết trước khi ghi dữ liệu.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "planSummary": { "type": "string", "description": "Tóm tắt ngắn gọn kế hoạch sẽ gắn vào dự án." },
            "milestones": {
              "type": "array",
              "description": "Danh sách mốc bàn giao cần tạo (hoặc tái sử dụng nếu trùng tên).",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "description": { "type": "string" },
                  "dueDate": { "type": "string", "description": "Ngày hạn YYYY-MM-DD" }
                },
                "required": ["name"]
              }
            },
            "sprints": {
              "type": "array",
              "description": "Danh sách Sprint cần tạo (hoặc tái sử dụng nếu trùng tên).",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "description": { "type": "string" },
                  "startDate": { "type": "string", "description": "YYYY-MM-DD" },
                  "endDate": { "type": "string", "description": "YYYY-MM-DD" }
                },
                "required": ["name"]
              }
            },
            "releases": {
              "type": "array",
              "description": "Danh sách phiên bản phát hành cần tạo.",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "version": { "type": "string" },
                  "releaseDate": { "type": "string", "description": "YYYY-MM-DD" },
                  "status": { "type": "string", "enum": ["Planned", "Released"] }
                },
                "required": ["name"]
              }
            },
            "items": {
              "type": "array",
              "description": "Danh sách công việc (task) cần tạo.",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string" },
                  "description": { "type": "string" },
                  "priority": { "type": "string", "enum": ["Urgent", "High", "Medium", "Low", "None"] },
                  "stateName": { "type": "string", "description": "Tên cột trạng thái (nếu bỏ trống dùng cột mặc định)." },
                  "startDate": { "type": "string", "description": "YYYY-MM-DD" },
                  "dueDate": { "type": "string", "description": "YYYY-MM-DD" },
                  "estimatePoints": { "type": "integer", "minimum": 0, "maximum": 100 },
                  "milestoneName": { "type": "string", "description": "Tên mốc bàn giao để gắn task vào." },
                  "sprintName": { "type": "string", "description": "Tên Sprint để gắn task vào." },
                  "releaseName": { "type": "string", "description": "Tên Release để gắn task vào." },
                  "assigneeNames": {
                    "type": "array",
                    "items": { "type": "string" },
                    "description": "Tên hiển thị, email hoặc userId của thành viên phụ trách."
                  }
                },
                "required": ["title"]
              }
            },
            "wikiPages": {
              "type": "array",
              "description": "Danh sách trang Wiki kế hoạch cần tạo.",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string" },
                  "contentHtml": { "type": "string", "description": "Nội dung HTML an toàn (h2, h3, p, ul, li, strong, table)." }
                },
                "required": ["title", "contentHtml"]
              }
            },
            "meetings": {
              "type": "array",
              "description": "Danh sách buổi họp dự án (đồng bộ sang Lịch TeamWorkspace & SkillBridge).",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string" },
                  "description": { "type": "string" },
                  "startAtIso": { "type": "string", "description": "Thời gian bắt đầu ISO-8601 trong tương lai (vd: 2026-12-26T14:00:00+07:00)." },
                  "durationMinutes": { "type": "integer", "minimum": 15, "maximum": 240 },
                  "meetingUrl": { "type": "string", "description": "Chỉ truyền nếu người dùng cung cấp link HTTPS Meet/Teams/Zoom hợp lệ." }
                },
                "required": ["title", "startAtIso"]
              }
            },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về việc gắn kế hoạch." }
          },
          "required": ["planSummary"]
        }
        """);
}

public sealed class TwScheduleMeetingTool : ClientUiAgentToolBase
{
    public override string Name => "tw_schedule_meeting";
    public override string Description => "Đặt 1 buổi họp dự án (lưu vào SkillBridge và đồng bộ thẳng lên tab Lịch của TeamWorkspace). CHỈ gọi sau khi đã thống nhất tiêu đề, ngày giờ và thời lượng với người dùng. Luôn hiện hộp xác nhận trước khi tạo.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string" },
            "description": { "type": "string" },
            "startAtIso": { "type": "string", "description": "Thời gian bắt đầu ISO-8601 trong tương lai (vd: 2026-12-26T14:00:00+07:00)." },
            "durationMinutes": { "type": "integer", "minimum": 15, "maximum": 240 },
            "meetingUrl": { "type": "string", "description": "Chỉ truyền nếu người dùng cung cấp link HTTPS Meet/Teams/Zoom hợp lệ." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          },
          "required": ["title", "startAtIso"]
        }
        """);
}
