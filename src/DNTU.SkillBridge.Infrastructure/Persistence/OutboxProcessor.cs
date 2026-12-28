using System.Net.Http.Json;
using System.Text.Json;
using DNTU.SkillBridge.Application.Meetings;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Domain.Meetings;
using DNTU.SkillBridge.Infrastructure.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.Persistence;

public sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxProcessor> logger,
    IHttpClientFactory? httpClientFactory = null) : BackgroundService
{
    // Nhắc deadline ứng tuyển: quét mỗi 30 phút (không scan mỗi vòng 5s cho đỡ nặng DB).
    private static DateTimeOffset? lastDeadlineScanAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await DispatchAvailableAsync(stoppingToken); }
            catch (Exception exception) { logger.LogError(exception, "Outbox dispatch cycle failed."); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
    private async Task DispatchAvailableAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hub = scope.ServiceProvider.GetRequiredService<IHubContext<NotificationHub>>();
        var notificationWriter = scope.ServiceProvider.GetRequiredService<INotificationWriter>();
        var meetingEmailSender = scope.ServiceProvider.GetRequiredService<IMeetingReminderEmailSender>();
        var webPushSender = scope.ServiceProvider.GetRequiredService<IWebPushSender>();
        var messages = await dbContext.OutboxMessages.Where(x => x.ProcessedAt == null && x.AvailableAt <= DateTimeOffset.UtcNow).OrderBy(x => x.CreatedAt).Take(50).ToListAsync(cancellationToken);
        foreach (var message in messages)
        {
            try
            {
                if (message.Type == NotificationOutboxEvent.TypeName)
                {
                    var notification = JsonSerializer.Deserialize<NotificationOutboxEvent>(message.PayloadJson) ?? throw new InvalidOperationException("Invalid notification outbox payload.");
                    var preference = await dbContext.NotificationPreferences.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.UserId == notification.UserId, cancellationToken);
                    if (preference is null || preference.RealtimeEnabled)
                    {
                        await hub.Clients.User(notification.UserId.ToString()).SendAsync("notifications.changed", new { notificationId = notification.NotificationId, change = "created" }, cancellationToken);
                        await DispatchExpoPushBestEffortAsync(notification, dbContext, httpClientFactory, logger, cancellationToken);
                        await DispatchWebPushBestEffortAsync(notification, dbContext, webPushSender, logger, cancellationToken);
                    }
                }
                else if (message.Type == "meeting.reminder.schedule")
                {
                    await DispatchMeetingReminderAsync(message, dbContext, notificationWriter, meetingEmailSender, logger, cancellationToken);
                }
                else if (message.Type is "ai.reminder.schedule" or "ai.notification.snooze")
                {
                    DispatchAiReminder(message, notificationWriter);
                }
                message.MarkProcessed();
            }
            catch (Exception exception) { message.Retry("Dispatch failed."); logger.LogWarning(exception, "Outbox message {MessageId} dispatch failed.", message.Id); }
        }
        if (messages.Count > 0) await dbContext.SaveChangesAsync(cancellationToken);

        // Nhắc hạn chót nhận hồ sơ sắp đóng (mỗi 30 phút, mỗi đề tài tối đa 1 lần/ngày).
        if (lastDeadlineScanAt is null || DateTimeOffset.UtcNow - lastDeadlineScanAt.Value >= TimeSpan.FromMinutes(30))
        {
            lastDeadlineScanAt = DateTimeOffset.UtcNow;
            try
            {
                await SendApplicationDeadlineRemindersAsync(dbContext, notificationWriter, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Application deadline reminder scan failed.");
            }
        }
    }

    /// <summary>
    /// Nhắc chủ doanh nghiệp khi đề tài sắp đóng hồ sơ (còn ≤ 72 giờ): mỗi đề tài
    /// chỉ nhắc tối đa 1 lần/ngày (check thông báo cùng ngày đã có payload projectId).
    /// </summary>
    private static async Task SendApplicationDeadlineRemindersAsync(
        AppDbContext dbContext,
        INotificationWriter notificationWriter,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var horizon = now.AddDays(3);

        var projects = await dbContext.Projects.AsNoTracking()
            .Where(p => p.IsActive
                && p.ApplicationDeadline != null
                && p.ApplicationDeadline >= now
                && p.ApplicationDeadline <= horizon
                && (p.Status == Domain.Projects.ProjectStatus.APPROVED || p.Status == Domain.Projects.ProjectStatus.RECRUITING))
            .Select(p => new { p.Id, p.Title, p.ApplicationDeadline, p.CompanyId })
            .ToListAsync(cancellationToken);
        if (projects.Count == 0) return;

        var todayStartUtc = now.Date;

        foreach (var project in projects)
        {
            var ownerUserId = await dbContext.CompanyMembers.AsNoTracking()
                .Where(member => member.CompanyId == project.CompanyId)
                .OrderBy(member => member.Role)
                .Select(member => (Guid?)member.UserId)
                .FirstOrDefaultAsync(cancellationToken);
            if (ownerUserId is null) continue;

            // Chống nhắc trùng: đã có nhắc CHO ĐÚNG đề tài trong hôm nay thì bỏ qua.
            var alreadyNotifiedToday = await dbContext.Notifications.AsNoTracking()
                .AnyAsync(n => n.UserId == ownerUserId.Value
                    && n.Type == "APPLICATION_DEADLINE_REMINDER"
                    && n.PayloadJson != null
                    && n.PayloadJson.Contains(project.Id.ToString())
                    && n.CreatedAt >= todayStartUtc, cancellationToken);
            if (alreadyNotifiedToday) continue;

            var daysLeft = Math.Max(0, (int)Math.Ceiling((project.ApplicationDeadline!.Value - now).TotalDays));
            var daysLabel = daysLeft <= 0 ? "hôm nay" : $"còn {daysLeft} ngày";
            notificationWriter.Add(new NotificationMessage(
                ownerUserId.Value,
                "APPLICATION_DEADLINE_REMINDER",
                $"Đề tài “{project.Title}” sắp đóng hồ sơ ({daysLabel})",
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    projectId = project.Id,
                    projectTitle = project.Title,
                    deadline = project.ApplicationDeadline,
                    daysLeft,
                    url = $"/company/projects/{project.Id}",
                })));
        }
    }

    /// <summary>
    /// Fires the 30-minute-before-start reminder for one meeting. A stale job (meeting rescheduled or
    /// cancelled since the job was written) is skipped: the payload's StartAt must still match the live
    /// meeting and the reminder state must be SCHEDULED.
    /// </summary>
    private static async Task DispatchMeetingReminderAsync(
        Domain.Notifications.OutboxMessage message,
        AppDbContext dbContext,
        INotificationWriter notificationWriter,
        IMeetingReminderEmailSender meetingEmailSender,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var job = JsonSerializer.Deserialize<MeetingReminderJob>(message.PayloadJson) ?? throw new InvalidOperationException("Invalid meeting reminder outbox payload.");
        var meeting = await dbContext.ProjectMeetings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == job.MeetingId, cancellationToken);
        if (meeting is null || meeting.ReminderState != MeetingReminderState.SCHEDULED || meeting.StartAt != job.StartAt || meeting.StartAt <= DateTimeOffset.UtcNow)
        {
            return;
        }

        var recipients = await dbContext.MeetingParticipants.AsNoTracking()
            .Where(item => item.MeetingId == meeting.Id)
            .Join(dbContext.StudentProfiles, participant => participant.StudentId, student => student.Id, (participant, student) => new { student.UserId })
            .Join(dbContext.Users, row => row.UserId, user => user.Id, (row, user) => new { row.UserId, user.Email })
            .ToListAsync(cancellationToken);
        if (recipients.Count == 0)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new
        {
            meetingId = meeting.Id,
            projectId = meeting.ProjectId,
            meetingType = meeting.MeetingType.ToString(),
            startAt = meeting.StartAt,
            meetingUrl = meeting.ExternalUrl
        });
        var title = $"Sắp có cuộc họp: {meeting.Title}";
        foreach (var recipient in recipients)
        {
            notificationWriter.Add(new NotificationMessage(recipient.UserId, "MEETING_REMINDER", title, payload));
        }

        // Best-effort email — a failure must not fail the whole outbox batch.
        try
        {
            var recipientIds = recipients.Select(item => item.UserId).Distinct().ToArray();
            var preferences = await dbContext.NotificationPreferences.AsNoTracking()
                .Where(item => recipientIds.Contains(item.UserId))
                .ToDictionaryAsync(item => item.UserId, cancellationToken);

            var emails = recipients
                .Where(item => !string.IsNullOrWhiteSpace(item.Email) &&
                               (!preferences.TryGetValue(item.UserId, out var pref) || pref.EmailEnabled))
                .Select(item => item.Email)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
                .AsReadOnly();
            if (emails.Count > 0)
            {
                await meetingEmailSender.SendMeetingReminderAsync(emails, meeting.Title, meeting.StartAt, meeting.ExternalUrl, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Meeting reminder email for meeting {MeetingId} failed.", meeting.Id);
        }
    }

    private static void DispatchAiReminder(Domain.Notifications.OutboxMessage message, INotificationWriter notificationWriter)
    {
        var job = JsonSerializer.Deserialize<AiReminderJob>(message.PayloadJson)
            ?? throw new InvalidOperationException("Invalid AI reminder outbox payload.");
        if (job.UserId == Guid.Empty || string.IsNullOrWhiteSpace(job.Title)) return;

        var payload = JsonSerializer.Serialize(new
        {
            url = job.Url,
            note = job.Note,
            sourceNotificationId = job.SourceNotificationId,
            kind = message.Type == "ai.notification.snooze" ? "ai_snooze" : "ai_reminder",
        });

        notificationWriter.Add(new NotificationMessage(
            job.UserId,
            "AI_REMINDER",
            job.Title.Length > 300 ? job.Title[..300] : job.Title,
            payload));
    }

    private sealed record AiReminderJob(Guid UserId, string Title, string? Note, string? Url, Guid? SourceNotificationId);
    private sealed record ExpoPushTokenEntry(string Token, string? Platform);

    private static string? ReadActionUrl(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (doc.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String) return u.GetString();
            if (doc.RootElement.TryGetProperty("actionUrl", out var au) && au.ValueKind == JsonValueKind.String) return au.GetString();
        }
        catch (JsonException)
        {
            // Ignore non-JSON payloads
        }

        return null;
    }

    private static async Task DispatchWebPushBestEffortAsync(
        NotificationOutboxEvent evt,
        AppDbContext dbContext,
        IWebPushSender webPushSender,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            var entity = await dbContext.Notifications.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == evt.NotificationId, cancellationToken);
            if (entity is null || entity.ReadAt is not null) return;

            await webPushSender.SendAsync(
                new WebPushMessage(entity.Id, evt.UserId, entity.Type, entity.Title, ReadActionUrl(entity.PayloadJson)),
                cancellationToken);
        }
        // HttpClient timeout cũng ném OperationCanceledException: chỉ dừng khi app thật sự đang tắt.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Best-effort web push dispatch failed for notification {NotificationId}.", evt.NotificationId);
        }
    }

    private static async Task DispatchExpoPushBestEffortAsync(
        NotificationOutboxEvent evt,
        AppDbContext dbContext,
        IHttpClientFactory? httpClientFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (httpClientFactory is null) return;
        try
        {
            var category = "mobile.push.u." + evt.UserId.ToString("N");
            var setting = await dbContext.AdminPolicySettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Category == category, cancellationToken);
            if (setting is null || string.IsNullOrWhiteSpace(setting.SettingsJson)) return;

            var entries = JsonSerializer.Deserialize<List<ExpoPushTokenEntry>>(
                setting.SettingsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            var tokens = entries?
                .Select(x => x.Token)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (tokens is null || tokens.Length == 0) return;

            var entity = await dbContext.Notifications.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == evt.NotificationId, cancellationToken);
            if (entity is null || entity.ReadAt is not null) return;

            var actionUrl = ReadActionUrl(entity.PayloadJson);

            var messages = tokens.Select(token => new
            {
                to = token,
                sound = "default",
                title = "DNTU SkillBridge",
                body = entity.Title,
                data = new
                {
                    notificationId = entity.Id,
                    type = entity.Type,
                    actionUrl,
                }
            }).ToArray();

            var client = httpClientFactory.CreateClient("ExpoPush");
            using var response = await client.PostAsJsonAsync("https://exp.host/--/api/v2/push/send", messages, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Expo push notification request returned HTTP {Status} for user {UserId}.", (int)response.StatusCode, evt.UserId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Best-effort Expo push dispatch failed for notification {NotificationId}.", evt.NotificationId);
        }
    }
}
