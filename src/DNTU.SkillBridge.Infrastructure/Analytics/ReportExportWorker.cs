using DNTU.SkillBridge.Application.Analytics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.Analytics;

/// <summary>Processes any queued ReportExport records asynchronously in the background.</summary>
public sealed class ReportExportWorker(IServiceScopeFactory scopeFactory, ILogger<ReportExportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var analyticsService = scope.ServiceProvider.GetRequiredService<IAnalyticsService>();
                var count = await analyticsService.ProcessQueuedExportsAsync(stoppingToken);
                if (count > 0)
                {
                    logger.LogInformation("Processed {ReportExportCount} queued report export(s).", count);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "ReportExportWorker cycle failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
