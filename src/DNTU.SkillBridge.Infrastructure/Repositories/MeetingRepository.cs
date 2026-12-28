using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using System.Text.Json;
using DNTU.SkillBridge.Application.Meetings;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Domain.Applications;
using DNTU.SkillBridge.Domain.Companies;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Lecturers;
using DNTU.SkillBridge.Domain.Meetings;
using DNTU.SkillBridge.Domain.Notifications;
using DNTU.SkillBridge.Domain.Workspaces;
using DNTU.SkillBridge.Infrastructure.Persistence;
using DNTU.SkillBridge.Application.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

public sealed class MeetingRepository(
    AppDbContext dbContext,
    INotificationWriter? notificationWriter = null,
    ITeamWorkspaceForwarder? forwarder = null) : IMeetingRepository
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> ConversionLocks = new();

    public async Task<MeetingResponse?> CreateAsync(Guid userId, Guid projectId, CreateMeetingRequest request, CancellationToken cancellationToken)
    {
        var startAt = request.ResolvedStartAt;
        var endAt = request.ResolvedEndAt;
        var externalUrl = request.ResolvedUrl;

        var canSchedule = await CanScheduleAsync(userId, projectId, cancellationToken);
        var futureRange = IsFutureUtcRange(startAt, endAt);
        if (!canSchedule || !futureRange)
        {
            Console.Error.WriteLine($"[MeetingRepository] Create blocked: canSchedule={canSchedule}, futureRange={futureRange}, startAt={startAt:O} (offset={startAt.Offset}), endAt={endAt:O}, user={userId}, project={projectId}");
            return null;
        }
        var participantIds = request.ParticipantStudentIds?.Distinct().ToArray() ?? [];
        if (participantIds.Length == 0)
        {
            // Default participants to the active members; a project that has none yet (company
            // scheduling ahead of student onboarding) still gets the meeting with an empty roster.
            participantIds = await dbContext.ProjectMembers
                .Where(m => m.ProjectId == projectId && m.IsActive)
                .Select(m => m.StudentId)
                .ToArrayAsync(cancellationToken);
        }
        if (participantIds.Length > 0 && !await AreActiveMembersAsync(projectId, participantIds, cancellationToken)) return null;

        try
        {
            var meeting = new ProjectMeeting(projectId, request.Title, request.Description, startAt, endAt, externalUrl);
            dbContext.ProjectMeetings.Add(meeting);
            foreach (var studentId in participantIds) dbContext.MeetingParticipants.Add(new MeetingParticipant(meeting.Id, studentId));
            AddEvent(meeting, participantIds, "MEETING_CREATED", userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            // Thông báo ngay cho sinh viên được mời họp (nhắc hẹn tức thì, ngoài reminder 30 phút).
            await NotifyStudentParticipantsAsync(
                meeting.Id,
                participantIds,
                "MEETING_SCHEDULED",
                $"Cuộc họp “{request.Title}” đã được lên lịch — {startAt.ToLocalTime():HH:mm dd/MM}",
                $"/student/meetings?focus={meeting.Id}",
                cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Map(meeting);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Schedules the online interview for an application (candidate is NOT a project member yet),
    /// or reschedules the existing interview meeting. One interview meeting per application.
    /// </summary>
    public async Task<(MeetingOutcome Outcome, MeetingResponse? Meeting)> CreateOrRescheduleInterviewAsync(Guid companyUserId, Guid companyId, Guid applicationId, CreateInterviewMeetingRequest request, CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications.AsNoTracking()
            .Include(item => item.Project)
            .SingleOrDefaultAsync(item => item.Id == applicationId && item.Project.CompanyId == companyId, cancellationToken);
        if (application is null) return (MeetingOutcome.NotFound, null);
        if (application.Status is not (ApplicationStatus.PENDING or ApplicationStatus.SHORTLISTED)) return (MeetingOutcome.Invalid, null);

        var startAt = request.ResolvedStartAt;
        var endAt = startAt.AddMinutes(request.ResolvedDurationMinutes);
        var externalUrl = request.ResolvedUrl;
        if (!IsFutureUtcRange(startAt, endAt)) return (MeetingOutcome.Invalid, null);

        try
        {
            var existingMeeting = await dbContext.ProjectMeetings.SingleOrDefaultAsync(item => item.ApplicationId == applicationId, cancellationToken);
            var isReschedule = existingMeeting is not null;
            var meeting = existingMeeting ?? new ProjectMeeting(application.ProjectId, application.Id, BuildInterviewMeetingTitle(application), $"Lịch phỏng vấn ứng viên cho đề tài {application.Project.Title}.", startAt, endAt, externalUrl);

            if (isReschedule)
            {
                meeting!.Update(meeting.Title, meeting.Description, startAt, endAt, externalUrl);
                application = await dbContext.Applications.SingleAsync(item => item.Id == applicationId, cancellationToken);
            }
            else
            {
                application = await dbContext.Applications.SingleAsync(item => item.Id == applicationId, cancellationToken);
                dbContext.ProjectMeetings.Add(meeting);
                dbContext.MeetingParticipants.Add(new MeetingParticipant(meeting.Id, application.StudentId));
            }

            application.SetInterviewScheduleNote(BuildInterviewScheduleNote(startAt, request.ResolvedDurationMinutes, externalUrl, request.Note));
            AddEvent(meeting, [application.StudentId], isReschedule ? "MEETING_UPDATED" : "MEETING_CREATED", companyUserId);

            var candidateUserId = await dbContext.StudentProfiles.Where(student => student.Id == application.StudentId).Select(student => student.UserId).SingleOrDefaultAsync(cancellationToken);
            if (candidateUserId != Guid.Empty)
            {
                notificationWriter?.Add(new NotificationMessage(candidateUserId, isReschedule ? "APPLICATION_INTERVIEW_RESCHEDULED" : "APPLICATION_INTERVIEW_SCHEDULED",
                    isReschedule ? "Lịch phỏng vấn đã được thay đổi" : "Bạn có lịch phỏng vấn online",
                    JsonSerializer.Serialize(new
                    {
                        applicationId = application.Id,
                        meetingId = meeting.Id,
                        projectId = application.ProjectId,
                        startAt,
                        meetingUrl = meeting.ExternalUrl,
                        note = application.InterviewScheduleNote
                    })));
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return (MeetingOutcome.Success, Map(meeting));
        }
        catch (InvalidOperationException)
        {
            return (MeetingOutcome.Invalid, null);
        }
        catch (ArgumentException)
        {
            return (MeetingOutcome.Invalid, null);
        }
    }

    private static string BuildInterviewMeetingTitle(DNTU.SkillBridge.Domain.Applications.Application application) => $"Phỏng vấn: {application.Project.Title}";

    private static string BuildInterviewScheduleNote(DateTimeOffset startAt, int durationMinutes, string? externalUrl, string? note)
    {
        var utc = startAt.ToUniversalTime();
        var schedule = $"Phỏng vấn online lúc {utc.ToString("HH:mm", CultureInfo.InvariantCulture)} ngày {utc.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} (giờ hệ thống), thời lượng {durationMinutes} phút";
        if (!string.IsNullOrWhiteSpace(externalUrl)) schedule += $" — link: {externalUrl}";
        return string.IsNullOrWhiteSpace(note) ? schedule : $"{note} ({schedule})";
    }

    public async Task<IReadOnlyCollection<MeetingResponse>?> ListAsync(Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        if (!await CanReadAsync(userId, projectId, cancellationToken)) return null;
        return await dbContext.ProjectMeetings.AsNoTracking().Where(meeting => meeting.ProjectId == projectId).OrderBy(meeting => meeting.StartAt).ThenBy(meeting => meeting.Id)
            .Select(meeting => new MeetingResponse(meeting.Id, meeting.ProjectId, meeting.Title, meeting.Description, meeting.StartAt, meeting.EndAt, meeting.ExternalUrl, meeting.ExternalLinkType, meeting.ReminderState, meeting.CreatedAt, meeting.MeetingType, meeting.ApplicationId))
            .ToListAsync(cancellationToken);
    }

    public async Task<MeetingResponse?> GetAsync(Guid userId, Guid meetingId, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        return meeting is not null && await CanReadMeetingAsync(userId, meeting, cancellationToken) ? Map(meeting) : null;
    }

    public async Task<MeetingResponse?> UpdateAsync(Guid userId, Guid meetingId, UpdateMeetingRequest request, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        var startAt = request.ResolvedStartAt;
        var endAt = request.ResolvedEndAt;
        var externalUrl = request.ResolvedUrl;
        if (meeting is null || !await CanManageAsync(userId, meeting.ProjectId, cancellationToken) || !IsFutureUtcRange(startAt, endAt)) return null;

        var originalStartAt = meeting.StartAt;
        try
        {
            meeting.Update(request.Title, request.Description, startAt, endAt, externalUrl);
            var participantIds = await dbContext.MeetingParticipants.Where(item => item.MeetingId == meeting.Id).Select(item => item.StudentId).ToArrayAsync(cancellationToken);
            AddEvent(meeting, participantIds, "MEETING_UPDATED", userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            // Dời lịch họp → nhắc người tham gia ngay.
            if (originalStartAt != startAt)
            {
                await NotifyStudentParticipantsAsync(
                    meeting.Id,
                    participantIds,
                    "MEETING_RESCHEDULED",
                    $"Cuộc họp “{request.Title}” đã dời sang {startAt.ToLocalTime():HH:mm dd/MM}",
                    $"/student/meetings?focus={meeting.Id}",
                    cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            return Map(meeting);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid meetingId, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null || !await CanManageAsync(userId, meeting.ProjectId, cancellationToken)) return false;

        meeting.CancelReminder();
        var participantIds = await dbContext.MeetingParticipants.Where(item => item.MeetingId == meeting.Id).Select(item => item.StudentId).ToArrayAsync(cancellationToken);
        AddEvent(meeting, participantIds, "MEETING_CANCELLED", userId);
        dbContext.ProjectMeetings.Remove(meeting);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Hủy họp → nhắc ngay người tham gia để không đứng chờ phòng trống.
        await NotifyStudentParticipantsAsync(
            meeting.Id,
            participantIds,
            "MEETING_CANCELLED",
            $"Cuộc họp “{meeting.Title}” đã bị hủy",
            "/student/meetings",
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyCollection<MeetingParticipantResponse>?> GetParticipantsAsync(Guid userId, Guid meetingId, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null || !await CanReadMeetingAsync(userId, meeting, cancellationToken)) return null;
        return await dbContext.MeetingParticipants.AsNoTracking().Where(item => item.MeetingId == meetingId).OrderBy(item => item.StudentId)
            .Select(item => new MeetingParticipantResponse(item.StudentId, item.AttendanceStatus, item.UpdatedAt)).ToListAsync(cancellationToken);
    }

    public async Task<bool> UpdateAttendanceAsync(Guid userId, Guid meetingId, UpdateAttendanceRequest request, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null || !await CanManageAsync(userId, meeting.ProjectId, cancellationToken) || !Enum.IsDefined(request.AttendanceStatus)) return false;
        var participant = await dbContext.MeetingParticipants.SingleOrDefaultAsync(item => item.MeetingId == meetingId && item.StudentId == request.StudentId, cancellationToken);
        if (participant is null) return false;

        participant.SetAttendance(request.AttendanceStatus);
        dbContext.ProjectActivities.Add(new ProjectActivity(meeting.ProjectId, "MEETING_ATTENDANCE_UPDATED", userId,
            JsonSerializer.Serialize(new { meetingId, studentId = request.StudentId, attendanceStatus = request.AttendanceStatus })));
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<(MeetingOutcome Outcome, MeetingMinutesResponse? Minutes)> GetMinutesAsync(Guid userId, Guid meetingId, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null) return (MeetingOutcome.NotFound, null);
        if (!await CanReadMeetingAsync(userId, meeting, cancellationToken)) return (MeetingOutcome.Forbidden, null);
        var minute = await dbContext.MeetingMinutes.AsNoTracking().SingleOrDefaultAsync(item => item.MeetingId == meetingId, cancellationToken);
        return minute is null ? (MeetingOutcome.NotFound, null) : (MeetingOutcome.Success, Map(minute));
    }

    public async Task<(MeetingOutcome Outcome, MeetingMinutesResponse? Minutes)> UpsertMinutesAsync(Guid userId, Guid meetingId, UpsertMeetingMinutesRequest request, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null) return (MeetingOutcome.NotFound, null);
        if (!await CanManageAsync(userId, meeting.ProjectId, cancellationToken)) return (MeetingOutcome.Forbidden, null);

        try
        {
            var minute = await dbContext.MeetingMinutes.SingleOrDefaultAsync(item => item.MeetingId == meetingId, cancellationToken);
            if (minute is null)
            {
                minute = new MeetingMinute(meetingId, request.Content, userId);
                dbContext.MeetingMinutes.Add(minute);
            }
            else
            {
                dbContext.MeetingMinuteRevisions.Add(new MeetingMinuteRevision(minute.Id, minute.Content, minute.UpdatedByUserId));
                minute.Update(request.Content, userId);
            }

            AddActivity(meeting.ProjectId, "MEETING_MINUTES_UPDATED", userId, new { meetingId, minuteId = minute.Id });
            await dbContext.SaveChangesAsync(cancellationToken);
            return (MeetingOutcome.Success, Map(minute));
        }
        catch (ArgumentException)
        {
            return (MeetingOutcome.Invalid, null);
        }
    }

    public async Task<(MeetingOutcome Outcome, IReadOnlyCollection<MeetingActionItemResponse>? Items)> ListActionItemsAsync(Guid userId, Guid meetingId, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null) return (MeetingOutcome.NotFound, null);
        if (!await CanReadMeetingAsync(userId, meeting, cancellationToken)) return (MeetingOutcome.Forbidden, null);
        var items = await dbContext.MeetingActionItems.AsNoTracking().Where(item => item.MeetingId == meetingId).OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).ToListAsync(cancellationToken);
        return (MeetingOutcome.Success, items.Select(Map).ToList());
    }

    public async Task<(MeetingOutcome Outcome, MeetingActionItemResponse? ActionItem)> CreateActionItemAsync(Guid userId, Guid meetingId, CreateMeetingActionItemRequest request, CancellationToken cancellationToken)
    {
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == meetingId, cancellationToken);
        if (meeting is null) return (MeetingOutcome.NotFound, null);
        if (!await CanManageAsync(userId, meeting.ProjectId, cancellationToken)) return (MeetingOutcome.Forbidden, null);
        if (request.ResponsibleStudentId.HasValue && !await IsActiveMemberAsync(meeting.ProjectId, request.ResponsibleStudentId.Value, cancellationToken)) return (MeetingOutcome.InvalidAssignee, null);
        if (!IsActionItemDueDateValid(meeting, request.DueAt)) return (MeetingOutcome.Invalid, null);

        try
        {
            var actionItem = new MeetingActionItem(meetingId, request.Description, request.ResponsibleStudentId, request.DueAt);
            dbContext.MeetingActionItems.Add(actionItem);
            AddActivity(meeting.ProjectId, "MEETING_ACTION_ITEM_CREATED", userId, new { meetingId, actionItemId = actionItem.Id });
            await dbContext.SaveChangesAsync(cancellationToken);
            return (MeetingOutcome.Success, Map(actionItem));
        }
        catch (ArgumentException)
        {
            return (MeetingOutcome.Invalid, null);
        }
    }

    public async Task<(MeetingOutcome Outcome, MeetingActionItemResponse? ActionItem)> UpdateActionItemAsync(Guid userId, Guid actionItemId, UpdateMeetingActionItemRequest request, CancellationToken cancellationToken)
    {
        var actionItem = await dbContext.MeetingActionItems.SingleOrDefaultAsync(item => item.Id == actionItemId, cancellationToken);
        if (actionItem is null) return (MeetingOutcome.NotFound, null);
        var projectId = await ProjectIdForMeetingAsync(actionItem.MeetingId, cancellationToken);
        if (projectId is null) return (MeetingOutcome.NotFound, null);
        if (!await CanManageAsync(userId, projectId.Value, cancellationToken)) return (MeetingOutcome.Forbidden, null);
        if (request.ResponsibleStudentId.HasValue && !await IsActiveMemberAsync(projectId.Value, request.ResponsibleStudentId.Value, cancellationToken)) return (MeetingOutcome.InvalidAssignee, null);
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == actionItem.MeetingId, cancellationToken);
        if (meeting is null) return (MeetingOutcome.NotFound, null);
        if (!IsActionItemDueDateValid(meeting, request.DueAt)) return (MeetingOutcome.Invalid, null);

        try
        {
            actionItem.Update(request.Description, request.ResponsibleStudentId, request.DueAt, request.Version);
            actionItem.SetCompleted(request.IsCompleted, actionItem.Version);
            AddActivity(projectId.Value, "MEETING_ACTION_ITEM_UPDATED", userId, new { meetingId = actionItem.MeetingId, actionItemId });
            await dbContext.SaveChangesAsync(cancellationToken);
            return (MeetingOutcome.Success, Map(actionItem));
        }
        catch (Exception exception) when (exception is InvalidOperationException or DbUpdateConcurrencyException)
        {
            return (MeetingOutcome.Conflict, null);
        }
        catch (ArgumentException)
        {
            return (MeetingOutcome.Invalid, null);
        }
    }

    public async Task<MeetingOutcome> DeleteActionItemAsync(Guid userId, Guid actionItemId, Guid version, CancellationToken cancellationToken)
    {
        var actionItem = await dbContext.MeetingActionItems.SingleOrDefaultAsync(item => item.Id == actionItemId, cancellationToken);
        if (actionItem is null) return MeetingOutcome.NotFound;
        var projectId = await ProjectIdForMeetingAsync(actionItem.MeetingId, cancellationToken);
        if (projectId is null) return MeetingOutcome.NotFound;
        if (!await CanManageAsync(userId, projectId.Value, cancellationToken)) return MeetingOutcome.Forbidden;
        if (actionItem.Version != version || actionItem.ProjectTaskId.HasValue) return MeetingOutcome.Conflict;

        dbContext.MeetingActionItems.Remove(actionItem);
        AddActivity(projectId.Value, "MEETING_ACTION_ITEM_DELETED", userId, new { meetingId = actionItem.MeetingId, actionItemId });
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return MeetingOutcome.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return MeetingOutcome.Conflict;
        }
    }

    public async Task<(MeetingOutcome Outcome, MeetingActionItemConversionResponse? Conversion)> ConvertActionItemToTaskAsync(Guid userId, Guid actionItemId, ConvertMeetingActionItemRequest request, CancellationToken cancellationToken)
    {
        // The local keyed lock prevents duplicate writes in a scaled-in process; the conditional
        // database update below remains the cross-instance correctness boundary.
        var gate = ConversionLocks.GetOrAdd(actionItemId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // The linked task is a one-to-one projection. Serializable isolation prevents two
            // concurrent requests from both observing an unlinked action item.
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var actionItem = await dbContext.MeetingActionItems.SingleOrDefaultAsync(item => item.Id == actionItemId, cancellationToken);
                if (actionItem is null) return (MeetingOutcome.NotFound, null);
                var meeting = await dbContext.ProjectMeetings.SingleOrDefaultAsync(item => item.Id == actionItem.MeetingId, cancellationToken);
                if (meeting is null) return (MeetingOutcome.NotFound, null);
                if (!await CanManageAsync(userId, meeting.ProjectId, cancellationToken)) return (MeetingOutcome.Forbidden, null);

                if (actionItem.ProjectTaskId.HasValue)
                {
                    var linkedTask = await dbContext.ProjectTasks.AsNoTracking().SingleOrDefaultAsync(task => task.Id == actionItem.ProjectTaskId.Value, cancellationToken);
                    return linkedTask is null ? (MeetingOutcome.Conflict, null) : (MeetingOutcome.Success, new MeetingActionItemConversionResponse(Map(actionItem), Map(linkedTask), true));
                }

                if (actionItem.ResponsibleStudentId.HasValue && !await IsActiveMemberAsync(meeting.ProjectId, actionItem.ResponsibleStudentId.Value, cancellationToken)) return (MeetingOutcome.InvalidAssignee, null);

                Guid createdTaskId;
                var activeLink = forwarder is not null ? await forwarder.GetActiveLinkAsync(meeting.ProjectId, cancellationToken) : null;
                if (activeLink is not null)
                {
                    var fwd = await forwarder!.CreateTaskAsync(
                        meeting.ProjectId,
                        userId,
                        new CreateProjectTaskRequest
                        {
                            Title = request.Title ?? actionItem.Description,
                            Description = request.Description,
                            Priority = request.Priority,
                            DueAt = actionItem.DueAt,
                        },
                        cancellationToken,
                        ProjectTaskStatus.BACKLOG,
                        actionItem.ResponsibleStudentId);
                    if (fwd.Status != ForwardStatus.Success || fwd.Id is not { } fwdTaskId)
                        return (MeetingOutcome.Conflict, null);
                    createdTaskId = fwdTaskId;
                }
                else
                {
                    var order = (await dbContext.ProjectTasks.Where(task => task.ProjectId == meeting.ProjectId && task.Status == ProjectTaskStatus.BACKLOG && !task.IsDeleted).Select(task => (int?)task.SortOrder).MaxAsync(cancellationToken) ?? -1) + 1;
                    var task = new ProjectTask(meeting.ProjectId, request.Title ?? actionItem.Description, request.Description, request.Priority, actionItem.DueAt, order);
                    if (actionItem.ResponsibleStudentId.HasValue) task.Assign(actionItem.ResponsibleStudentId, task.Version);
                    dbContext.ProjectTasks.Add(task);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    createdTaskId = task.Id;
                }

                // Claim the conversion with a conditional write. This is the durable concurrency
                // boundary even when multiple application instances process the same request.
                var claimed = await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [meeting_action_items]
                SET [ProjectTaskId] = {createdTaskId}, [Version] = {Guid.CreateVersion7()}
                WHERE [Id] = {actionItemId} AND [ProjectTaskId] IS NULL
                """, cancellationToken);
                if (claimed != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return await ExistingConversionAsync(actionItemId, cancellationToken);
                }

                AddActivity(meeting.ProjectId, "MEETING_ACTION_ITEM_CONVERTED", userId, new { meetingId = meeting.Id, actionItemId, taskId = createdTaskId });
                if (activeLink is null)
                    dbContext.ProjectActivities.Add(new ProjectActivity(meeting.ProjectId, "TASK_CREATED_FROM_MEETING_ACTION_ITEM", userId, JsonSerializer.Serialize(new { meetingId = meeting.Id, actionItemId, taskId = createdTaskId })));
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                var conversion = await ExistingConversionAsync(actionItemId, cancellationToken);
                return conversion switch
                {
                    { Outcome: MeetingOutcome.Success, Conversion: not null } => (MeetingOutcome.Success, conversion.Conversion with { AlreadyConverted = false }),
                    _ => conversion
                };
            }
            catch (ArgumentException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (MeetingOutcome.Invalid, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await ExistingConversionAsync(actionItemId, cancellationToken);
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(cancellationToken);
                return await ExistingConversionAsync(actionItemId, cancellationToken);
            }
            catch (Exception)
            {
                try
                {
                    await transaction.RollbackAsync(cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    // The database can already have aborted a serializable transaction.
                }
                return await ExistingConversionAsync(actionItemId, cancellationToken);
            }
        }
        finally
        {
            gate.Release();
            if (gate.CurrentCount == 1) ConversionLocks.TryRemove(new KeyValuePair<Guid, SemaphoreSlim>(actionItemId, gate));
        }
    }

    private async Task<(MeetingOutcome Outcome, MeetingActionItemConversionResponse? Conversion)> ExistingConversionAsync(Guid actionItemId, CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        var actionItem = await dbContext.MeetingActionItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == actionItemId, cancellationToken);
        if (actionItem?.ProjectTaskId is not Guid taskId) return (MeetingOutcome.Conflict, null);
        var task = await dbContext.ProjectTasks.AsNoTracking().SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken);
        return task is null ? (MeetingOutcome.Conflict, null) : (MeetingOutcome.Success, new MeetingActionItemConversionResponse(Map(actionItem), Map(task), true));
    }

    public async Task<IReadOnlyCollection<MeetingResponse>> ListStudentMeetingsAsync(Guid userId, CancellationToken cancellationToken) =>
        await dbContext.ProjectMeetings.AsNoTracking().Where(meeting =>
                dbContext.ProjectMembers.Any(member => member.ProjectId == meeting.ProjectId && member.IsActive && member.Student.UserId == userId) ||
                (meeting.MeetingType == MeetingType.INTERVIEW && meeting.Application!.Student.UserId == userId))
            .OrderBy(meeting => meeting.StartAt).ThenBy(meeting => meeting.Id).Select(meeting => new MeetingResponse(meeting.Id, meeting.ProjectId, meeting.Title, meeting.Description, meeting.StartAt, meeting.EndAt, meeting.ExternalUrl, meeting.ExternalLinkType, meeting.ReminderState, meeting.CreatedAt, meeting.MeetingType, meeting.ApplicationId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyCollection<MeetingResponse>> ListCompanyMeetingsAsync(Guid userId, CancellationToken cancellationToken) =>
        await dbContext.ProjectMeetings.AsNoTracking().Where(meeting => dbContext.Projects.Any(project => project.Id == meeting.ProjectId && project.Company.Members.Any(member => member.UserId == userId && member.Role == CompanyMemberRole.OWNER)))
            .OrderBy(meeting => meeting.StartAt).ThenBy(meeting => meeting.Id).Select(meeting => new MeetingResponse(meeting.Id, meeting.ProjectId, meeting.Title, meeting.Description, meeting.StartAt, meeting.EndAt, meeting.ExternalUrl, meeting.ExternalLinkType, meeting.ReminderState, meeting.CreatedAt, meeting.MeetingType, meeting.ApplicationId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyCollection<MeetingResponse>> ListLecturerMeetingsAsync(Guid userId, CancellationToken cancellationToken) =>
        await dbContext.ProjectMeetings.AsNoTracking().Where(meeting => dbContext.LecturerAssignments.Join(dbContext.LecturerProfiles, assignment => assignment.LecturerId, lecturer => lecturer.Id, (assignment, lecturer) => new { assignment, lecturer })
            .Any(row => row.assignment.ProjectId == meeting.ProjectId && row.assignment.Status == LecturerAssignmentStatus.ACTIVE && row.lecturer.IsActive && row.lecturer.UserId == userId))
            .OrderBy(meeting => meeting.StartAt).ThenBy(meeting => meeting.Id).Select(meeting => new MeetingResponse(meeting.Id, meeting.ProjectId, meeting.Title, meeting.Description, meeting.StartAt, meeting.EndAt, meeting.ExternalUrl, meeting.ExternalLinkType, meeting.ReminderState, meeting.CreatedAt, meeting.MeetingType, meeting.ApplicationId)).ToListAsync(cancellationToken);

    private static bool IsFutureUtcRange(DateTimeOffset startAt, DateTimeOffset endAt) => startAt.Offset == TimeSpan.Zero && endAt.Offset == TimeSpan.Zero && startAt > DateTimeOffset.UtcNow && endAt > startAt;
    private static bool IsActionItemDueDateValid(ProjectMeeting meeting, DateTimeOffset? dueAt) =>
        dueAt is null || dueAt.Value.Offset == TimeSpan.Zero && dueAt.Value >= meeting.EndAt;

    private async Task<bool> AreActiveMembersAsync(Guid projectId, Guid[] studentIds, CancellationToken cancellationToken) =>
        await dbContext.ProjectMembers.CountAsync(member => member.ProjectId == projectId && member.IsActive && studentIds.Contains(member.StudentId), cancellationToken) == studentIds.Length;

    private Task<bool> IsActiveMemberAsync(Guid projectId, Guid studentId, CancellationToken cancellationToken) =>
        dbContext.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.StudentId == studentId && member.IsActive, cancellationToken);

    private Task<Guid?> ProjectIdForMeetingAsync(Guid meetingId, CancellationToken cancellationToken) =>
        dbContext.ProjectMeetings.Where(meeting => meeting.Id == meetingId).Select(meeting => (Guid?)meeting.ProjectId).SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> CanReadAsync(Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        await IsAdminAsync(userId, cancellationToken) ||
        await dbContext.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.IsActive && member.Student.UserId == userId, cancellationToken) ||
        await IsCompanyOwnerAsync(userId, projectId, cancellationToken) || await IsAssignedLecturerAsync(userId, projectId, cancellationToken);

    /// <summary>Read access for one meeting: interview meetings are also readable by the interviewed candidate (not a project member).</summary>
    private async Task<bool> CanReadMeetingAsync(Guid userId, ProjectMeeting meeting, CancellationToken cancellationToken) =>
        meeting.MeetingType == MeetingType.INTERVIEW && meeting.ApplicationId.HasValue &&
            await dbContext.Applications.AnyAsync(item => item.Id == meeting.ApplicationId && item.Student.UserId == userId, cancellationToken)
        || await CanReadAsync(userId, meeting.ProjectId, cancellationToken);

    private async Task<bool> CanScheduleAsync(Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        if (await CanManageAsync(userId, projectId, cancellationToken)) return true;
        var isActiveMember = await dbContext.ProjectMembers.AnyAsync(
            member => member.ProjectId == projectId && member.IsActive && member.Student.UserId == userId,
            cancellationToken);
        if (!isActiveMember) return false;
        var settings = await dbContext.WorkspaceSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.ProjectId == projectId, cancellationToken);
        return settings?.MembersCanScheduleMeetings ?? true;
    }

    private async Task<bool> CanManageAsync(Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        await IsAdminAsync(userId, cancellationToken) || await IsCompanyOwnerAsync(userId, projectId, cancellationToken) || await IsAssignedLecturerAsync(userId, projectId, cancellationToken);

    private Task<bool> IsCompanyOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.Projects.AnyAsync(project => project.Id == projectId && project.Company.Members.Any(member => member.UserId == userId && member.Role == CompanyMemberRole.OWNER), cancellationToken);

    private Task<bool> IsAssignedLecturerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.LecturerAssignments.Join(dbContext.LecturerProfiles, assignment => assignment.LecturerId, lecturer => lecturer.Id, (assignment, lecturer) => new { assignment, lecturer })
            .AnyAsync(row => row.assignment.ProjectId == projectId && row.assignment.Status == LecturerAssignmentStatus.ACTIVE && row.lecturer.IsActive && row.lecturer.UserId == userId, cancellationToken);

    private Task<bool> IsAdminAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Users.AnyAsync(user => user.Id == userId && user.UserRoles.Any(userRole => userRole.Role.NormalizedName == RoleNames.Admin || userRole.Role.NormalizedName == RoleNames.SuperAdmin), cancellationToken);

    private void AddEvent(ProjectMeeting meeting, IReadOnlyCollection<Guid> participantIds, string eventType, Guid actorUserId)
    {
        dbContext.ProjectActivities.Add(new ProjectActivity(meeting.ProjectId, eventType, actorUserId, JsonSerializer.Serialize(new { meetingId = meeting.Id })));
        // The reminder becomes available 30 minutes before the scheduled start; the OutboxProcessor
        // re-validates against the live meeting so reschedules/cancellations invalidate stale jobs.
        dbContext.OutboxMessages.Add(new OutboxMessage("meeting.reminder.schedule", JsonSerializer.Serialize(new MeetingReminderJob(meeting.Id, meeting.ProjectId, meeting.StartAt, participantIds)), meeting.StartAt.AddMinutes(-30)));
    }

    private void AddActivity(Guid projectId, string eventType, Guid actorUserId, object payload)
    {
        dbContext.ProjectActivities.Add(new ProjectActivity(projectId, eventType, actorUserId, JsonSerializer.Serialize(payload)));
    }


    /// <summary>
    /// Gửi thông báo in-app cho sinh viên trong danh sách participant (StudentProfile ids).
    /// URL đích là trang họp của portal sinh viên; payload kèm meetingId để FE mở chi tiết.
    /// </summary>
    private async Task NotifyStudentParticipantsAsync(
        Guid meetingId, IReadOnlyCollection<Guid> participantStudentIds, string type, string title, string url, CancellationToken cancellationToken)
    {
        if (notificationWriter is null || participantStudentIds.Count == 0) return;

        // Thông báo là side effect — lỗi không được làm hỏng thao tác chính (tạo/dời/hủy họp).
        try
        {

        var userIds = await dbContext.StudentProfiles.AsNoTracking()
            .Where(sp => participantStudentIds.Contains(sp.Id))
            .Select(sp => sp.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var userId in userIds)
        {
            try
            {
                notificationWriter.Add(new DNTU.SkillBridge.Application.Notifications.NotificationMessage(
                    userId,
                    type,
                    title,
                    System.Text.Json.JsonSerializer.Serialize(new { meetingId, url })));
            }
            catch (ArgumentException exception)
            {
                Console.Error.WriteLine($"[MeetingRepository] Notify '{type}' failed for user {userId}: {exception.Message}");
            }
        }
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine($"[MeetingRepository] Notify '{type}' failed: {exception.Message}");
        }
    }

    private async Task<List<Guid>> GetMeetingParticipantStudentIdsAsync(Guid meetingId, CancellationToken cancellationToken) =>
        await dbContext.MeetingParticipants.AsNoTracking()
            .Where(mp => mp.MeetingId == meetingId)
            .Select(mp => mp.StudentId)
            .ToListAsync(cancellationToken);

    private static MeetingResponse Map(ProjectMeeting meeting) => new(meeting.Id, meeting.ProjectId, meeting.Title, meeting.Description, meeting.StartAt, meeting.EndAt, meeting.ExternalUrl, meeting.ExternalLinkType, meeting.ReminderState, meeting.CreatedAt, meeting.MeetingType, meeting.ApplicationId);
    private static MeetingMinutesResponse Map(MeetingMinute minute) => new(minute.MeetingId, minute.Content, minute.UpdatedByUserId, minute.CreatedAt, minute.UpdatedAt);
    private static MeetingActionItemResponse Map(MeetingActionItem item) => new(item.Id, item.MeetingId, item.Description, item.ResponsibleStudentId, item.DueAt, item.IsCompleted, item.ProjectTaskId, item.Version, item.CreatedAt, item.UpdatedAt);
    private static ProjectTaskResponse Map(ProjectTask task) => new(task.Id, task.ProjectId, task.Title, task.Description, task.Status, task.Priority, task.AssigneeStudentId, task.DueAt, task.SortOrder, task.Version, task.CreatedAt);
}
