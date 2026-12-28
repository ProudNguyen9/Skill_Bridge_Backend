using System.Net;
using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Infrastructure.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.IntegrationTests;

public sealed class OneSignalWebPushSenderTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public async Task Disabled_sends_nothing_and_exposes_no_config()
    {
        var handler = new RecordingHandler();
        var sender = Create(handler, enabled: false);

        await sender.SendAsync(Message("/student/teams"));

        Assert.Equal(0, handler.Calls);
        Assert.Equal(new WebPushClientConfig(false, null, null), sender.GetClientConfig(UserId));
    }

    [Fact]
    public async Task Sends_to_the_same_external_id_the_browser_receives()
    {
        var handler = new RecordingHandler();
        var sender = Create(handler);

        await sender.SendAsync(Message("/student/teams"));

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        var config = sender.GetClientConfig(UserId);
        Assert.Equal("Key test-rest-key", handler.Authorization);
        Assert.Equal("app-id", root.GetProperty("app_id").GetString());
        Assert.Equal("push", root.GetProperty("target_channel").GetString());
        Assert.Equal(config.ExternalId, root.GetProperty("include_aliases").GetProperty("external_id")[0].GetString());
        Assert.Equal("Bạn có lời mời", root.GetProperty("contents").GetProperty("en").GetString());
        Assert.Equal("https://web.test/student/teams", root.GetProperty("url").GetString());
        Assert.DoesNotContain(UserId.ToString("N"), config.ExternalId!);
        Assert.NotEqual(config.ExternalId, sender.GetClientConfig(Guid.NewGuid()).ExternalId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.test/x")]
    [InlineData("//evil.test/x")]
    [InlineData("/\\evil.test")]
    public async Task Non_internal_links_fall_back_to_the_notifications_page(string? actionUrl)
    {
        var handler = new RecordingHandler();

        await Create(handler).SendAsync(Message(actionUrl));

        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("https://web.test/notifications", body.RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public async Task Rejected_request_does_not_throw()
    {
        var handler = new RecordingHandler { Status = HttpStatusCode.Forbidden };

        await Create(handler).SendAsync(Message(null));

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void Enabled_without_credentials_fails_validation()
    {
        var validator = new AppOptionsValidator();

        Assert.True(validator.Validate(null, new OneSignalOptions()).Succeeded);
        Assert.True(validator.Validate(null, new OneSignalOptions { Enabled = true, AppId = "CHANGE_ME", RestApiKey = "k" }).Failed);
    }

    private static WebPushMessage Message(string? url) => new(Guid.NewGuid(), UserId, "TEAM_INVITATION", "Bạn có lời mời", url);

    private static OneSignalWebPushSender Create(RecordingHandler handler, bool enabled = true) => new(
        new HttpClient(handler),
        Options.Create(new OneSignalOptions { Enabled = enabled, AppId = "app-id", RestApiKey = "test-rest-key" }),
        Options.Create(new AppOptions { FrontendBaseUrl = "https://web.test/", PublicBaseUrl = "https://api.test" }),
        NullLogger<OneSignalWebPushSender>.Instance);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public int Calls { get; private set; }
        public string? Body { get; private set; }
        public string? Authorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Authorization = request.Headers.Authorization?.ToString();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent("""{"id":"message-id"}""") };
        }
    }
}
