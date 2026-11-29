using PersonalRSS.Application;
using PersonalRSS.Core;

namespace PersonalRSS.Tests;

public sealed class FeedImportServiceTests
{
    [Fact]
    public async Task Reimport_skips_existing_and_duplicate_urls()
    {
        var repository = new FakeRepository([new FeedSource { Name = "Existing", Slug = "news", Url = "https://example.test/feed/" }]);
        var parser = new StubParser([
            new("Existing copy", "https://example.test/feed", null),
            new("News", "https://new.test/rss", "Technology"),
            new("News duplicate", "https://new.test/rss", null),
            new("Broken", "not-a-url", null)
        ]);

        var result = await new FeedImportService(repository, parser).ImportAsync(Stream.Null);

        Assert.Equal(1, result.Added);
        Assert.Equal(2, result.Skipped);
        Assert.Equal(1, result.Invalid);
        Assert.Equal("news-2", repository.Feeds.Single(feed => feed.Url == "https://new.test/rss").Slug);
    }

    private sealed class StubParser(IReadOnlyList<SubscriptionCandidate> subscriptions) : ISubscriptionListParser
    {
        public Task<IReadOnlyList<SubscriptionCandidate>> ParseAsync(Stream content, CancellationToken cancellationToken = default) => Task.FromResult(subscriptions);
    }

    private sealed class FakeRepository(IEnumerable<FeedSource> feeds) : IFeedRepository
    {
        public List<FeedSource> Feeds { get; } = [.. feeds];
        public Task<IReadOnlyList<FeedQualitySummary>> GetFeedQualityAsync(DateTimeOffset? receivedSince, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FeedSource>> GetFeedsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FeedSource>>(Feeds);
        public Task AddFeedsAsync(IEnumerable<FeedSource> additions, CancellationToken cancellationToken = default) { Feeds.AddRange(additions); return Task.CompletedTask; }
        public Task AddFeedAsync(FeedSource feed, CancellationToken cancellationToken = default) { Feeds.Add(feed); return Task.CompletedTask; }
        public Task<FeedSource?> GetFeedAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Feeds.SingleOrDefault(feed => feed.Id == id));
        public Task<FeedSource?> GetFeedBySlugAsync(string slug, CancellationToken cancellationToken = default) => Task.FromResult(Feeds.SingleOrDefault(feed => feed.Slug == slug));
        public Task SaveFeedAsync(FeedSource feed, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> DeleteFeedAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Feeds.RemoveAll(feed => feed.Id == id) > 0);
        public Task UpdateFeedRefreshStateAsync(Guid id, DateTimeOffset? refreshedAt, string? error, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MarkFeedViewedAsync(Guid id, DateTimeOffset viewedAt, CancellationToken cancellationToken = default) => Task.FromResult(Feeds.Any(feed => feed.Id == id));
        public Task<bool> MarkFeedUnreadAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Feeds.Any(feed => feed.Id == id));
        public Task<IReadOnlyDictionary<Guid, int>> GetUnreadCountsAsync(double minimumScore = 0, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());
        public Task<IReadOnlyDictionary<Guid, int>> GetUnreadCountsByBandAsync(RelevanceBand band, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());
        public Task<int> UpsertArticlesAsync(IEnumerable<Article> articles, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<Article?> GetArticleAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<Article?>(null);
        public Task<IReadOnlyList<Article>> GetArticlesAsync(Guid? feedId, double minimumScore, int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Article>>([]);
        public Task<IReadOnlyList<Article>> GetUnreadArticlesByBandsAsync(IReadOnlyCollection<RelevanceBand> bands, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Article>>([]);
        public Task<bool> SetArticleReadStateAsync(Guid articleId, bool isUnread, bool automatic, DateTimeOffset changedAt, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<int> SetArticlesReadStateAsync(IReadOnlyCollection<Guid> articleIds, bool isUnread, bool automatic, DateTimeOffset changedAt, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<int> MarkArticlesReadAsync(IReadOnlyCollection<Guid> articleIds, bool automatic, DateTimeOffset readAt, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<IReadOnlyList<FeedbackExample>> GetFeedbackExamplesAsync(Guid? excludingArticleId = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FeedbackExample>>([]);
        public Task<IReadOnlyList<StoredArticleForScoring>> GetArticlesForRescoringAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StoredArticleForScoring>>([]);
        public Task<int> UpdateAutomaticScoresAsync(IReadOnlyCollection<AutomaticScoreUpdate> updates, CancellationToken cancellationToken = default) => Task.FromResult(updates.Count);
        public Task<PredictionCorrection?> SetFeedbackAsync(Guid articleId, FeedbackKind kind, CancellationToken cancellationToken = default,
            ReaderPrediction? displayedPrediction = null, string? topicPhrase = null) => Task.FromResult<PredictionCorrection?>(null);
        public IAsyncEnumerable<PredictionCorrection> GetCorrectionsAsync(int? limit = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> AnnotateCorrectionAsync(Guid id, string? category, string? note, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearFeedbackAsync(Guid articleId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<AvoidedTopicRule>> GetAvoidedTopicRulesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AvoidedTopicRule>>([]);
        public Task<AvoidedTopicRule> AddAvoidedTopicRuleAsync(string phrase, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AvoidedTopicRule?> UpdateAvoidedTopicRuleAsync(Guid id, string phrase, CancellationToken cancellationToken = default) => Task.FromResult<AvoidedTopicRule?>(null);
        public Task<bool> DeleteAvoidedTopicRuleAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<PreferredTopicRule>> GetPreferredTopicRulesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PreferredTopicRule>>([]);
        public Task<PreferredTopicRule> AddPreferredTopicRuleAsync(string phrase, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PreferredTopicRule?> UpdatePreferredTopicRuleAsync(Guid id, string phrase, CancellationToken cancellationToken = default) => Task.FromResult<PreferredTopicRule?>(null);
        public Task<bool> DeletePreferredTopicRuleAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<LocalAiSettings> GetLocalAiSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new LocalAiSettings());
        public Task<LocalAiSettings> SaveLocalAiSettingsAsync(bool enabled, string endpoint, string model, CancellationToken cancellationToken = default) => Task.FromResult(new LocalAiSettings { Enabled = enabled, Endpoint = endpoint, Model = model });
        public Task<IReadOnlyList<LocalAiReviewCandidate>> GetLocalAiReviewCandidatesAsync(int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalAiReviewCandidate>>([]);
        public Task ApplyLocalAiAssessmentAsync(LocalAiAssessment assessment, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> InitializeAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
