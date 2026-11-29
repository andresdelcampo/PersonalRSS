using System.Text.RegularExpressions;
using PersonalRSS.Application;
using PersonalRSS.Core;
using PersonalRSS.Infrastructure;
using PersonalRSS.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<StartupControlService>();
builder.Services.AddPersonalRssInfrastructure(builder.Configuration);
builder.Services.AddSingleton<LocalAiAutomationService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<LocalAiAutomationService>());
builder.Services.AddSingleton<PreferenceRescoreCoordinator>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<PreferenceRescoreCoordinator>());
var app = builder.Build();
app.UseExceptionHandler();

using (var scope = app.Services.CreateScope())
{
    var repository = scope.ServiceProvider.GetRequiredService<IFeedRepository>();
    var connectionString = builder.Configuration.GetConnectionString("PersonalRss") ?? "Data Source=data/personalrss.db";
    if (connectionString.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(connectionString["Data Source=".Length..]));
        if (directory is not null) Directory.CreateDirectory(directory);
    }
    if (await repository.InitializeAsync())
        app.Services.GetRequiredService<PreferenceRescoreCoordinator>().Request();
}

app.MapGet("/", () => Results.Content(Dashboard.Html, "text/html"));
app.MapGet("/preview/{slug}", () => Results.Content(PreviewPage.Html, "text/html"));
app.MapGet("/favicon.svg", () => Results.Content(Branding.FaviconSvg, "image/svg+xml"));
app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "PersonalRSS" }));
var api = app.MapGroup("/api");
api.MapGet("/feeds/quality", async (int? days, IFeedRepository repository, CancellationToken ct) =>
{
    if (days is not (null or 0 or 30 or 90)) return Results.BadRequest(new { error = "Choose 30, 90, or 0 (all stored posts) days." });
    var since = days is null or 0 ? (DateTimeOffset?)null : DateTimeOffset.UtcNow.AddDays(-days.Value);
    return Results.Ok(await repository.GetFeedQualityAsync(since, ct));
});
api.MapGet("/preferences/startup", async (HttpRequest request, StartupControlService control, CancellationToken ct) =>
{
    if (!StartupControlService.IsLocalRequest(request, false)) return Results.Json(new { error = "Open PersonalRSS on this computer to manage startup." }, statusCode: 403);
    try { return Results.Ok(await control.RunAsync(null, ct)); }
    catch (InvalidOperationException exception) { return Results.BadRequest(new { error = exception.Message }); }
});
api.MapPut("/preferences/startup", async (HttpRequest request, StartupSettings settings, StartupControlService control, CancellationToken ct) =>
{
    if (!StartupControlService.IsLocalRequest(request, true)) return Results.Json(new { error = "Startup changes must come from the local PersonalRSS interface." }, statusCode: 403);
    try { return Results.Ok(await control.RunAsync(settings, ct)); }
    catch (InvalidOperationException exception) { return Results.BadRequest(new { error = exception.Message }); }
});
api.MapGet("/feeds", async (IFeedRepository repository, CancellationToken ct) =>
{
    var feeds = await repository.GetFeedsAsync(ct);
    var unreadCounts = await repository.GetUnreadCountsByBandAsync(RelevanceBand.High, ct);
    var maybeUnreadCounts = await repository.GetUnreadCountsByBandAsync(RelevanceBand.Maybe, ct);
    var totalUnreadCounts = await repository.GetUnreadCountsAsync(0, ct);
    return Results.Ok(feeds.Select(feed => new FeedSummary(feed.Id, feed.Name, feed.Slug, feed.Url, feed.LastRefreshedAt, feed.LastViewedAt, feed.LastError, unreadCounts.GetValueOrDefault(feed.Id), maybeUnreadCounts.GetValueOrDefault(feed.Id), totalUnreadCounts.GetValueOrDefault(feed.Id))));
});
api.MapPost("/feeds", async (CreateFeedRequest request, IFeedRepository repository, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Name) || !Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["feed"] = ["Name and an absolute HTTP(S) feed URL are required."] });
    var slug = Slugify(request.Slug ?? request.Name);
    if (string.IsNullOrWhiteSpace(slug)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["A usable name or slug is required."] });
    if (await repository.GetFeedBySlugAsync(slug, ct) is not null) return Results.Conflict(new { error = $"The slug '{slug}' already exists." });
    var feed = new FeedSource { Name = request.Name.Trim(), Slug = slug, Url = uri.ToString() };
    await repository.AddFeedAsync(feed, ct);
    return Results.Created($"/api/feeds/{feed.Id}", feed);
});
api.MapPut("/feeds/{id:guid}", async (Guid id, RenameFeedRequest request, IFeedRepository repository, CancellationToken ct) =>
{
    var name = request.Name?.Trim();
    if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Enter a feed name of 200 characters or fewer."] });
    var feed = await repository.GetFeedAsync(id, ct);
    if (feed is null) return Results.NotFound();
    feed.Name = name;
    await repository.SaveFeedAsync(feed, ct);
    return Results.Ok(feed);
});
api.MapDelete("/feeds/{id:guid}", async (Guid id, IFeedRepository repository, CancellationToken ct) =>
    await repository.DeleteFeedAsync(id, ct) ? Results.NoContent() : Results.NotFound());
api.MapPost("/feeds/import/opml", async (IFormFile file, FeedImportService service, CancellationToken ct) =>
{
    if (file.Length == 0) return Results.BadRequest(new { error = "Choose a non-empty OPML file." });
    if (file.Length > 5 * 1024 * 1024) return Results.BadRequest(new { error = "OPML files are limited to 5 MB." });
    try
    {
        await using var content = file.OpenReadStream();
        return Results.Ok(await service.ImportAsync(content, ct));
    }
    catch (InvalidDataException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
}).DisableAntiforgery();
api.MapPost("/feeds/{id:guid}/refresh", async (Guid id, FeedRefreshService service, CancellationToken ct) =>
{
    try { return Results.Ok(await service.RefreshAsync(id, ct)); } catch (KeyNotFoundException) { return Results.NotFound(); }
});
api.MapPost("/feeds/{id:guid}/viewed", async (Guid id, IFeedRepository repository, CancellationToken ct) =>
    await repository.MarkFeedViewedAsync(id, DateTimeOffset.UtcNow, ct) ? Results.NoContent() : Results.NotFound());
api.MapPost("/feeds/{id:guid}/unread", async (Guid id, IFeedRepository repository, CancellationToken ct) =>
    await repository.MarkFeedUnreadAsync(id, ct) ? Results.NoContent() : Results.NotFound());
api.MapGet("/articles", async (Guid? feedId, double? minScore, int? limit, IFeedRepository repository, CancellationToken ct) =>
    Results.Ok(await repository.GetArticlesAsync(feedId, Math.Clamp(minScore ?? 0.5, 0, 1), limit ?? 100, ct)));
api.MapGet("/articles/unread", async (IFeedRepository repository, CancellationToken ct) =>
    Results.Ok(await repository.GetUnreadArticlesByBandsAsync([RelevanceBand.High, RelevanceBand.Maybe, RelevanceBand.Filtered], ct)));
api.MapGet("/preferences/avoided-topics", async (IFeedRepository repository, CancellationToken ct) =>
    Results.Ok(await repository.GetAvoidedTopicRulesAsync(ct)));
api.MapGet("/preferences/local-ai", async (IFeedRepository repository, LmStudioControlService control, LocalAiAutomationService automation, CancellationToken ct) =>
{
    var settings = await repository.GetLocalAiSettingsAsync(ct);
    return Results.Ok(new { settings, status = await control.GetStatusAsync(settings.Endpoint, ct), automation = automation.Status });
});
api.MapPut("/preferences/local-ai", async (LocalAiSettingsRequest request, IFeedRepository repository, LmStudioControlService control, CancellationToken ct) =>
{
    var endpoint = request.Endpoint?.Trim() ?? string.Empty;
    var model = request.Model?.Trim() ?? string.Empty;
    if (!LmStudioControlService.TryLocalEndpoint(endpoint, out _, out var endpointError))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["endpoint"] = [endpointError!] });
    if (string.IsNullOrWhiteSpace(model) || model.Length > 200)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["model"] = ["Choose a model identifier of 200 characters or fewer."] });
    var previous = await repository.GetLocalAiSettingsAsync(ct);
    var connectionChanged = !string.Equals(previous.Endpoint, endpoint, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(previous.Model, model, StringComparison.Ordinal);
    var saved = await repository.SaveLocalAiSettingsAsync(request.Enabled, endpoint, model, ct);
    if (connectionChanged)
        await control.UnloadOwnedModelAsync(previous.Endpoint, previous.Model, ct);
    return Results.Ok(saved);
});
api.MapPost("/preferences/local-ai/test", async (LocalAiSettingsRequest request, LocalAiReviewService review, CancellationToken ct) =>
{
    var endpoint = request.Endpoint?.Trim() ?? string.Empty;
    var model = request.Model?.Trim() ?? string.Empty;
    if (!LmStudioControlService.TryLocalEndpoint(endpoint, out _, out var endpointError))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["endpoint"] = [endpointError!] });
    return Results.Ok(await review.TestConnectionAsync(endpoint, model, ct));
});
api.MapPost("/preferences/local-ai/server/start", async (IFeedRepository repository, LmStudioControlService control, CancellationToken ct) =>
{
    var settings = await repository.GetLocalAiSettingsAsync(ct);
    return Results.Ok(await control.StartAsync(settings.Endpoint, ct));
});
api.MapPost("/preferences/local-ai/server/stop", async (IFeedRepository repository, LmStudioControlService control, CancellationToken ct) =>
{
    var settings = await repository.GetLocalAiSettingsAsync(ct);
    return Results.Ok(await control.StopAsync(settings.Endpoint, ct));
});
api.MapPost("/preferences/avoided-topics", async (TopicRuleRequest request, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    try
    {
        var rule = await repository.AddAvoidedTopicRuleAsync(request.Phrase, ct);
        return Results.Accepted(value: new { rule, rescore = rescoring.Request() });
    }
    catch (ArgumentException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["phrase"] = [exception.Message] });
    }
});
api.MapPut("/preferences/avoided-topics/{id:guid}", async (Guid id, TopicRuleRequest request, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    try
    {
        var rule = await repository.UpdateAvoidedTopicRuleAsync(id, request.Phrase, ct);
        return rule is null ? Results.NotFound() : Results.Accepted(value: new { rule, rescore = rescoring.Request() });
    }
    catch (ArgumentException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["phrase"] = [exception.Message] });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
});
api.MapDelete("/preferences/avoided-topics/{id:guid}", async (Guid id, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    if (!await repository.DeleteAvoidedTopicRuleAsync(id, ct)) return Results.NotFound();
    return Results.Accepted(value: new { rescore = rescoring.Request() });
});
api.MapGet("/preferences/preferred-topics", async (IFeedRepository repository, CancellationToken ct) =>
    Results.Ok(await repository.GetPreferredTopicRulesAsync(ct)));
api.MapPost("/preferences/preferred-topics", async (TopicRuleRequest request, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    try
    {
        var rule = await repository.AddPreferredTopicRuleAsync(request.Phrase, ct);
        return Results.Accepted(value: new { rule, rescore = rescoring.Request() });
    }
    catch (ArgumentException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["phrase"] = [exception.Message] });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
});
api.MapPut("/preferences/preferred-topics/{id:guid}", async (Guid id, TopicRuleRequest request, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    try
    {
        var rule = await repository.UpdatePreferredTopicRuleAsync(id, request.Phrase, ct);
        return rule is null ? Results.NotFound() : Results.Accepted(value: new { rule, rescore = rescoring.Request() });
    }
    catch (ArgumentException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["phrase"] = [exception.Message] });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
});
api.MapDelete("/preferences/preferred-topics/{id:guid}", async (Guid id, IFeedRepository repository, PreferenceRescoreCoordinator rescoring, CancellationToken ct) =>
{
    if (!await repository.DeletePreferredTopicRuleAsync(id, ct)) return Results.NotFound();
    return Results.Accepted(value: new { rescore = rescoring.Request() });
});
api.MapPost("/articles/{id:guid}/feedback", async (Guid id, FeedbackRequest request, IFeedRepository repository, PreferenceRescoringService rescoring, CancellationToken ct) =>
{
    if (request.DisplayedPrediction is { } prediction && (prediction.Score is < 0 or > 1 || prediction.Confidence is < 0 or > 1))
        return Results.BadRequest(new { error = "Prediction score and confidence must be between zero and one." });
    if (!Enum.TryParse<FeedbackKind>(request.Kind, true, out var kind) || !Enum.IsDefined(kind))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Use 'VeryInterested', 'Interested', 'NotInterested', or 'NeverThisTopic'."] });
    var article = await repository.GetArticleAsync(id, ct);
    if (article is null) return Results.NotFound();
    var current = article.ActiveFeedback;
    var addsPreferredRuleToExistingVote = current == kind && kind == FeedbackKind.VeryInterested && !string.IsNullOrWhiteSpace(request.TopicPhrase);
    if (current == kind && !addsPreferredRuleToExistingVote)
    {
        await repository.ClearFeedbackAsync(id, ct);
        await repository.SetArticleReadStateAsync(id, false, false, DateTimeOffset.UtcNow, ct);
        if (request.DeferRescore)
            return Results.Ok(new { activeFeedback = (FeedbackKind?)null, isUnread = false, rescored = (int?)null, rescoreDeferred = true });
        var rescored = await rescoring.RescoreAsync(ct);
        return Results.Ok(new { activeFeedback = (FeedbackKind?)null, isUnread = false, rescored = (int?)rescored, rescoreDeferred = false });
    }
    AvoidedTopicRule? avoidedTopicRule = null;
    PreferredTopicRule? preferredTopicRule = null;
    if (kind == FeedbackKind.NeverThisTopic)
    {
        if (string.IsNullOrWhiteSpace(request.TopicPhrase))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["topicPhrase"] = ["Name the topic or phrase to avoid."] });
        try
        {
            avoidedTopicRule = await repository.AddAvoidedTopicRuleAsync(request.TopicPhrase, ct);
        }
        catch (ArgumentException exception)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["topicPhrase"] = [exception.Message] });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }
    }
    if (kind == FeedbackKind.VeryInterested)
    {
        if (string.IsNullOrWhiteSpace(request.TopicPhrase))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["topicPhrase"] = ["Name the topic or phrase to always include."] });
        try
        {
            preferredTopicRule = await repository.AddPreferredTopicRuleAsync(request.TopicPhrase, ct);
        }
        catch (ArgumentException exception)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["topicPhrase"] = [exception.Message] });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }
    }
    var correction = await repository.SetFeedbackAsync(id, kind, ct, request.DisplayedPrediction, avoidedTopicRule?.Phrase ?? preferredTopicRule?.Phrase);
    await repository.SetArticleReadStateAsync(id, false, false, DateTimeOffset.UtcNow, ct);
    if (request.DeferRescore)
        return Results.Ok(new { activeFeedback = (FeedbackKind?)kind, isUnread = false, avoidedTopicRule, preferredTopicRule, correction, rescored = (int?)null, rescoreDeferred = true });
    var updated = await rescoring.RescoreAsync(ct);
    return Results.Ok(new { activeFeedback = (FeedbackKind?)kind, isUnread = false, avoidedTopicRule, preferredTopicRule, correction, rescored = (int?)updated, rescoreDeferred = false });
});
api.MapGet("/corrections", (int? limit, IFeedRepository repository, CancellationToken ct) => repository.GetCorrectionsAsync(limit, ct));
api.MapPut("/corrections/{id:guid}", async (Guid id, CorrectionNote request, IFeedRepository repository, CancellationToken ct) =>
{
    if (request.Note?.Length > 2000 || request.Category?.Length > 80)
        return Results.BadRequest(new { error = "Use up to 2,000 characters for the note and 80 for the category." });
    return await repository.AnnotateCorrectionAsync(id, request.Category?.Trim(), request.Note?.Trim(), ct)
        ? Results.NoContent() : Results.NotFound();
});
api.MapPost("/articles/rescore", async (PreferenceRescoringService rescoring, CancellationToken ct) =>
    Results.Ok(new { updated = await rescoring.RescoreAsync(ct) }));
