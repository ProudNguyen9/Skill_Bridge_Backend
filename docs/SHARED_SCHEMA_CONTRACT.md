# Hợp đồng schema dùng chung với DNTU.TeamWorkspace

Khi TeamWorkspace chạy ở chế độ `Integration:Mode = SkillBridge`, hai hệ thống dùng chung một SQL Server database với hai schema tách biệt:
- `dbo`: thuộc quyền quản lý migration của `Skill_Bridge_Backend`.
- `tw`: thuộc quyền quản lý migration của `Teamworkspace`.

## Danh sách bảng `dbo` thuộc hợp đồng

### Chỉ đọc từ TeamWorkspace (`SELECT`)
- `users`, `roles`, `user_roles`
- `student_profiles`, `lecturer_profiles`, `lecturer_assignments`
- `companies`, `company_members`
- `projects`, `project_members`, `project_milestones`, `workspace_settings`

### Bảng chiếu & liên kết mà TeamWorkspace ghi (`SELECT`, `INSERT`, `UPDATE`, `DELETE`)
- `project_tasks`
- `project_task_assignees`
- `task_comments`
- `task_checklist_items`
- `project_activities`
- `workspace_links`

## Quy tắc bắt buộc
1. Bất kỳ thay đổi schema nào trên các bảng trên phải chạy lại test hợp đồng schema ở `Teamworkspace/backend/tests/TeamWorkspace.Tests` (`SchemaContractTests`).
2. Với đề tài đã có bản ghi `workspace_links` (`Status = 'ACTIVE'`), SkillBridge **không** ghi trực tiếp vào `project_tasks` / `project_task_assignees` / `task_comments` / `task_checklist_items`; thao tác ghi phải chuyển tiếp sang TeamWorkspace Internal API.
3. Không cấp quyền DDL trên `dbo` cho tài khoản SQL của TeamWorkspace.