api.MapGet("/articles/rescore/status", (PreferenceRescoreCoordinator rescoring) => Results.Ok(rescoring.Status));
api.MapPost("/articles/rescore/background", (PreferenceRescoreCoordinator rescoring) =>
    Results.Accepted(value: new { rescore = rescoring.Request() }));
api.MapPut("/articles/{id:guid}/read-state", async (Guid id, ReadStateRequest request, IFeedRepository repository, CancellationToken ct) =>
{
    if (request.Automatic && request.IsUnread) return Results.BadRequest(new { error = "Automatic updates can only mark articles read." });
    var article = await repository.GetArticleAsync(id, ct);
    if (article is null) return Results.NotFound();
    if (request.Automatic && article.IsUnreadPinned) return Results.Ok(new { changed = false, isUnread = true, isUnreadPinned = true });
    await repository.SetArticleReadStateAsync(id, request.IsUnread, request.Automatic, DateTimeOffset.UtcNow, ct);
    return Results.Ok(new { changed = true, isUnread = request.IsUnread, isUnreadPinned = request.IsUnread });
});
api.MapPost("/articles/read", async (MarkArticlesReadRequest request, IFeedRepository repository, CancellationToken ct) =>
{
    var ids = request.ArticleIds?.Distinct().Take(500).ToArray() ?? [];
    if (ids.Length == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["articleIds"] = ["Choose at least one article."] });
    var changed = await repository.MarkArticlesReadAsync(ids, request.Automatic, DateTimeOffset.UtcNow, ct);
    return Results.Ok(new { changed });
});
api.MapPost("/articles/read-state", async (SetArticlesReadStateRequest request, IFeedRepository repository, CancellationToken ct) =>
{
    if (request.Automatic && request.IsUnread) return Results.BadRequest(new { error = "Automatic updates can only mark articles read." });
    var ids = request.ArticleIds?.Distinct().Take(500).ToArray() ?? [];
    if (ids.Length == 0) return Results.ValidationProblem(new Dictionary<string, string[]> { ["articleIds"] = ["Choose at least one article."] });
    var changed = await repository.SetArticlesReadStateAsync(ids, request.IsUnread, request.Automatic, DateTimeOffset.UtcNow, ct);
    return Results.Ok(new { changed, isUnread = request.IsUnread });
});
app.MapGet("/feeds/{slug}.xml", async (string slug, double? minScore, HttpRequest request, IFeedRepository repository, IFilteredFeedRenderer renderer, CancellationToken ct) =>
{
    var feed = await repository.GetFeedBySlugAsync(slug, ct);
    if (feed is null) return Results.NotFound();
    var articles = await repository.GetArticlesAsync(feed.Id, Math.Clamp(minScore ?? 0.5, 0, 1), 200, ct);
    var uri = new Uri($"{request.Scheme}://{request.Host}{request.PathBase}{request.Path}{request.QueryString}");
    return Results.Content(renderer.Render(feed, articles, uri), "application/rss+xml; charset=utf-8");
});

app.Run();
static string Slugify(string value) => Regex.Replace(value.Trim().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
public sealed record CreateFeedRequest(string Name, string Url, string? Slug);
public sealed record RenameFeedRequest(string? Name);
public sealed record FeedbackRequest(string Kind, bool DeferRescore = false, string? TopicPhrase = null, ReaderPrediction? DisplayedPrediction = null);
public sealed record CorrectionNote(string? Category, string? Note);
public sealed record TopicRuleRequest(string Phrase);
public sealed record LocalAiSettingsRequest(bool Enabled, string? Endpoint, string? Model);
public sealed record ReadStateRequest(bool IsUnread, bool Automatic = false);
public sealed record MarkArticlesReadRequest(IReadOnlyList<Guid>? ArticleIds, bool Automatic = false);
public sealed record SetArticlesReadStateRequest(IReadOnlyList<Guid>? ArticleIds, bool IsUnread, bool Automatic = false);
public sealed record FeedSummary(Guid Id, string Name, string Slug, string Url, DateTimeOffset? LastRefreshedAt, DateTimeOffset? LastViewedAt, string? LastError, int UnreadCount, int MaybeUnreadCount, int TotalUnreadCount);

internal static class Branding
{
    public const string FaviconSvg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 205 254">
  <defs><linearGradient id="orange" x1="0" y1="0" x2="0" y2="1"><stop stop-color="#ff8700"/><stop offset=".55" stop-color="#ff7200"/><stop offset="1" stop-color="#ff5d00"/></linearGradient></defs>
  <path fill="url(#orange)" d="M28 243c-9 0-15-6-15-15V27c0-9 6-15 15-15h68c58 0 96 39 96 95 0 54-39 92-98 97v-34c39-4 66-27 66-63 0-38-27-64-65-64H44v185c0 9-6 15-16 15Z"/>
  <path fill="url(#orange)" d="M44 58h37a66 66 0 0 1 17 130l-6-23a42 42 0 0 0-11-83H44V58Z"/>
  <circle cx="81" cy="124" r="21" fill="url(#orange)"/>
</svg>
""";
}

internal static class Theme
{
    public const string Style = """
<style>
:root{--green:#315f73;--ink:#173247;--line:#d8e2e7;--high:#315f73;--maybe:#315f73;--maybe-soft:#e7eef2;accent-color:#315f73}body{background:#f4f7f8}.sidebar{box-shadow:5px 0 20px #1732470a}.feed-total.high,.unread-count.high{background:var(--high);color:#fff}.feed-total.maybe,.unread-count.maybe{background:var(--maybe-soft);color:#244b5d;box-shadow:inset 0 0 0 1px #315f7324}.refresh-button:hover{background:#edf3f5;color:#244b5d}.feed-name:hover{background:#edf3f5;color:#244b5d}.source-item.active .feed-name{background:#e7f0f3;color:#173247;box-shadow:inset 3px 0 #ff6800}.has-unread .feed-dot{background:#3b7187;box-shadow:0 0 0 3px #3b718716}.manage>summary{color:#244b5d}.manage>summary::before{color:#647983}.manage[open]>summary{background:#e7f0f3}.manage-body{background:#f7f9fa}.manage-body details{border-color:#d8e2e7}.manage-body summary{color:#315f73}.manage-body input,.manage-body select,.manage-body button{border-color:#b9c7cf}.reader iframe{background:#f4f7f8}.welcome{background:radial-gradient(circle at 50% 35%,#fff 0,#f4f7f8 54%)}.manage[open]>.manage-body{border-top-color:#cbd9df;box-shadow:0 -12px 30px #17324720}
header{border-bottom-color:#d8e2e7}a{color:#315f73}button{background:#315f73}button.secondary{background:#e7eef2;color:#244b5d}button.secondary[aria-pressed="true"]{background:#315f73;color:#fff;box-shadow:0 0 0 3px #315f7333}.card.is-unread{border-left-color:#ff6800;box-shadow:0 7px 24px #ff680012}.read-state[aria-pressed="true"]{background:#fff0e6;color:#9f4100;box-shadow:inset 0 0 0 1px #ff680040}.content-toggle{color:#315f73}.actions .secondary{background:#eaf1ed;color:#315744}.actions .secondary[aria-pressed="true"]{background:#4f8069;color:#fff;box-shadow:0 0 0 3px #4f806933}.actions .negative{background:#f3e9e7;color:#7d4038}.actions .negative[aria-pressed="true"]{background:#a85d52;color:#fff;box-shadow:0 0 0 3px #a85d5233}header>div{padding:.65rem 1rem .55rem}.top h1{font-size:1.35rem}.controls{display:grid;grid-template-columns:max-content max-content max-content minmax(0,1fr) auto;align-items:center;gap:.4rem 2rem;margin-top:.45rem}.controls>.control-group,.advanced-options>.control-group{display:flex;align-items:center;gap:.45rem}.advanced-toggle{grid-column:5;display:grid;place-items:center;width:2.15rem;height:1.9rem;padding:.25rem;background:transparent!important;color:#315f73!important;box-shadow:none!important}.advanced-toggle svg{display:block;width:1.2rem;height:1.2rem;fill:none;stroke:currentColor;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round;transition:transform .16s ease}.advanced-toggle[aria-expanded="true"] svg{transform:rotate(180deg)}.advanced-options{grid-column:1/-1;display:flex;align-items:center;justify-content:flex-end;gap:2rem;padding-top:.25rem}.advanced-options[hidden]{display:none}.control-label{font-size:.78rem;letter-spacing:.03em;color:#60717d}.view-toggle{gap:.15rem}.view-toggle button{padding:.28rem .5rem;font-size:.9rem}.layout-toggle,.relevance-toggle{width:11.75rem}.layout-toggle button{display:grid;place-items:center;flex:1;width:auto;height:1.9rem;padding:.25rem}.layout-toggle svg,.relevance-toggle svg{display:block;width:1.2rem;height:1.2rem;fill:none;stroke:currentColor;stroke-width:1.6;stroke-linecap:round;stroke-linejoin:round}.relevance-toggle button{display:flex;align-items:center;justify-content:center;flex:1;min-width:0;gap:.22rem;height:1.9rem;padding:.25rem .42rem;font-variant-numeric:tabular-nums}.relevance-toggle .band-count{font-size:.78rem;font-weight:750}.control-group:nth-child(-n+3) .view-toggle{padding:.15rem;background:#edf2f4;border-radius:9px}.control-group:nth-child(-n+3) .view-toggle button.secondary{background:transparent;color:#315f73;box-shadow:none}.control-group:nth-child(-n+3) .view-toggle button.secondary[aria-pressed="true"]{background:#315f73;color:#fff;box-shadow:none}.control-group .relevance-toggle #band-high{color:#397657}.control-group .relevance-toggle #band-maybe{color:#315f73}.control-group .relevance-toggle #band-filtered{background:transparent;color:#a45149;box-shadow:none}.control-group .relevance-toggle #band-high[aria-pressed="true"]{background:#397657;color:#fff}.control-group .relevance-toggle #band-maybe[aria-pressed="true"]{background:#315f73;color:#fff}.control-group .relevance-toggle #band-filtered[aria-pressed="true"]{background:#a45149;color:#fff}.status{min-height:1.1rem;margin-top:.25rem;font-size:.84rem}@media(max-width:900px){.controls{display:flex;gap:.4rem 1rem}.controls>.control-group{order:1}.advanced-toggle{order:2;margin-left:auto}.advanced-options{order:3;width:100%;justify-content:flex-start;flex-wrap:wrap;gap:.4rem 1.25rem}}
 .advanced-toggle{display:flex;width:auto;gap:.3rem;padding:.25rem .45rem}.advanced-toggle-label{font-size:.78rem;font-weight:700}
</style>
""";
}

internal static class Dashboard
{
    public static readonly string Html = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>PersonalRSS</title><link rel="icon" href="/favicon.svg" type="image/svg+xml">
<style>
:root{color-scheme:light;--rail:270px;--green:#126a5b;--ink:#17212b;--muted:#607080;--line:#dbe3e7;--brand-dark:#173247;--brand-orange:#ff6800}*{box-sizing:border-box}body{font:15px system-ui;margin:0;color:var(--ink);background:#f3f6f7;overflow:hidden}.app{display:grid;grid-template-columns:var(--rail) minmax(0,1fr);height:100vh}.sidebar{display:flex;min-width:0;flex-direction:column;background:#fff;border-right:1px solid var(--line);box-shadow:5px 0 20px #2636400a;z-index:2}.brand{padding:1rem 1rem .75rem;border-bottom:1px solid #edf1f3}.brand-lockup{display:flex;align-items:center;gap:.55rem}.brand-copy{min-width:0}.brand-mark{display:block;width:2.35rem;height:2.9rem;flex:0 0 auto;background:url('/favicon.svg') center/contain no-repeat}.brand h1{font:700 1.3rem/1.2 Arial,sans-serif;margin:0;color:var(--brand-dark);letter-spacing:-.045em}.brand-rss{color:var(--brand-orange)}.brand p{margin:.12rem 0 0;color:#78868e;font-size:.78rem}.feed-heading{display:flex;align-items:center;gap:.5rem;padding:.85rem .85rem .35rem}.feed-heading h2{font-size:.75rem;margin:0;text-transform:uppercase;letter-spacing:.09em;color:#76848b}.feed-totals{margin-left:auto;display:flex;align-items:center;gap:.22rem}.feed-total{min-width:1.45rem;padding:.12rem .4rem;border-radius:999px;font-size:.74rem;font-weight:750;text-align:center}.refresh-button{padding:.28rem .45rem;border:0;border-radius:6px;background:transparent;color:#52636d;cursor:pointer;font-size:.8rem}.refresh-button:hover{background:#eef4f2;color:#0b5b4c}.refresh-button:disabled{opacity:.5;cursor:wait}#feeds{list-style:none;margin:0;padding:.15rem .45rem .75rem;overflow:auto;flex:1}.source-item{margin:1px 0}.feed-name{display:flex;align-items:center;min-width:0;gap:.5rem;padding:.48rem .55rem;border-radius:7px;color:#41515a;text-decoration:none}.feed-name:hover{background:#f0f5f3;color:#0b5b4c}.source-item.active .feed-name{background:#e4f2ed;color:#084c40;font-weight:720;box-shadow:inset 3px 0 #16866f}.has-unread .feed-name{font-weight:690;color:#263942}.feed-dot{width:.48rem;height:.48rem;border-radius:50%;background:#c4cfd3;flex:0 0 auto}.has-unread .feed-dot{background:#16866f;box-shadow:0 0 0 3px #16866f16}.feed-label{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.feed-counts{display:flex;align-items:center;gap:.2rem;margin-left:auto}.unread-count{min-width:1.35rem;padding:.1rem .38rem;border-radius:999px;font-size:.72rem;font-weight:750;text-align:center}.feed-error{color:#a33a2d;font-weight:800}.empty-feed{padding:.7rem;color:var(--muted)}.sidebar-footer{border-top:1px solid var(--line);background:#fbfcfc}.message{margin:0;padding:.45rem .8rem;min-height:1.85rem;color:#66767e;font-size:.75rem}.manage{border-top:1px solid #edf1f3}.manage>summary{list-style:none;padding:.75rem .85rem;color:#174d44;font-weight:720;cursor:pointer}.manage>summary::-webkit-details-marker{display:none}.manage>summary::before{content:'⚙';margin-right:.48rem;color:#60766f}.manage[open]>summary{background:#eef5f3}.manage-body{max-height:50vh;overflow:auto;padding:.4rem .55rem .7rem;background:#f7faf9}.manage-body details{margin:.35rem 0;border:1px solid #d9e2e0;border-radius:8px;background:#fff}.manage-body summary{padding:.55rem .65rem;color:#315b53;font-size:.86rem;font-weight:650;cursor:pointer}.manage-body form{display:grid;gap:.45rem;padding:0 .6rem .65rem}.manage-body input,.manage-body select,.manage-body button{min-width:0;width:100%;font:inherit;padding:.52rem .58rem;border:1px solid #bbc7c8;border-radius:7px}.manage-body button{background:var(--green);color:white;border:0;cursor:pointer}.manage-body button:disabled{opacity:.55;cursor:wait}.reader{min-width:0;height:100vh}.reader iframe{display:block;width:100%;height:100%;border:0;background:#f3f6f7}.welcome{display:grid;height:100%;place-items:center;padding:2rem;background:radial-gradient(circle at 50% 35%,#fff 0,#f3f6f7 54%)}.welcome-card{max-width:28rem;text-align:center;color:#52636d}.welcome-mark{display:block;width:2.6rem;height:3.2rem;margin:0 auto 1rem;background:url('/favicon.svg') center/contain no-repeat}.welcome h2{margin:.2rem 0;color:#263942}.welcome p{line-height:1.55}.mobile-bar{display:none}@media(max-width:760px){body{overflow:auto}.app{display:block;height:auto}.sidebar{height:auto;max-height:46vh;position:sticky;top:0;border-right:0;border-bottom:1px solid var(--line)}.brand{padding:.5rem .85rem}.brand-mark{width:1.55rem;height:1.9rem}.brand h1{font-size:1.15rem}.brand p{display:none}.feed-heading{padding-top:.6rem}#feeds{max-height:30vh}.reader{height:54vh;min-height:440px}.manage-body{max-height:35vh}.mobile-bar{display:block;font-size:.75rem;color:#7a878d;padding:0 .85rem .45rem}}@media(max-width:420px){:root{--rail:100%}.feed-name{padding:.42rem .5rem}.reader{min-height:520px}}
</style><style>.source-item--all{margin-bottom:.4rem;padding-bottom:.4rem;border-bottom:1px solid #edf1f3}.source-item--all .feed-name{font-weight:750}.feed-heading .refresh-button{margin-left:auto}[hidden]{display:none!important}.app{grid-template-rows:minmax(0,1fr)}.sidebar{height:100vh;overflow:hidden}#feeds{min-height:0}.sidebar-footer{position:relative;margin-top:auto;z-index:4}.manage[open]>.manage-body{position:absolute;left:0;right:0;bottom:100%;max-height:calc(100vh - 5rem);overflow:auto;border-top:1px solid #cfdad7;box-shadow:0 -12px 30px #1d342d24}.topic-rescore-status{display:grid;grid-template-columns:auto minmax(0,1fr) auto;align-items:center;gap:.55rem;margin:.35rem 0;padding:.65rem .7rem;border:1px solid #9eb8c4;border-radius:8px;background:#e8f1f5;color:#244b5d;font-size:.8rem;line-height:1.35}.topic-rescore-status.error{border-color:#d7a9a2;background:#f8ecea;color:#7a2f26}.topic-rescore-status button{width:auto;padding:.32rem .5rem}.topic-rescore-spinner{width:.9rem;height:.9rem;border:2px solid #315f7340;border-top-color:#315f73;border-radius:50%;animation:topic-spin .75s linear infinite}.topic-rescore-status.error .topic-rescore-spinner{display:none}@keyframes topic-spin{to{transform:rotate(360deg)}}@media(max-width:760px){.sidebar{height:auto}.sidebar:has(.manage[open]){height:100vh;max-height:100vh}}</style></head>
<body><div class="app"><aside class="sidebar"><div class="brand"><div class="brand-lockup"><span class="brand-mark" aria-hidden="true"></span><div class="brand-copy"><h1><span>Personal</span><span class="brand-rss">RSS</span></h1><p>Your feeds, quietly filtered.</p></div></div></div><div class="feed-heading"><h2>Feeds</h2><button id="refresh" class="refresh-button" type="button" title="Refresh all feeds">↻ Refresh</button></div><p class="mobile-bar">Choose a feed, then read below.</p><ul id="feeds"><li class="empty-feed">Loading feeds…</li></ul><div class="sidebar-footer"><p id="message" class="message" aria-live="polite"></p><details class="manage"><summary>Manage feeds</summary><div class="manage-body"><details><summary>Add a feed</summary><form id="add"><input name="name" placeholder="Feed name" aria-label="Feed name" required><input name="url" type="url" placeholder="Feed address" aria-label="Feed address" required><button>Add feed</button></form></details><details><summary>Import OPML</summary><form id="import"><input name="file" type="file" accept=".opml,.xml,text/x-opml,application/xml,text/xml" required><button>Import feeds</button></form></details><details><summary>Rename a feed</summary><form id="rename"><select name="id" aria-label="Feed to rename" required><option value="">Loading feeds…</option></select><input name="name" aria-label="New feed name" placeholder="New name" maxlength="200" required><button>Rename feed</button></form></details></div></details></div></aside><main class="reader"><div id="welcome" class="welcome"><div class="welcome-card"><span class="welcome-mark" role="img" aria-label="PersonalRSS"></span><h2>Choose a feed</h2><p>Select one from the compact list to read its posts here. Unread counts stay visible while you read.</p></div></div><iframe id="reader-frame" name="reader-frame" title="Feed articles" hidden></iframe></main></div>
<script>
const list=document.querySelector('#feeds'),message=document.querySelector('#message'),frame=document.querySelector('#reader-frame'),welcome=document.querySelector('#welcome'),refreshButton=document.querySelector('#refresh');
const renameForm=document.querySelector('#rename'),renameSelect=renameForm.querySelector('select'),renameButton=renameForm.querySelector('button');
document.querySelector('.manage>summary').textContent='Manage';
const removeDetails=document.createElement('details');removeDetails.innerHTML='<summary>Remove a feed</summary><form id="remove-feed"><select name="id" aria-label="Feed to remove" required><option value="">Loading feeds…</option></select><button style="background:#a33a2d">Remove feed</button></form>';document.querySelector('.manage-body').append(removeDetails);
const removeForm=document.querySelector('#remove-feed'),removeSelect=removeForm.querySelector('select'),removeButton=removeForm.querySelector('button');
const preferredTopicDetails=document.createElement('details');preferredTopicDetails.innerHTML='<summary>Always-included topics</summary><p style="margin:.1rem .65rem .55rem;color:#66767e;font-size:.8rem;line-height:1.4">Exact topics and phrases here are always High. Matching uses whole words, ignores case and most punctuation, preserves percent signs, and can be edited or removed.</p><form id="add-preferred-topic"><input name="phrase" placeholder="Topic or phrase to always include" aria-label="Topic or phrase to always include" minlength="2" maxlength="120" required><button>Add always topic</button></form><ul id="preferred-topics" style="display:grid;gap:.35rem;list-style:none;margin:.1rem .6rem .65rem;padding:0"></ul>';document.querySelector('.manage-body').append(preferredTopicDetails);
const preferredTopicForm=document.querySelector('#add-preferred-topic'),preferredTopicInput=preferredTopicForm.querySelector('input'),preferredTopicButton=preferredTopicForm.querySelector('button'),preferredTopicList=document.querySelector('#preferred-topics');
const avoidedTopicDetails=document.createElement('details');avoidedTopicDetails.innerHTML='<summary>Avoided topics</summary><p style="margin:.1rem .65rem .55rem;color:#66767e;font-size:.8rem;line-height:1.4">Only phrases you add here are automatic rules. Matching uses whole words, ignores case and most punctuation, preserves percent signs, and can be edited or removed.</p><form id="add-avoided-topic"><input name="phrase" placeholder="Topic or phrase to avoid" aria-label="Topic or phrase to avoid" minlength="2" maxlength="120" required><button>Add avoided topic</button></form><ul id="avoided-topics" style="display:grid;gap:.35rem;list-style:none;margin:.1rem .6rem .65rem;padding:0"></ul>';document.querySelector('.manage-body').append(avoidedTopicDetails);
const avoidedTopicForm=document.querySelector('#add-avoided-topic'),avoidedTopicInput=avoidedTopicForm.querySelector('input'),avoidedTopicButton=avoidedTopicForm.querySelector('button'),avoidedTopicList=document.querySelector('#avoided-topics');
const topicRescoreStatus=document.createElement('div');topicRescoreStatus.className='topic-rescore-status';topicRescoreStatus.hidden=true;topicRescoreStatus.setAttribute('role','status');topicRescoreStatus.setAttribute('aria-live','polite');topicRescoreStatus.innerHTML='<span class="topic-rescore-spinner" aria-hidden="true"></span><span id="topic-rescore-text"></span><button id="topic-rescore-retry" type="button" hidden>Retry</button>';preferredTopicDetails.before(topicRescoreStatus);const topicRescoreText=document.querySelector('#topic-rescore-text'),topicRescoreRetry=document.querySelector('#topic-rescore-retry'),topicRescoreSpinner=topicRescoreStatus.querySelector('.topic-rescore-spinner');let topicRescoreBusy=false;
const localAiDetails=document.createElement('details');localAiDetails.innerHTML='<summary>Local AI</summary><div style="display:grid;gap:.55rem;padding:0 .65rem .7rem"><label style="display:flex;align-items:center;gap:.45rem;font-size:.84rem"><input id="local-ai-enabled" type="checkbox" style="width:auto"> Use automatic Local AI review</label><label style="display:grid;gap:.25rem;color:#66767e;font-size:.78rem">Model<select id="local-ai-model" aria-label="Local AI model"><option value="ling-3.0-tiny">ling-3.0-tiny</option></select></label><p id="local-ai-status" style="height:5.6em;margin:0;color:#66767e;font-size:.78rem;line-height:1.4;display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:4;overflow:clip">Checking LM Studio…</p><div style="display:grid;grid-template-columns:1fr 1fr 1fr;gap:.4rem"><button id="local-ai-start" type="button">Start server</button><button id="local-ai-stop" type="button" style="background:#52636d">Stop server</button><button id="local-ai-test" type="button" style="background:#e7eeec;color:#174d44">Test</button></div><p style="margin:0;color:#78868e;font-size:.75rem;line-height:1.4">Unread, unrated posts are reviewed automatically in the background. Invalid or uncertain replies leave the local score unchanged.</p></div>';document.querySelector('.manage-body').append(localAiDetails);
const localAiEnabled=document.querySelector('#local-ai-enabled'),localAiModel=document.querySelector('#local-ai-model'),localAiStatus=document.querySelector('#local-ai-status'),localAiStart=document.querySelector('#local-ai-start'),localAiStop=document.querySelector('#local-ai-stop'),localAiTest=document.querySelector('#local-ai-test');let localAiSettings={enabled:false,endpoint:'http://localhost:1234/api/v1/chat',model:'ling-3.0-tiny'};
function syncFeedOptions(select,button,feeds){const selected=select.value;select.replaceChildren();if(!feeds.length){const option=document.createElement('option');option.textContent='No feeds available';option.value='';select.append(option);button.disabled=true;return}for(const feed of feeds){const option=document.createElement('option');option.value=feed.id;option.textContent=feed.name;select.append(option)}if(feeds.some(feed=>feed.id===selected))select.value=selected;button.disabled=false}
function syncManagementOptions(feeds){syncFeedOptions(renameSelect,renameButton,feeds);syncFeedOptions(removeSelect,removeButton,feeds)}
function renderPreferredTopics(rules){preferredTopicList.replaceChildren();if(!rules.length){const empty=document.createElement('li');empty.textContent='No always-included topic rules yet.';empty.style.cssText='color:#78868e;font-size:.8rem;padding:.25rem .05rem';preferredTopicList.append(empty);syncTopicControls();return}for(const rule of rules){const item=document.createElement('li');item.style.cssText='display:grid;grid-template-columns:minmax(0,1fr) auto auto;align-items:center;gap:.3rem;padding:.4rem .45rem;border:1px solid #d9e2e0;border-radius:7px;background:#fff';const phrase=document.createElement('span');phrase.textContent=rule.phrase;phrase.style.cssText='overflow:hidden;text-overflow:ellipsis';const edit=document.createElement('button');edit.type='button';edit.textContent='Edit';edit.style.cssText='width:auto;padding:.3rem .45rem;background:#e7eeec;color:#174d44';edit.onclick=async()=>{const changed=prompt('Edit the always-included topic or phrase:',rule.phrase);if(changed===null)return;await savePreferredTopic(`/api/preferences/preferred-topics/${rule.id}`,'PUT',changed,'Always-included topic updated.')};const remove=document.createElement('button');remove.type='button';remove.textContent='Remove';remove.style.cssText='width:auto;padding:.3rem .45rem;background:#f4e7e5;color:#7a2f26';remove.onclick=()=>deletePreferredTopic(rule);item.append(phrase,edit,remove);preferredTopicList.append(item)}syncTopicControls()}
async function loadPreferredTopics(){const response=await fetch('/api/preferences/preferred-topics');if(!response.ok)throw new Error('Could not load always-included topics.');const rules=await response.json();renderPreferredTopics(rules);return rules}
function renderAvoidedTopics(rules){avoidedTopicList.replaceChildren();if(!rules.length){const empty=document.createElement('li');empty.textContent='No avoided-topic rules yet.';empty.style.cssText='color:#78868e;font-size:.8rem;padding:.25rem .05rem';avoidedTopicList.append(empty);syncTopicControls();return}for(const rule of rules){const item=document.createElement('li');item.style.cssText='display:grid;grid-template-columns:minmax(0,1fr) auto auto;align-items:center;gap:.3rem;padding:.4rem .45rem;border:1px solid #d9e2e0;border-radius:7px;background:#fff';const phrase=document.createElement('span');phrase.textContent=rule.phrase;phrase.style.cssText='overflow:hidden;text-overflow:ellipsis';const edit=document.createElement('button');edit.type='button';edit.textContent='Edit';edit.style.cssText='width:auto;padding:.3rem .45rem;background:#e7eeec;color:#174d44';edit.onclick=async()=>{const changed=prompt('Edit the avoided topic or phrase:',rule.phrase);if(changed===null)return;await saveAvoidedTopic(`/api/preferences/avoided-topics/${rule.id}`,'PUT',changed,'Avoided topic updated.')};const remove=document.createElement('button');remove.type='button';remove.textContent='Remove';remove.style.cssText='width:auto;padding:.3rem .45rem;background:#f4e7e5;color:#7a2f26';remove.onclick=()=>deleteAvoidedTopic(rule);item.append(phrase,edit,remove);avoidedTopicList.append(item)}syncTopicControls()}
async function loadAvoidedTopics(){const response=await fetch('/api/preferences/avoided-topics');if(!response.ok)throw new Error('Could not load avoided topics.');const rules=await response.json();renderAvoidedTopics(rules);return rules}
function localAiBusy(busy){for(const control of [localAiEnabled,localAiModel,localAiStart,localAiStop,localAiTest])control.disabled=busy}
function renderLocalAi(data){localAiSettings=data.settings;localAiEnabled.checked=localAiSettings.enabled;const models=data.status.models??[],current=localAiSettings.model;localAiModel.replaceChildren();if(!models.some(model=>model.key===current)){const option=document.createElement('option');option.value=current;option.textContent=current;localAiModel.append(option)}for(const model of models){const option=document.createElement('option');option.value=model.key;option.textContent=model.displayName===model.key?model.key:`${model.displayName} — ${model.key}`;localAiModel.append(option)}localAiModel.value=current;const running=data.status.running,automatic=data.automation;const serverText=running?`LM Studio is running on port ${data.status.port}.`:(data.status.cliAvailable?'LM Studio is stopped.':'The lms command is unavailable.');const automaticText=localAiSettings.enabled&&automatic?` ${automatic.message} Session: ${automatic.reviewed} reviewed, ${automatic.accepted} accepted, ${automatic.neutral} kept local, ${automatic.failed} failed.`:' Automatic review is off.';localAiStatus.textContent=serverText+automaticText;if(data.status.error&&!running)localAiStatus.textContent+=` ${data.status.error}`;localAiStart.disabled=running;localAiStop.disabled=!running;localAiTest.disabled=!running}
async function loadLocalAi(){const response=await fetch('/api/preferences/local-ai');if(!response.ok)throw new Error('Could not load Local AI settings.');const data=await response.json();renderLocalAi(data);return data}
async function saveLocalAi(){const response=await fetch('/api/preferences/local-ai',{method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify({enabled:localAiEnabled.checked,endpoint:localAiSettings.endpoint,model:localAiModel.value})});if(!response.ok)throw new Error(await errorMessage(response,'Could not save Local AI settings.'));localAiSettings=await response.json();return loadLocalAi()}
async function controlLocalAi(action){localAiBusy(true);localAiStatus.textContent=`${action==='start'?'Starting':'Stopping'} LM Studio server…`;try{const response=await fetch(`/api/preferences/local-ai/server/${action}`,{method:'POST'});if(!response.ok)throw new Error(await errorMessage(response,`Could not ${action} LM Studio.`));await loadLocalAi()}catch(error){localAiStatus.textContent=error.message}finally{localAiBusy(false);await loadLocalAi().catch(()=>{})}}
function syncTopicControls(){for(const control of [...preferredTopicDetails.querySelectorAll('input,button'),...avoidedTopicDetails.querySelectorAll('input,button')])control.disabled=topicRescoreBusy;preferredTopicDetails.setAttribute('aria-busy',String(topicRescoreBusy));avoidedTopicDetails.setAttribute('aria-busy',String(topicRescoreBusy))}
function setTopicRescoreState(busy,text,error=false){topicRescoreBusy=busy;syncTopicControls();topicRescoreStatus.hidden=!text;topicRescoreStatus.classList.toggle('error',error);topicRescoreSpinner.hidden=!busy;topicRescoreText.textContent=text;topicRescoreRetry.hidden=!error}
async function refreshAfterTopicRescore(){const feeds=await getFeeds();renderFeeds(feeds);if(!frame.hidden)frame.contentWindow.location.reload()}
async function waitForTopicRescore(generation,completedText){setTopicRescoreState(true,'Rule saved. Recalculating relevance for stored posts…');while(true){let response;try{response=await fetch('/api/articles/rescore/status',{cache:'no-store'})}catch{response=null}if(!response?.ok){setTopicRescoreState(false,'The rule was saved, but recalculation status could not be checked.',true);return false}const status=await response.json();if(status.generation<generation||status.state==='queued'||status.state==='running'){setTopicRescoreState(true,status.state==='queued'?'Rule saved. Relevance update is queued…':'Rule saved. Recalculating relevance for stored posts…');await new Promise(resolve=>setTimeout(resolve,500));continue}if(status.state==='failed'){setTopicRescoreState(false,'The rule was saved, but relevance could not be recalculated.',true);return false}if(status.state==='completed'){await refreshAfterTopicRescore();setTopicRescoreState(false,completedText);message.textContent=completedText;return true}setTopicRescoreState(false,'The rule was saved, but recalculation did not start.',true);return false}}
async function finishTopicChange(response,statusText){const result=await response.json();await Promise.all([loadPreferredTopics(),loadAvoidedTopics()]);message.textContent='';return waitForTopicRescore(result.rescore.generation,statusText)}
async function savePreferredTopic(url,method,phrase,statusText){setTopicRescoreState(true,'Saving the always-included topic…');let response;try{response=await fetch(url,{method,headers:{'content-type':'application/json'},body:JSON.stringify({phrase})})}catch{response=null}if(!response?.ok){const failure=response?await errorMessage(response,'Could not save that always-included topic.'):'Could not save that always-included topic.';setTopicRescoreState(false,failure,true);return false}await finishTopicChange(response,statusText);return true}
async function deletePreferredTopic(rule){setTopicRescoreState(true,`Removing always-included topic “${rule.phrase}”…`);let response;try{response=await fetch(`/api/preferences/preferred-topics/${rule.id}`,{method:'DELETE'})}catch{response=null}if(!response?.ok){const failure=response?.status===404?'That always-included topic has already been removed.':'Could not remove that always-included topic.';setTopicRescoreState(false,failure,true);return}await finishTopicChange(response,'Always-included topic removed; relevance is up to date.')}
async function saveAvoidedTopic(url,method,phrase,statusText){setTopicRescoreState(true,'Saving the avoided topic…');let response;try{response=await fetch(url,{method,headers:{'content-type':'application/json'},body:JSON.stringify({phrase})})}catch{response=null}if(!response?.ok){const failure=response?await errorMessage(response,'Could not save that avoided topic.'):'Could not save that avoided topic.';setTopicRescoreState(false,failure,true);return false}await finishTopicChange(response,statusText);return true}
async function deleteAvoidedTopic(rule){setTopicRescoreState(true,`Removing avoided topic “${rule.phrase}”…`);let response;try{response=await fetch(`/api/preferences/avoided-topics/${rule.id}`,{method:'DELETE'})}catch{response=null}if(!response?.ok){const failure=response?.status===404?'That avoided topic has already been removed.':'Could not remove that avoided topic.';setTopicRescoreState(false,failure,true);return}await finishTopicChange(response,'Avoided topic removed; relevance is up to date.')}
async function retryTopicRescore(){setTopicRescoreState(true,'Queuing relevance recalculation…');const response=await fetch('/api/articles/rescore/background',{method:'POST'});if(!response.ok){setTopicRescoreState(false,'Could not start relevance recalculation.',true);return}const result=await response.json();await waitForTopicRescore(result.rescore.generation,'Relevance is up to date.')}
async function resumeTopicRescore(){const response=await fetch('/api/articles/rescore/status',{cache:'no-store'});if(!response.ok)return;const status=await response.json();if(status.state==='queued'||status.state==='running')await waitForTopicRescore(status.generation,'Relevance is up to date.')}
topicRescoreRetry.onclick=()=>retryTopicRescore().catch(()=>setTopicRescoreState(false,'Could not start relevance recalculation.',true));
function selectedSlug(){const params=new URLSearchParams(location.search);return params.get('all')==='1'?'*':params.get('feed')||localStorage.getItem('personalrss.selectedFeed')||''}
function renderFeeds(feeds){syncManagementOptions(feeds);list.replaceChildren();const highTotal=feeds.reduce((sum,feed)=>sum+(feed.unreadCount??0),0),maybeTotal=feeds.reduce((sum,feed)=>sum+(feed.maybeUnreadCount??0),0),recommendedTotal=highTotal+maybeTotal,wanted=selectedSlug();if(!feeds.length){list.innerHTML='<li class="empty-feed">No feeds yet. Use Manage feeds to add one.</li>';showWelcome();return}const allItem=document.createElement('li'),allLink=document.createElement('a');allItem.dataset.slug='*';allItem.className=`source-item source-item--all ${recommendedTotal>0?'has-unread':'is-read'}${wanted==='*'?' active':''}`;allLink.className='feed-name';allLink.href='/?all=1';allLink.title=`All feeds — ${highTotal} unread High and ${maybeTotal} unread Maybe posts, sorted by relevance`;const allCounts=`<span class="feed-counts">${highTotal>0?`<span class="unread-count high" title="${highTotal} unread High ${highTotal===1?'post':'posts'}" aria-label="${highTotal} unread High">${highTotal}</span>`:''}${maybeTotal>0?`<span class="unread-count maybe" title="${maybeTotal} unread Maybe ${maybeTotal===1?'post':'posts'}" aria-label="${maybeTotal} unread Maybe">${maybeTotal}</span>`:''}</span>`;allLink.innerHTML=`<span class="feed-dot" aria-hidden="true"></span><span class="feed-label">All feeds</span>${allCounts}`;allLink.onclick=event=>{event.preventDefault();selectAllFeeds(true)};allItem.append(allLink);list.append(allItem);const selected=feeds.find(feed=>feed.slug===wanted);for(const f of feeds){const li=document.createElement('li'),high=f.unreadCount??0,maybe=f.maybeUnreadCount??0,a=document.createElement('a');li.dataset.slug=f.slug;li.className=`source-item ${high+maybe>0?'has-unread':'is-read'}${selected?.id===f.id?' active':''}`;a.className='feed-name';a.href=`/?feed=${encodeURIComponent(f.slug)}`;a.title=f.lastError?`${f.name} — refresh error: ${f.lastError}`:f.name;const counts=`<span class="feed-counts">${high>0?`<span class="unread-count high" title="${high} unread High ${high===1?'post':'posts'}" aria-label="${high} unread High">${high}</span>`:''}${maybe>0?`<span class="unread-count maybe" title="${maybe} unread Maybe ${maybe===1?'post':'posts'}" aria-label="${maybe} unread Maybe">${maybe}</span>`:''}${f.lastError?'<span class="feed-error" aria-label="Refresh error">!</span>':''}</span>`;a.innerHTML=`<span class="feed-dot" aria-hidden="true"></span><span class="feed-label">${esc(f.name)}</span>${counts}`;a.onclick=event=>{event.preventDefault();selectFeed(f,true)};li.append(a);list.append(li)}if(wanted==='*')selectAllFeeds(false);else if(selected)selectFeed(selected,false);else showWelcome()}
function selectAllFeeds(pushState){localStorage.setItem('personalrss.selectedFeed','*');if(pushState)history.pushState({all:true},'','/?all=1');for(const item of list.querySelectorAll('.source-item'))item.classList.toggle('active',item.dataset.slug==='*');welcome.hidden=true;frame.hidden=false;const target='/preview/all?embedded=1&all=1',alreadySelected=frame.src.endsWith(target);if(!alreadySelected)frame.src=target;else if(pushState)frame.contentWindow.location.reload();if(pushState&&innerWidth<=760)setTimeout(()=>frame.scrollIntoView({behavior:'smooth',block:'start'}),0)}
function selectFeed(feed,pushState){localStorage.setItem('personalrss.selectedFeed',feed.slug);if(pushState)history.pushState({feed:feed.slug},'',`/?feed=${encodeURIComponent(feed.slug)}`);for(const item of list.querySelectorAll('.source-item'))item.classList.toggle('active',item.dataset.slug===feed.slug);welcome.hidden=true;frame.hidden=false;const target=`/preview/${encodeURIComponent(feed.slug)}?embedded=1`,alreadySelected=frame.src.endsWith(target);if(!alreadySelected)frame.src=target;else if(pushState)frame.contentWindow.location.reload();if(pushState&&innerWidth<=760)setTimeout(()=>frame.scrollIntoView({behavior:'smooth',block:'start'}),0)}
function showWelcome(){frame.hidden=true;welcome.hidden=false}
async function getFeeds(){const response=await fetch('/api/feeds');if(!response.ok)throw new Error('Could not load feeds.');return response.json()}
async function refreshFeed(feed){try{const response=await fetch(`/api/feeds/${feed.id}/refresh`,{method:'POST'});return{ok:response.ok}}catch{return{ok:false}}}
async function refreshFeeds(feeds){const results=new Array(feeds.length),queue=feeds.map((feed,index)=>({feed,index}));async function worker(){while(queue.length){const item=queue.shift();if(item)results[item.index]=await refreshFeed(item.feed)}}await Promise.all(Array.from({length:Math.min(4,feeds.length)},worker));return results}
let lastFeedRefresh=0;
async function loadAndRefresh(resetRelevance=false,refreshActivePage=false){
  if(resetRelevance)localStorage.setItem('personalrss.relevanceBand','high');
  refreshButton.disabled=true;
  try{
    let feeds=await getFeeds();
    renderFeeds(feeds);
    if(!feeds.length){message.textContent='';lastFeedRefresh=Date.now();return}
    message.textContent=`Refreshing ${feeds.length} ${feeds.length===1?'feed':'feeds'}…`;
    const results=await refreshFeeds(feeds);
    feeds=await getFeeds();
    renderFeeds(feeds);
    lastFeedRefresh=Date.now();
    if(!frame.hidden){
      if(refreshActivePage)frame.contentWindow.location.reload();
      else frame.contentWindow.postMessage({type:'personalrss-feeds-refreshed'},location.origin);
    }
    const high=feeds.reduce((sum,feed)=>sum+(feed.unreadCount??0),0),maybe=feeds.reduce((sum,feed)=>sum+(feed.maybeUnreadCount??0),0),failed=results.filter(result=>!result.ok).length;
    message.textContent=`${high} High · ${maybe} Maybe${failed?` · ${failed} failed`:''}`;
  }finally{refreshButton.disabled=false}
}
function refreshOnReturn(){
  if(document.hidden||refreshButton.disabled||Date.now()-lastFeedRefresh<15*60*1000)return;
  loadAndRefresh().catch(error=>{message.textContent=error.message});
}
renameForm.onsubmit=async e=>{e.preventDefault();const data=new FormData(e.target),id=data.get('id'),name=data.get('name');renameButton.disabled=true;const response=await fetch(`/api/feeds/${id}`,{method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify({name})});message.textContent=response.ok?'Feed renamed.':await errorMessage(response,'Could not rename feed.');if(response.ok){e.target.elements.name.value='';renderFeeds(await getFeeds())}else renameButton.disabled=false};
removeForm.onsubmit=async e=>{e.preventDefault();const feeds=await getFeeds(),feed=feeds.find(item=>item.id===removeSelect.value);if(!feed)return;if(!confirm(`Remove “${feed.name}”?\n\nThis permanently deletes the feed, its stored articles, and their feedback.`))return;removeButton.disabled=true;message.textContent=`Removing ${feed.name}…`;const response=await fetch(`/api/feeds/${feed.id}`,{method:'DELETE'});if(!response.ok){message.textContent=response.status===404?'This feed has already been removed.':'Could not remove this feed.';removeButton.disabled=false;return}if(selectedSlug()===feed.slug){localStorage.removeItem('personalrss.selectedFeed');history.replaceState({},'','/');frame.src='about:blank';showWelcome()}message.textContent='Feed removed.';renderFeeds(await getFeeds())};
preferredTopicForm.onsubmit=async e=>{e.preventDefault();const saved=await savePreferredTopic('/api/preferences/preferred-topics','POST',preferredTopicInput.value,'Always-included topic added; relevance is up to date.');if(saved)e.target.reset()};
avoidedTopicForm.onsubmit=async e=>{e.preventDefault();const saved=await saveAvoidedTopic('/api/preferences/avoided-topics','POST',avoidedTopicInput.value,'Avoided topic added; relevance is up to date.');if(saved)e.target.reset()};
localAiEnabled.onchange=()=>saveLocalAi().catch(error=>{localAiStatus.textContent=error.message});localAiModel.onchange=()=>saveLocalAi().catch(error=>{localAiStatus.textContent=error.message});localAiStart.onclick=()=>controlLocalAi('start');localAiStop.onclick=()=>controlLocalAi('stop');localAiTest.onclick=async()=>{localAiBusy(true);localAiStatus.textContent='Testing the selected model…';try{const response=await fetch('/api/preferences/local-ai/test',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(localAiSettings)});const result=await response.json();localAiStatus.textContent=result.message}catch{localAiStatus.textContent='Could not test the selected model.'}finally{localAiBusy(false);await loadLocalAi().catch(()=>{})}};
document.querySelector('#add').onsubmit=async e=>{e.preventDefault();const d=new FormData(e.target);const r=await fetch('/api/feeds',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({name:d.get('name'),url:d.get('url')})});message.textContent=r.ok?'Feed added.':await errorMessage(r,'Could not add feed.');if(r.ok){e.target.reset();await loadAndRefresh()}};
document.querySelector('#import').onsubmit=async e=>{e.preventDefault();const button=e.target.querySelector('button');button.disabled=true;message.textContent='Importing subscriptions…';const r=await fetch('/api/feeds/import/opml',{method:'POST',body:new FormData(e.target)});if(r.ok){const result=await r.json();message.textContent=`Import complete: ${result.added} added, ${result.skipped} already present, ${result.invalid} invalid.`;e.target.reset();await loadAndRefresh()}else message.textContent=await errorMessage(r,'Could not import that OPML file.');button.disabled=false};
async function errorMessage(r,fallback){try{const body=await r.json();return body.error??Object.values(body.errors??{}).flat()[0]??fallback}catch{return fallback}}function esc(s){const d=document.createElement('div');d.textContent=s??'';return d.innerHTML}
refreshButton.onclick=()=>loadAndRefresh(true,true).catch(error=>{message.textContent=error.message});
document.addEventListener('visibilitychange',refreshOnReturn);
addEventListener('focus',refreshOnReturn);
addEventListener('popstate',async()=>renderFeeds(await getFeeds()));
addEventListener('message',async event=>{if(event.origin!==location.origin)return;if(event.data?.type==='personalrss-feed-changed'){renderFeeds(await getFeeds());await Promise.all([loadPreferredTopics(),loadAvoidedTopics()])}if(event.data?.type==='personalrss-feed-removed'){localStorage.removeItem('personalrss.selectedFeed');history.replaceState({},'','/');renderFeeds(await getFeeds())}});
Promise.all([loadAndRefresh(true),loadPreferredTopics(),loadAvoidedTopics(),loadLocalAi(),resumeTopicRescore()]).catch(error=>{message.textContent=error.message;console.error(error)});
setInterval(()=>loadLocalAi().catch(()=>{}),5000);
</script></body></html>
""".Replace("</head>", Theme.Style + "</head>").Replace("</body>", StartupPanel.Html + FeedQualityPanel.Html + CorrectionReview.Html + CorrectionReview.History + "</body>");
}

internal static class PreviewPage
{
    public static readonly string Html = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Article preview — PersonalRSS</title><link rel="icon" href="/favicon.svg" type="image/svg+xml">
<style>
:root{color-scheme:light}*{box-sizing:border-box}body{font:16px system-ui;margin:0;color:#17212b;background:#f3f6f7}header{position:sticky;top:0;z-index:2;background:#ffffffee;backdrop-filter:blur(10px);border-bottom:1px solid #dbe3e7}header>div,main{max-width:1050px;margin:auto;padding:1rem 1.25rem}body.embedded header>div,body.embedded main{max-width:1120px}.top{display:flex;align-items:center;gap:.7rem;flex-wrap:wrap}body.embedded .back-link{display:none}h1{font-size:1.5rem;margin:0 auto 0 0}a{color:#126a5b}button,input{font:inherit}button{padding:.55rem .75rem;border:0;border-radius:8px;background:#126a5b;color:white;cursor:pointer}button.secondary{background:#e7eeec;color:#174d44}button.negative{background:#f4e7e5;color:#7a2f26}button.secondary[aria-pressed="true"]{background:#126a5b;color:white;box-shadow:0 0 0 3px #126a5b33}button.negative[aria-pressed="true"]{background:#a33a2d;color:white;box-shadow:0 0 0 3px #a33a2d33}button:disabled{opacity:.55;cursor:wait}.controls{display:flex;align-items:center;gap:.7rem 1rem;flex-wrap:wrap;margin-top:.8rem}.view-toggle{display:flex;gap:.35rem}.view-toggle button{padding:.38rem .65rem}.control-group{display:flex;align-items:center;gap:.5rem}.control-label{color:#52636d;font-size:.9rem;font-weight:700}.auto-read{display:flex;align-items:center;gap:.35rem}.status{min-height:1.5rem;color:#52636d}.cards{display:grid;gap:1rem}.card{display:grid;grid-template-columns:minmax(0,1fr) 230px;gap:1rem;background:white;border:1px solid #dce4e8;border-radius:14px;padding:1.1rem;box-shadow:0 6px 20px #23323d0b}.card.is-unread{border-left:5px solid #16866f;box-shadow:0 7px 24px #126a5b17}.card.is-read{background:#f9fbfb;border-color:#dfe6e9}.card.no-image,.card.is-expanded{grid-template-columns:1fr}.card.is-expanded{grid-column:1/-1}.card.is-expanded>.image{display:none}.card h2{font-size:1.2rem;line-height:1.3;margin:.15rem 0}.meta{display:flex;align-items:center;gap:.45rem;flex-wrap:wrap;color:#64747d;font-size:.88rem}.read-state{display:inline-block;padding:.16rem .5rem;border:0;border-radius:999px;font-size:.75rem;font-weight:750;letter-spacing:.03em;text-transform:uppercase;cursor:pointer}.read-state[aria-pressed="true"]{background:#126a5b;color:white}.read-state[aria-pressed="false"]{background:#e3e9eb;color:#5f6d75;box-shadow:none}.is-read h2 a{color:#50616a}.summary{line-height:1.55;color:#33434c;display:-webkit-box;-webkit-line-clamp:5;-webkit-box-orient:vertical;overflow:hidden}.summary[hidden],.full-content[hidden],.content-toggle[hidden]{display:none}.content-toggle{display:block;background:transparent;color:#126a5b;padding:.2rem 0;margin:.15rem 0 0;border-radius:0;font-weight:700;text-align:left}.card.is-expanded .content-toggle-top{margin:0 0 .65rem}.card.is-expanded .content-toggle-bottom{margin:.65rem 0 0}.ranking-explanation{font-size:.85rem;color:#52636d;margin:.5rem 0}.ranking-explanation summary{cursor:pointer;width:fit-content}.actions{display:flex;gap:.35rem;flex-wrap:wrap;margin-top:.55rem}.actions button{padding:.38rem .58rem;border-radius:7px;font-size:.9rem}.cards.hide-voting .actions,.cards:not(.show-learning) .score-meta,.cards:not(.show-learning) .reason{display:none}.image{width:100%;height:165px;object-fit:cover;border-radius:10px;background:#e9eeef}.full-content{max-width:760px;line-height:1.65;color:#273841}.full-content img{display:block;max-width:100%;height:auto;margin:1rem auto;border-radius:8px}.full-content table{display:block;max-width:100%;overflow-x:auto;border-collapse:collapse}.full-content th,.full-content td{padding:.35rem .55rem;border:1px solid #d7e0e4}.full-content pre{max-width:100%;overflow-x:auto;padding:.8rem;background:#eef2f3;border-radius:8px}.full-content blockquote{margin-left:0;padding-left:1rem;border-left:3px solid #b8c8ce;color:#53656e}.cards.layout-expanded .card{grid-template-columns:1fr;grid-column:1/-1}.cards.layout-expanded .card>.image{display:none}.cards.layout-expanded .summary:not([hidden]){display:block;-webkit-line-clamp:unset;overflow:visible}.read-sentinel{grid-column:1/-1;height:1px}.load-older{display:block;margin:1rem auto 0}.load-older[hidden]{display:none}.empty{background:white;padding:2rem;border-radius:14px;text-align:center;color:#607080}.cards.layout-scan .card:not(.is-expanded){grid-template-columns:minmax(250px,38%) minmax(0,1fr);padding:.75rem}.cards.layout-scan .card:not(.is-expanded)>.image{order:-1;height:230px}.cards.layout-scan .card:not(.is-expanded)>.article-body{align-self:center;padding:.45rem}.cards.layout-scan .card:not(.is-expanded) h2{font-size:1.55rem;line-height:1.22;margin:.65rem 0}.cards.layout-scan .card:not(.is-expanded) .meta-details,.cards.layout-scan .card:not(.is-expanded) .summary{display:none}.cards.layout-gallery{grid-template-columns:repeat(auto-fill,minmax(270px,1fr))}.cards.layout-gallery .card:not(.is-expanded){grid-template-columns:1fr;padding:.75rem;align-content:start}.cards.layout-gallery .card:not(.is-expanded)>.image{order:-1;height:210px}.cards.layout-gallery .card:not(.is-expanded) h2{font-size:1.25rem;margin:.65rem .2rem}.cards.layout-gallery .card:not(.is-expanded) .meta{margin:.15rem .2rem}.cards.layout-gallery .card:not(.is-expanded) .meta-details,.cards.layout-gallery .card:not(.is-expanded) .summary{display:none}.cards.layout-gallery .card:not(.is-expanded) .actions{display:grid;grid-template-columns:1fr 1fr;margin:.6rem .2rem 0}.cards.layout-gallery .card:not(.is-expanded) .actions button{font-size:.82rem;padding:.4rem .25rem}.cards.layout-scan .card.no-image:not(.is-expanded),.cards.layout-gallery .card.no-image:not(.is-expanded){min-height:150px;grid-template-columns:1fr}@media(max-width:700px){.card,.cards.layout-scan .card:not(.is-expanded){grid-template-columns:1fr}.image,.cards.layout-scan .card:not(.is-expanded)>.image{order:-1;height:210px}.cards.layout-scan .card:not(.is-expanded) h2{font-size:1.3rem}.control-group{max-width:100%;overflow-x:auto;padding-bottom:.15rem}}
.status[hidden],.status:empty,.controls>.control-group[hidden]{display:none!important}
.card h2 a{text-decoration:none}
</style></head><body><header><div><div class="top"><a href="/">← Sources</a><h1 id="title">Article preview</h1><button id="remove" class="negative">Remove feed</button></div><div class="controls"><div class="control-group"><span class="control-label">Relevance</span><div class="view-toggle relevance-toggle" role="group" aria-label="Relevance classification"><button id="band-high" class="secondary" aria-label="High: 0 posts" aria-pressed="true" title="High — confidently recommended posts"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="M10 4v12M4 10h12"/></svg><span class="band-count">0</span></button><button id="band-maybe" class="secondary" aria-label="Maybe: 0 posts" aria-pressed="false" title="Maybe — posts where the model is not confident enough to decide"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="M6.8 7a3.4 3.4 0 1 1 4.1 3.3c-.7.2-.9.7-.9 1.7M10 15.6v.1"/></svg><span class="band-count">0</span></button><button id="band-filtered" class="negative" aria-label="Filtered: 0 posts" aria-pressed="false" title="Filtered — confidently rejected posts kept for review"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="M4 10h12"/></svg><span class="band-count">0</span></button></div></div><div class="control-group"><span class="control-label">Layout</span><div class="view-toggle layout-toggle" role="group" aria-label="Article layout"><button id="layout-reading" class="secondary" aria-label="Reading layout" title="Reading layout" aria-pressed="true"><svg viewBox="0 0 20 20" aria-hidden="true"><rect x="13" y="2.5" width="4.5" height="5.5" rx="1"/><rect x="13" y="12" width="4.5" height="5.5" rx="1"/><path d="M2.5 3.5h8M2.5 5.5h8M2.5 7.5h6M2.5 13h8M2.5 15h8M2.5 17h6"/></svg></button><button id="layout-expanded" class="secondary" aria-label="Expanded layout" title="Expanded layout" aria-pressed="false"><svg viewBox="0 0 20 20" aria-hidden="true"><rect x="2.5" y="2.5" width="15" height="7" rx="1"/><path d="M2.5 12h15M2.5 14.5h15M2.5 17h11"/></svg></button><button id="layout-scan" class="secondary" aria-label="Scan layout" title="Scan layout" aria-pressed="false"><svg viewBox="0 0 20 20" aria-hidden="true"><rect x="2.5" y="2.5" width="5.5" height="5.5" rx="1"/><rect x="2.5" y="12" width="5.5" height="5.5" rx="1"/><path d="M10.5 4h7M10.5 6.5h5M10.5 13.5h7M10.5 16h5"/></svg></button><button id="layout-gallery" class="secondary" aria-label="Gallery layout" title="Gallery layout" aria-pressed="false"><svg viewBox="0 0 20 20" aria-hidden="true"><rect x="2.5" y="2.5" width="6" height="6" rx="1"/><rect x="11.5" y="2.5" width="6" height="6" rx="1"/><rect x="2.5" y="11.5" width="6" height="6" rx="1"/><rect x="11.5" y="11.5" width="6" height="6" rx="1"/></svg></button></div></div><div class="control-group"><span class="control-label">Posts</span><div class="view-toggle" role="group" aria-label="Posts to show"><button id="show-unread" class="secondary" aria-pressed="true">Unread</button><button id="show-all" class="secondary" aria-pressed="false">All</button></div></div><button id="advanced-toggle" class="advanced-toggle secondary" type="button" aria-expanded="false" aria-controls="advanced-options" aria-label="Show advanced options" title="Show advanced options"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 7.5 5 5 5-5"/></svg></button><div id="advanced-options" class="advanced-options" hidden><div class="control-group"><span class="control-label">Read status</span><div class="view-toggle"><button id="mark-unread" class="secondary" disabled>Mark all unread</button><button id="mark-read" class="secondary" disabled>Mark all read</button></div></div><label class="auto-read"><input id="auto-read" type="checkbox" checked> Mark read while scrolling</label><div class="control-group"><span class="control-label">Display</span><div class="view-toggle" role="group" aria-label="Article details"><button id="toggle-voting" class="secondary" aria-pressed="true">Voting</button><button id="toggle-learning" class="secondary" aria-pressed="false">Learning</button></div></div></div></div><div id="status" class="status" aria-live="polite" hidden></div></div></header><main><div id="cards" class="cards layout-reading"><div class="empty">Loading articles…</div></div><button id="load-older" class="secondary load-older" hidden>Load 25 older read posts</button></main>
<script>
const pageParams=new URLSearchParams(location.search),embedded=pageParams.get('embedded')==='1',allFeeds=pageParams.get('all')==='1';document.body.classList.toggle('embedded',embedded);if(embedded)document.querySelector('.top>a').hidden=true;document.querySelector('#remove')?.remove();
const slug=decodeURIComponent(location.pathname.substring('/preview/'.length));
const cards=document.querySelector('#cards'),status=document.querySelector('#status'),title=document.querySelector('#title');
const bandHigh=document.querySelector('#band-high'),bandMaybe=document.querySelector('#band-maybe'),bandFiltered=document.querySelector('#band-filtered'),markRead=document.querySelector('#mark-read'),markUnread=document.querySelector('#mark-unread');
const showUnread=document.querySelector('#show-unread'),showAll=document.querySelector('#show-all'),postsControl=showUnread.closest('.control-group'),autoRead=document.querySelector('#auto-read'),loadOlder=document.querySelector('#load-older');
const layoutReading=document.querySelector('#layout-reading'),layoutExpanded=document.querySelector('#layout-expanded'),layoutScan=document.querySelector('#layout-scan'),layoutGallery=document.querySelector('#layout-gallery');
const toggleVoting=document.querySelector('#toggle-voting'),toggleLearning=document.querySelector('#toggle-learning');
const advancedToggle=document.querySelector('#advanced-toggle'),advancedOptions=document.querySelector('#advanced-options');
const advancedToggleLabel=document.createElement('span');advancedToggleLabel.className='advanced-toggle-label';advancedToggleLabel.textContent='More';advancedToggle.prepend(advancedToggleLabel);
let feed,feedNames=new Map(),articles=[],temporarilyVisible=new Set(),expandedArticles=new Set(),sessionRead=new Set(),displayOrder=new Map(),renderedArticleIds=[],viewMode='unread',bandMode='high',layoutMode='reading',showVoting=true,showLearning=false,readLimit=25,feedbackRescoreController=null,feedbackRescoreGeneration=0,bandSwitchInFlight=false;
let readObserver,lastReadObserver,autoFlushTimer;const readTimers=new Map(),autoQueue=new Set();
function setAdvancedControls(expanded){advancedOptions.hidden=!expanded;advancedToggleLabel.textContent=expanded?'Less':'More';advancedToggle.setAttribute('aria-expanded',String(expanded));advancedToggle.setAttribute('aria-label',expanded?'Hide advanced options':'Show advanced options');advancedToggle.title=expanded?'Hide advanced options':'Show advanced options'}
async function start(){autoRead.checked=localStorage.getItem('personalrss.autoRead')!=='false';setBand(embedded?localStorage.getItem('personalrss.relevanceBand')||'high':'high',true,false);setLayout(localStorage.getItem('personalrss.articleLayout')||'reading',false);setDisplayOptions(localStorage.getItem('personalrss.showVoting')!=='false',localStorage.getItem('personalrss.showLearning')==='true',false);postsControl.hidden=allFeeds;await refreshFeedState();if(!feed){cards.innerHTML='<div class="empty">Feed not found.</div>';return}title.textContent=feed.name;document.title=`${feed.name} — PersonalRSS`;await load(true)}
async function refreshFeedState(){const feeds=await fetch('/api/feeds').then(r=>r.json());feedNames=new Map(feeds.map(item=>[item.id,item.name]));if(allFeeds){const high=feeds.reduce((sum,item)=>sum+(item.unreadCount??0),0),maybe=feeds.reduce((sum,item)=>sum+(item.maybeUnreadCount??0),0),total=feeds.reduce((sum,item)=>sum+(item.totalUnreadCount??0),0);feed={name:'All feeds',unreadCount:high,maybeUnreadCount:maybe,totalUnreadCount:total}}else feed=feeds.find(f=>f.slug===slug);updateVisibleStateActions()}
async function load(resetOrder=false,emptyOnly=false){
// All feeds is a reading-session snapshot. Background rescoring must not replace
// its cards with an unread-only response, which would drop session-read posts.
if(allFeeds&&!resetOrder){await refreshFeedState();return}
const url=allFeeds?'/api/articles/unread':`/api/articles?feedId=${encodeURIComponent(feed.id)}&minScore=0&limit=500`;
const response=await fetch(url);
if(!response.ok)throw new Error('Could not load posts.');
const nextArticles=await response.json();
if(emptyOnly&&(renderedArticleIds.length||bandSwitchInFlight))return;
articles=nextArticles;prepareDisplayOrder(resetOrder);render()}
async function refreshEmptyReader(){
  if(!feed||renderedArticleIds.length||bandSwitchInFlight)return;
  await refreshFeedState();
  if(feed&&!renderedArticleIds.length&&!bandSwitchInFlight)await load(true,true);
}
function visibleStateTargets(unread){const ids=new Set(renderedArticleIds);return articles.filter(article=>ids.has(article.id)&&isUnread(article)===unread)}
function updateVisibleStateActions(){const unread=visibleStateTargets(true).length,read=visibleStateTargets(false).length;markUnread.textContent=read>0?`Mark all unread (${read})`:'Mark all unread';markRead.textContent=unread>0?`Mark all read (${unread})`:'Mark all read';markUnread.disabled=!feed||read===0;markRead.disabled=!feed||unread===0}
function isUnread(article){return article.isUnread===true}
function notifyParent(type='personalrss-feed-changed'){if(embedded&&parent!==window)parent.postMessage({type},location.origin)}
function adjustFeedUnread(article,change,announce=true){if(!feed||!change)return;feed.totalUnreadCount=Math.max(0,(feed.totalUnreadCount??feed.unreadCount??0)+change);if(articleBand(article)==='high')feed.unreadCount=Math.max(0,(feed.unreadCount??0)+change);if(articleBand(article)==='maybe')feed.maybeUnreadCount=Math.max(0,(feed.maybeUnreadCount??0)+change);if(announce)notifyParent()}
function compareArticles(a,b){const unreadOrder=Number(isUnread(b))-Number(isUnread(a));if(unreadOrder)return unreadOrder;const relevanceOrder=Number(b.score)-Number(a.score);if(relevanceOrder)return relevanceOrder;return new Date(b.publishedAt)-new Date(a.publishedAt)}
function prepareDisplayOrder(reset){if(reset)displayOrder.clear();const ordered=[...articles].sort(compareArticles);let next=displayOrder.size;for(const article of ordered)if(!displayOrder.has(article.id))displayOrder.set(article.id,next++)}
function displaySort(a,b){return (displayOrder.get(a.id)??Number.MAX_SAFE_INTEGER)-(displayOrder.get(b.id)??Number.MAX_SAFE_INTEGER)}
function articleBand(article){return ['high','maybe','filtered'].includes(article.relevanceBand)?article.relevanceBand:'maybe'}
function predictedBand(article){const score=Number(article.automaticScore)||0,confidence=Number(article.automaticConfidence)||0;if(confidence>=.5&&score>=.65)return'high';if(confidence>=.5&&score<=.35)return'filtered';return'maybe'}
function feedbackLabel(value){return value===2?'Always this topic':value===1?'Interested':value===-1?'Not interested':value===-2?'Never this topic':'None'}
function matchingArticles(){return articles.filter(article=>articleBand(article)===bandMode||temporarilyVisible.has(article.id)).sort(displaySort)}
function visibleArticles(){const matching=matchingArticles();if(viewMode==='unread')return matching.filter(article=>isUnread(article)||sessionRead.has(article.id));const always=matching.filter(article=>isUnread(article)||sessionRead.has(article.id)),older=matching.filter(article=>!isUnread(article)&&!sessionRead.has(article.id)).slice(0,readLimit),ids=new Set(always.map(article=>article.id));return [...always,...older.filter(article=>!ids.has(article.id))].sort(displaySort)}
function setLayout(mode,persist=true){layoutMode=['reading','expanded','scan','gallery'].includes(mode)?mode:'reading';if(persist)temporarilyVisible.clear();cards.classList.remove('layout-reading','layout-expanded','layout-scan','layout-gallery');cards.classList.add(`layout-${layoutMode}`);layoutReading.setAttribute('aria-pressed',String(layoutMode==='reading'));layoutExpanded.setAttribute('aria-pressed',String(layoutMode==='expanded'));layoutScan.setAttribute('aria-pressed',String(layoutMode==='scan'));layoutGallery.setAttribute('aria-pressed',String(layoutMode==='gallery'));if(persist){localStorage.setItem('personalrss.articleLayout',layoutMode);render()}}
 async function setBand(mode,persist=true,rerender=true){const nextBand=['high','maybe','filtered'].includes(mode)?mode:'high',changed=bandMode!==nextBand;bandMode=nextBand;bandHigh.setAttribute('aria-pressed',String(bandMode==='high'));bandMaybe.setAttribute('aria-pressed',String(bandMode==='maybe'));bandFiltered.setAttribute('aria-pressed',String(bandMode==='filtered'));if(changed&&viewMode==='unread')sessionRead.clear();temporarilyVisible.clear();readLimit=25;if(persist)localStorage.setItem('personalrss.relevanceBand',bandMode);if(!rerender)return;if(!changed){render();return}if(bandSwitchInFlight)return;bandSwitchInFlight=true;bandHigh.disabled=bandMaybe.disabled=bandFiltered.disabled=true;setStatus('Refreshing posts for this relevance view…',true);try{await load(true);window.scrollTo(0,0)}catch{render();setStatus('Could not refresh posts for this relevance view.',true)}finally{bandHigh.disabled=bandMaybe.disabled=bandFiltered.disabled=false;bandSwitchInFlight=false}}
function setDisplayOptions(voting,learning,persist=true){showVoting=voting;showLearning=learning;if(persist)temporarilyVisible.clear();cards.classList.toggle('hide-voting',!showVoting);cards.classList.toggle('show-learning',showLearning);toggleVoting.setAttribute('aria-pressed',String(showVoting));toggleLearning.setAttribute('aria-pressed',String(showLearning));for(const actions of cards.querySelectorAll('.actions'))actions.hidden=!showVoting;if(persist){localStorage.setItem('personalrss.showVoting',String(showVoting));localStorage.setItem('personalrss.showLearning',String(showLearning));render()}}
function updateViewActions(){showUnread.setAttribute('aria-pressed',String(viewMode==='unread'));showAll.setAttribute('aria-pressed',String(viewMode==='all'));const counts={high:0,maybe:0,filtered:0},unreadCounts={high:0,maybe:0,filtered:0};for(const article of articles){const band=articleBand(article);counts[band]++;if(isUnread(article))unreadCounts[band]++}const shownCounts=viewMode==='unread'?unreadCounts:counts;for(const [button,label,band] of [[bandHigh,'High','high'],[bandMaybe,'Maybe','maybe'],[bandFiltered,'Filtered','filtered']]){button.querySelector('.band-count').textContent=shownCounts[band];button.setAttribute('aria-label',`${label}: ${shownCounts[band]} ${viewMode==='unread'?'unread ':''}${shownCounts[band]===1?'post':'posts'}`)}bandHigh.title=`High — ${counts.high} confidently recommended; ${unreadCounts.high} unread.`;bandMaybe.title=`Maybe — ${counts.maybe} awaiting a confident decision; ${unreadCounts.maybe} unread.`;bandFiltered.title=`Filtered — ${counts.filtered} rejected posts stored; ${unreadCounts.filtered} unread.`;const olderCount=matchingArticles().filter(article=>!isUnread(article)&&!sessionRead.has(article.id)).length;loadOlder.hidden=viewMode!=='all'||olderCount<=readLimit;updateVisibleStateActions()}
function setStatus(message,important=false){status.textContent=message;status.dataset.important=String(important);status.hidden=!message||(!important&&!showLearning)}
function updateStatus(){const unread=feed?.totalUnreadCount??feed?.unreadCount??0,mode=viewMode==='unread'?'unread posts':`all posts; ${readLimit} older at a time`,label=bandMode[0].toUpperCase()+bandMode.slice(1),scope=allFeeds?'across all feeds':'across all classifications';setStatus(`Showing ${renderedArticleIds.length} posts in the ${label} view (${mode}). ${unread} unread ${scope}.`)}
function evidenceSummary(article){const positive=Number(article.positiveEvidence)||0,negative=Number(article.negativeEvidence)||0,total=positive+negative,count=Number(article.matchingFeedbackCount)||0,agreement=total>0?Math.abs(positive-negative)/total:0;return total>0?`evidence +${positive.toFixed(1)} / −${negative.toFixed(1)} · ${Math.round(agreement*100)}% directional agreement · ${count} contributing rated ${count===1?'story':'stories'}`:`no directional evidence · ${count} contributing rated ${count===1?'story':'stories'}`}
function learningSummary(article){const confidence=Number(article.automaticConfidence)||0,confidenceLabel=confidence>=.75?'High':confidence>=.5?'Medium':'Low',manual=article.activeFeedback!==null&&article.activeFeedback!==undefined,prediction=predictedBand(article),prefix=manual?`· Your choice: ${feedbackLabel(article.activeFeedback)} · prediction ${prediction}`:`· Predicted ${prediction}`;return`${prefix} · automatic relevance ${Number(article.automaticScore).toFixed(2)} · confidence ${confidenceLabel} ${confidence.toFixed(2)} · ${evidenceSummary(article)}`}
function render(){disconnectReadObserver();cards.replaceChildren();const visible=visibleArticles(),label=bandMode[0].toUpperCase()+bandMode.slice(1);renderedArticleIds=visible.map(article=>article.id);if(!articles.length)cards.innerHTML='<div class="empty">No articles stored yet. Return to Sources to refresh feeds.</div>';else if(!visible.length)cards.innerHTML=`<div class="empty">${viewMode==='unread'?`No unread ${label} posts.`:`No posts are currently classified as ${label}.`}</div>`;else for(const article of visible){const card=articleCard(article);card.querySelector('.score-meta').textContent=learningSummary(article);if(allFeeds){const meta=card.querySelector('.meta-details');meta.textContent=`${feedNames.get(article.feedSourceId)??'Unknown feed'} · ${meta.textContent}`}cards.append(card)}updateViewActions();updateStatus();setupReadObserver()}
function rankingText(article){
    const vote=article.activeFeedback==null?null:'Your vote: '+feedbackLabel(article.activeFeedback)+'.';
    const automatic='Automatic prediction: '+predictedBand(article)+'. '+(article.automaticScoreReason||'No scoring explanation was recorded.');
    return [vote,automatic,article.confidenceReason].filter(Boolean).join(' ');
}
function rankingExplanation(article){
    const details=document.createElement('details'),label=document.createElement('summary'),explanation=document.createElement('p');
    details.className='ranking-explanation';
    details.open=showLearning;
    label.textContent='Why this ranking?';
    explanation.textContent=rankingText(article);
    details.append(label,explanation);
    return details;
}
function articleCard(article){const parsed=articleContent(article.summary,article.link),unread=isUnread(article),alwaysExpanded=layoutMode==='expanded';const card=document.createElement('article');card.className=`card ${unread?'is-unread':'is-read'}${parsed.image?'':' no-image'}${alwaysExpanded?' is-expanded':''}`;card.id=`article-${article.id.replaceAll('-','')}`;card.dataset.articleId=article.id;const body=document.createElement('div');body.className='article-body';const meta=document.createElement('div');meta.className='meta';const readState=document.createElement('button');readState.type='button';readState.className='read-state';readState.onclick=()=>setArticleReadState(article,!isUnread(article),card,readState);const metaDetails=document.createElement('span');metaDetails.className='meta-details';metaDetails.textContent=new Date(article.publishedAt).toLocaleString();const scoreMeta=document.createElement('span');scoreMeta.className='score-meta';const confidence=Number(article.automaticConfidence)||0,confidenceLabel=confidence>=.75?'High':confidence>=.5?'Medium':'Low';scoreMeta.textContent=`· ${articleBand(article)} · relevance ${Number(article.score).toFixed(2)} · confidence ${confidenceLabel} ${confidence.toFixed(2)} · ${evidenceSummary(article)}`;meta.append(readState,metaDetails,scoreMeta);const heading=document.createElement('h2');const link=document.createElement('a');link.href=article.link;link.target='_blank';link.rel='noopener noreferrer';link.textContent=article.title;heading.append(link);const summary=document.createElement('p');summary.className='summary';summary.textContent=parsed.text||'No summary supplied by this feed.';const reading=document.createElement('div');reading.className='reading';reading.append(summary);let content,toggles;if(parsed.content){content=document.createElement('div');content.className='full-content';content.id=`content-${article.id.replaceAll('-','')}`;content.append(parsed.content);const topToggle=document.createElement('button'),bottomToggle=document.createElement('button');topToggle.type=bottomToggle.type='button';topToggle.className='content-toggle content-toggle-top';bottomToggle.className='content-toggle content-toggle-bottom';toggles=[topToggle,bottomToggle];for(const toggle of toggles){toggle.setAttribute('aria-controls',content.id);toggle.onclick=()=>setArticleExpanded(card,article,summary,content,toggles,!expandedArticles.has(article.id))}reading.append(topToggle,content,bottomToggle)}const reason=rankingExplanation(article);const actions=document.createElement('div');actions.className='actions';actions.hidden=!showVoting;actions.append(voteButton(article,'VeryInterested','Always this topic','secondary',2),voteButton(article,'Interested','Interested','secondary',1),voteButton(article,'NotInterested','Not interested','negative',-1),voteButton(article,'NeverThisTopic','Never this topic','negative',-2));body.append(meta,heading,reading,reason,actions);card.append(body);if(parsed.image){const image=document.createElement('img');image.className='image';image.src=parsed.image;image.alt='';image.loading='lazy';image.referrerPolicy='no-referrer';card.append(image)}const sentinel=document.createElement('span');sentinel.className='read-sentinel';sentinel.dataset.articleId=article.id;sentinel.setAttribute('aria-hidden','true');card.append(sentinel);updateCardReadAppearance(card,article);if(content&&toggles)setArticleExpanded(card,article,summary,content,toggles,alwaysExpanded||expandedArticles.has(article.id),!alwaysExpanded);return card}
function updateCardReadAppearance(card,article){const unread=isUnread(article),button=card.querySelector('.read-state');card.classList.toggle('is-unread',unread);card.classList.toggle('is-read',!unread);button.textContent=unread?'Unread':'Read';button.setAttribute('aria-pressed',String(unread));button.title=unread?'Click to mark this post read.':'Click to mark this post unread and protect it from automatic reading.'}
async function setArticleReadState(article,unread,card,button){button.disabled=true;const response=await fetch(`/api/articles/${article.id}/read-state`,{method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify({isUnread:unread,automatic:false})});if(!response.ok){button.disabled=false;setStatus('Could not update this post’s read state.',true);return}const wasUnread=isUnread(article);if(unread&&!wasUnread)adjustFeedUnread(article,1);else if(!unread&&wasUnread)adjustFeedUnread(article,-1);article.isUnread=unread;article.isUnreadPinned=unread;article.readAt=unread?null:new Date().toISOString();if(unread)sessionRead.delete(article.id);else sessionRead.add(article.id);updateCardReadAppearance(card,article);button.disabled=false;updateViewActions();updateStatus()}
function setArticleExpanded(card,article,summary,content,toggles,expanded,trackState=true){summary.hidden=expanded;content.hidden=!expanded;const[topToggle,bottomToggle]=toggles;topToggle.hidden=!trackState||!expanded;bottomToggle.hidden=!trackState;topToggle.textContent='Show summary';bottomToggle.textContent=expanded?'Show summary':'Show full feed content';for(const toggle of toggles)toggle.setAttribute('aria-expanded',String(expanded));card.classList.toggle('is-expanded',expanded);if(!trackState)return;if(expanded)expandedArticles.add(article.id);else expandedArticles.delete(article.id)}
function syncVoteButtons(article,actions){for(const choice of actions.querySelectorAll('button[data-feedback-value]')){const active=article.activeFeedback===Number(choice.dataset.feedbackValue);choice.setAttribute('aria-pressed',String(active));choice.removeAttribute('aria-disabled');if(choice.dataset.feedbackKind==='VeryInterested')choice.title=active?'Add another exact always-included topic, or leave the prompt blank to undo this article vote.':'Name an exact topic or phrase to always include.';else if(choice.dataset.feedbackKind==='NeverThisTopic')choice.title=active?'Undo this article vote. Its avoided-topic rule remains until you remove it under Manage.':'Name an explicit topic or phrase to filter automatically.';else choice.title=active?'Click again to undo this choice.':''}actions.setAttribute('aria-busy',String(article.feedbackSaving===true));const card=actions.closest('.card'),scoreMeta=card?.querySelector('.score-meta'),explanation=card?.querySelector('.ranking-explanation p');if(scoreMeta)scoreMeta.textContent=learningSummary(article);if(explanation)explanation.textContent=rankingText(article)}
function feedbackKindName(value){return value===2?'VeryInterested':value===1?'Interested':value===-1?'NotInterested':value===-2?'NeverThisTopic':null}
async function restartFeedbackRescore(){const generation=++feedbackRescoreGeneration;feedbackRescoreController?.abort();const controller=new AbortController();feedbackRescoreController=controller;let response;try{response=await fetch('/api/articles/rescore',{method:'POST',signal:controller.signal})}catch{}finally{if(feedbackRescoreController===controller)feedbackRescoreController=null}if(generation!==feedbackRescoreGeneration)return{ok:false,superseded:true};return{ok:response?.ok===true,superseded:false}}
async function persistFeedbackChanges(article,actions){if(article.feedbackSaving)return;article.feedbackSaving=true;syncVoteButtons(article,actions);let savedAny=false,wasUnread=isUnread(article);while(article.feedbackPersisted!==article.feedbackDesired||article.forceFeedbackSave===true){const target=article.feedbackDesired,requestKind=feedbackKindName(target===null?article.feedbackPersisted:target),topicPhrase=target===2?article.pendingPreferredTopicPhrase:target===-2?article.pendingTopicPhrase:null;setStatus('Saving feedback; predictions will update in the background…');let response;try{response=await fetch(`/api/articles/${article.id}/feedback`,{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({kind:requestKind,deferRescore:true,topicPhrase,displayedPrediction:{score:article.automaticScore,confidence:article.automaticConfidence,reason:article.automaticScoreReason,confidenceReason:article.confidenceReason}})})}catch{response=null}if(!response?.ok){article.feedbackDesired=article.feedbackPersisted;article.activeFeedback=article.feedbackPersisted;article.forceFeedbackSave=false;article.feedbackSaving=false;syncVoteButtons(article,actions);if(savedAny){temporarilyVisible.add(article.id);notifyParent();restartFeedbackRescore()}setStatus(response?await feedbackError(response):'Could not save the latest feedback choice; the last saved choice was restored.',true);return}const saved=await response.json();article.feedbackPersisted=saved.activeFeedback??null;article.forceFeedbackSave=false;if(target===2)article.pendingPreferredTopicPhrase=null;if(target===-2)article.pendingTopicPhrase=null;savedAny=true;temporarilyVisible.add(article.id);if(wasUnread){wasUnread=false;article.isUnread=false;article.isUnreadPinned=false;article.readAt=new Date().toISOString();sessionRead.add(article.id);adjustFeedUnread(article,-1,false);updateCardReadAppearance(actions.closest('.card'),article)}article.activeFeedback=article.feedbackDesired;syncVoteButtons(article,actions)}article.feedbackSaving=false;article.activeFeedback=article.feedbackPersisted;syncVoteButtons(article,actions);if(!savedAny)return;notifyParent();setStatus(`Feedback ${article.feedbackPersisted===null?'removed':'saved'} for “${article.title}”; updating predictions in the background…`);const rescore=await restartFeedbackRescore();if(rescore.superseded)return;if(!rescore.ok){updateViewActions();setStatus('Feedback was saved, but predictions could not be updated. Refresh to try again.',true);return}try{await load(false)}catch{setStatus('Feedback and predictions were saved, but the list could not refresh.',true);return}notifyParent();setStatus(`Feedback ${article.feedbackPersisted===null?'removed':'saved'} for “${article.title}”; stored predictions were recalculated.`)}
async function feedbackError(response){try{const body=await response.json();return body.error??Object.values(body.errors??{}).flat()[0]??'Could not save the latest feedback choice; the last saved choice was restored.'}catch{return'Could not save the latest feedback choice; the last saved choice was restored.'}}
function voteButton(article,kind,label,className,kindValue){const button=document.createElement('button');button.className=className;button.textContent=label;button.dataset.feedbackKind=kind;button.dataset.feedbackValue=String(kindValue);button.setAttribute('aria-pressed',String(article.activeFeedback===kindValue));button.title=kind==='VeryInterested'?'Name an exact topic or phrase to always include.':kind==='NeverThisTopic'?'Name an explicit topic or phrase to filter automatically.':article.activeFeedback===kindValue?'Click again to undo this choice.':'';button.onclick=()=>{const actions=button.parentElement;if(!Object.hasOwn(article,'feedbackPersisted'))article.feedbackPersisted=article.activeFeedback??null;if(!Object.hasOwn(article,'feedbackDesired'))article.feedbackDesired=article.feedbackPersisted;const deselecting=article.feedbackDesired===kindValue;if(kind==='VeryInterested'){const entered=prompt(deselecting?'Name another exact topic or phrase to always include.\n\nLeave it blank to undo this article vote. The topic rules you already created remain under Manage.':'Name the exact topic or phrase to always include.\n\nThis creates a rule you can edit or remove under Manage.','');if(entered===null)return;const phrase=entered.replace(/\s+/g,' ').trim();if(deselecting&&!phrase){article.feedbackDesired=null}else{if(phrase.length<2||phrase.length>120){setStatus('Enter a topic or phrase from 2 to 120 characters.',true);return}article.pendingPreferredTopicPhrase=phrase;article.feedbackDesired=kindValue;article.forceFeedbackSave=true}}else{if(kind==='NeverThisTopic'&&!deselecting){const entered=prompt('Name the exact topic or phrase to filter automatically.\n\nThis creates a rule you can edit or remove under Manage.','');if(entered===null)return;const phrase=entered.replace(/\s+/g,' ').trim();if(phrase.length<2||phrase.length>120){setStatus('Enter a topic or phrase from 2 to 120 characters.',true);return}article.pendingTopicPhrase=phrase}article.feedbackDesired=deselecting?null:kindValue}article.activeFeedback=article.feedbackDesired;syncVoteButtons(article,actions);persistFeedbackChanges(article,actions)};return button}
function articleContent(value,base){if(!value?.trim())return{text:'',image:null,content:null};const documentValue=new DOMParser().parseFromString(value,'text/html'),allowedTags=new Set(['A','B','BLOCKQUOTE','BR','CODE','DIV','EM','FIGCAPTION','FIGURE','H1','H2','H3','H4','H5','H6','HR','I','IMG','LI','OL','P','PRE','SPAN','STRONG','SUB','SUP','TABLE','TBODY','TD','TH','THEAD','TR','UL']);documentValue.querySelectorAll('script,style,iframe,object,embed,form,input,button,textarea,select,svg,math').forEach(node=>node.remove());for(const node of [...documentValue.body.querySelectorAll('*')].reverse()){if(!allowedTags.has(node.tagName)){node.replaceWith(...node.childNodes);continue}const href=node.getAttribute('href'),src=node.getAttribute('src'),alt=node.getAttribute('alt');for(const attribute of [...node.attributes])node.removeAttribute(attribute.name);if(node.tagName==='A'){const safeHref=safeUrl(href,base,true);if(safeHref){node.href=safeHref;node.target='_blank';node.rel='noopener noreferrer'}}if(node.tagName==='IMG'){const safeSrc=safeUrl(src,base,false);if(safeSrc){node.src=safeSrc;node.alt=alt??'';node.loading='lazy';node.referrerPolicy='no-referrer'}else node.remove()}}const imageNode=documentValue.querySelector('img[src]'),image=imageNode?.src??null,text=(documentValue.body.textContent??'').replace(/\s+/g,' ').trim(),content=document.createDocumentFragment();content.append(...documentValue.body.childNodes);return{text,image,content}}
function safeUrl(value,base,allowMail){if(!value)return null;try{const candidate=new URL(value,base);return candidate.protocol==='http:'||candidate.protocol==='https:'||(allowMail&&candidate.protocol==='mailto:')?candidate.href:null}catch{return null}}
function disconnectReadObserver(){readObserver?.disconnect();lastReadObserver?.disconnect();readObserver=null;lastReadObserver=null;for(const timer of readTimers.values())clearTimeout(timer);readTimers.clear();autoQueue.clear();if(autoFlushTimer)clearTimeout(autoFlushTimer);autoFlushTimer=null}
function handleReadIntersections(entries){for(const entry of entries){const id=entry.target.dataset.articleId,article=articles.find(item=>item.id===id);if(!article||!isUnread(article)||article.isUnreadPinned)continue;if(entry.isIntersecting){if(!readTimers.has(id))readTimers.set(id,setTimeout(()=>{readTimers.delete(id);queueAutomaticRead(id)},1000))}else if(readTimers.has(id)){clearTimeout(readTimers.get(id));readTimers.delete(id)}}}
function handleFinalReadIntersections(entries){for(const entry of entries){if(!entry.isIntersecting)continue;queueAutomaticRead(entry.target.dataset.articleId,true)}}
function setupReadObserver(){disconnectReadObserver();if(!autoRead.checked)return;const sentinels=[...cards.querySelectorAll('.read-sentinel')].filter(sentinel=>{const article=articles.find(item=>item.id===sentinel.dataset.articleId);return article&&isUnread(article)&&!article.isUnreadPinned});if(!sentinels.length)return;readObserver=new IntersectionObserver(handleReadIntersections,{rootMargin:'0px 0px -20% 0px',threshold:0});for(const sentinel of sentinels.slice(0,-1))readObserver.observe(sentinel);lastReadObserver=new IntersectionObserver(handleFinalReadIntersections,{threshold:0});lastReadObserver.observe(sentinels.at(-1))}
function queueAutomaticRead(id,flushNow=false){const article=articles.find(item=>item.id===id);if(!autoRead.checked||!article||!isUnread(article)||article.isUnreadPinned)return;autoQueue.add(id);if(flushNow){if(autoFlushTimer)clearTimeout(autoFlushTimer);autoFlushTimer=null;flushAutomaticReads();return}if(!autoFlushTimer)autoFlushTimer=setTimeout(flushAutomaticReads,250)}
async function flushAutomaticReads(){autoFlushTimer=null;const ids=[...autoQueue].filter(id=>{const article=articles.find(item=>item.id===id);return article&&isUnread(article)&&!article.isUnreadPinned});autoQueue.clear();if(!ids.length)return;const response=await fetch('/api/articles/read',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({articleIds:ids,automatic:true}),keepalive:true});if(!response.ok){setStatus('Could not save automatic read progress.',true);return}for(const id of ids){const article=articles.find(item=>item.id===id);if(!article)continue;adjustFeedUnread(article,-1);article.isUnread=false;article.readAt=new Date().toISOString();sessionRead.add(id);const card=document.getElementById(`article-${id.replaceAll('-','')}`);if(card)updateCardReadAppearance(card,article)}updateViewActions();updateStatus()}
bandHigh.onclick=()=>setBand('high');bandMaybe.onclick=()=>setBand('maybe');bandFiltered.onclick=()=>setBand('filtered');
showUnread.onclick=()=>{temporarilyVisible.clear();viewMode='unread';render()};showAll.onclick=()=>{temporarilyVisible.clear();viewMode='all';readLimit=25;render()};
layoutReading.onclick=()=>setLayout('reading');layoutExpanded.onclick=()=>setLayout('expanded');layoutScan.onclick=()=>setLayout('scan');layoutGallery.onclick=()=>setLayout('gallery');
advancedToggle.onclick=()=>setAdvancedControls(advancedToggle.getAttribute('aria-expanded')!=='true');
toggleVoting.onclick=()=>setDisplayOptions(!showVoting,showLearning);toggleLearning.onclick=()=>setDisplayOptions(showVoting,!showLearning);
autoRead.onchange=()=>{localStorage.setItem('personalrss.autoRead',String(autoRead.checked));setupReadObserver()};
loadOlder.onclick=()=>{readLimit+=25;render()};
async function setVisibleReadState(unread){const targets=visibleStateTargets(!unread),ids=targets.map(article=>article.id);if(!ids.length){updateVisibleStateActions();return}markUnread.disabled=markRead.disabled=true;setStatus(`Marking ${ids.length} visible ${ids.length===1?'post':'posts'} ${unread?'unread':'read'}…`);const response=await fetch('/api/articles/read-state',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({articleIds:ids,isUnread:unread,automatic:false})});if(!response.ok){setStatus(`Could not mark the visible posts ${unread?'unread':'read'}.`,true);updateVisibleStateActions();return}for(const article of targets){if(unread)adjustFeedUnread(article,1,false);else adjustFeedUnread(article,-1,false);article.isUnread=unread;article.isUnreadPinned=unread;article.readAt=unread?null:new Date().toISOString();if(unread)sessionRead.delete(article.id);else sessionRead.add(article.id);const card=document.getElementById(`article-${article.id.replaceAll('-','')}`);if(card)updateCardReadAppearance(card,article)}updateViewActions();notifyParent();setStatus(`Marked ${ids.length} visible ${ids.length===1?'post':'posts'} ${unread?'unread':'read'}. Other relevance views were not changed.`)}
markUnread.onclick=()=>setVisibleReadState(true);
markRead.onclick=()=>setVisibleReadState(false);
const readerReady=start().then(()=>{if(location.hash)document.querySelector(location.hash)?.scrollIntoView()}).catch(error=>{setStatus('Could not load this preview.',true);console.error(error)});
if(embedded)addEventListener('message',event=>{
  if(event.source!==parent||event.origin!==location.origin||event.data?.type!=='personalrss-feeds-refreshed')return;
  readerReady.then(refreshEmptyReader).catch(error=>console.error(error));
});
</script></body></html>
""".Replace("</head>", Theme.Style + "</head>");
}
