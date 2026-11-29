using PersonalRSS.Core;

namespace PersonalRSS.Application;

public interface IFeedRepository
{
    Task<IReadOnlyList<FeedQualitySummary>> GetFeedQualityAsync(DateTimeOffset? receivedSince, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FeedSource>> GetFeedsAsync(CancellationToken cancellationToken = default);
    Task<FeedSource?> GetFeedAsync(Guid id, CancellationToken cancellationToken = default);
    Task<FeedSource?> GetFeedBySlugAsync(string slug, CancellationToken cancellationToken = default);
    Task AddFeedAsync(FeedSource feed, CancellationToken cancellationToken = default);
    Task AddFeedsAsync(IEnumerable<FeedSource> feeds, CancellationToken cancellationToken = default);
    Task SaveFeedAsync(FeedSource feed, CancellationToken cancellationToken = default);
    Task<bool> DeleteFeedAsync(Guid id, CancellationToken cancellationToken = default);
    Task UpdateFeedRefreshStateAsync(Guid id, DateTimeOffset? refreshedAt, string? error, CancellationToken cancellationToken = default);
    Task<bool> MarkFeedViewedAsync(Guid id, DateTimeOffset viewedAt, CancellationToken cancellationToken = default);
    Task<bool> MarkFeedUnreadAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, int>> GetUnreadCountsAsync(double minimumScore = 0, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, int>> GetUnreadCountsByBandAsync(RelevanceBand band, CancellationToken cancellationToken = default);
    Task<int> UpsertArticlesAsync(IEnumerable<Article> articles, CancellationToken cancellationToken = default);
    Task<Article?> GetArticleAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Article>> GetArticlesAsync(Guid? feedId, double minimumScore, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Article>> GetUnreadArticlesByBandsAsync(IReadOnlyCollection<RelevanceBand> bands, CancellationToken cancellationToken = default);
    Task<bool> SetArticleReadStateAsync(Guid articleId, bool isUnread, bool automatic, DateTimeOffset changedAt, CancellationToken cancellationToken = default);
    Task<int> SetArticlesReadStateAsync(IReadOnlyCollection<Guid> articleIds, bool isUnread, bool automatic, DateTimeOffset changedAt, CancellationToken cancellationToken = default);
    Task<int> MarkArticlesReadAsync(IReadOnlyCollection<Guid> articleIds, bool automatic, DateTimeOffset readAt, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FeedbackExample>> GetFeedbackExamplesAsync(Guid? excludingArticleId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoredArticleForScoring>> GetArticlesForRescoringAsync(CancellationToken cancellationToken = default);
    Task<int> UpdateAutomaticScoresAsync(IReadOnlyCollection<AutomaticScoreUpdate> updates, CancellationToken cancellationToken = default);
    Task<PredictionCorrection?> SetFeedbackAsync(Guid articleId, FeedbackKind kind, CancellationToken cancellationToken = default,
        ReaderPrediction? displayedPrediction = null, string? topicPhrase = null);
    IAsyncEnumerable<PredictionCorrection> GetCorrectionsAsync(int? limit = null, CancellationToken cancellationToken = default);
    Task<bool> AnnotateCorrectionAsync(Guid id, string? category, string? note, CancellationToken cancellationToken = default);
    Task ClearFeedbackAsync(Guid articleId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AvoidedTopicRule>> GetAvoidedTopicRulesAsync(CancellationToken cancellationToken = default);
    Task<AvoidedTopicRule> AddAvoidedTopicRuleAsync(string phrase, CancellationToken cancellationToken = default);
    Task<AvoidedTopicRule?> UpdateAvoidedTopicRuleAsync(Guid id, string phrase, CancellationToken cancellationToken = default);
    Task<bool> DeleteAvoidedTopicRuleAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PreferredTopicRule>> GetPreferredTopicRulesAsync(CancellationToken cancellationToken = default);
    Task<PreferredTopicRule> AddPreferredTopicRuleAsync(string phrase, CancellationToken cancellationToken = default);
    Task<PreferredTopicRule?> UpdatePreferredTopicRuleAsync(Guid id, string phrase, CancellationToken cancellationToken = default);
    Task<bool> DeletePreferredTopicRuleAsync(Guid id, CancellationToken cancellationToken = default);
    Task<LocalAiSettings> GetLocalAiSettingsAsync(CancellationToken cancellationToken = default);
    Task<LocalAiSettings> SaveLocalAiSettingsAsync(bool enabled, string endpoint, string model, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LocalAiReviewCandidate>> GetLocalAiReviewCandidatesAsync(int limit, CancellationToken cancellationToken = default);
    Task ApplyLocalAiAssessmentAsync(LocalAiAssessment assessment, CancellationToken cancellationToken = default);
    /// <returns>True when migrated topic rules require stored articles to be rescored.</returns>
    Task<bool> InitializeAsync(CancellationToken cancellationToken = default);
}

public interface IFeedFetcher { Task<IReadOnlyList<ArticleCandidate>> FetchAsync(FeedSource source, CancellationToken cancellationToken = default); }
public interface IScoringProvider { string Name { get; } Task<ScoreResult> ScoreAsync(ArticleCandidate article, CancellationToken cancellationToken = default); }
public interface IBatchScoringProvider : IScoringProvider { Task<IReadOnlyList<ScoreResult>> ScoreAsync(IReadOnlyList<ArticleCandidate> articles, CancellationToken cancellationToken = default); }
public interface IFilteredFeedRenderer { string Render(FeedSource source, IReadOnlyList<Article> articles, Uri publicFeedUri); }
public interface ISubscriptionListParser { Task<IReadOnlyList<SubscriptionCandidate>> ParseAsync(Stream content, CancellationToken cancellationToken = default); }
public sealed record SubscriptionCandidate(string Name, string Url, string? Folder);
public sealed record FeedQualitySummary(Guid Id, string Name, string Slug, int High, int Maybe, int Filtered, int Rated, DateTimeOffset? LastPostDate)
{
    public int Total => High + Maybe + Filtered;
    public double? HighShare => Total == 0 ? null : (double)High / Total;
}
public sealed record FeedImportIssue(string? Name, string? Url, string Reason);
public sealed record FeedImportResult(int Added, int Skipped, int Invalid, IReadOnlyList<FeedImportIssue> Issues);
public sealed record RefreshResult(Guid FeedId, int Fetched, int Stored, int NewPosts, string ScoringProvider);
public sealed record StoredArticleForScoring(Guid ArticleId, ArticleCandidate Candidate);
public sealed record LocalAiReviewCandidate(Guid ArticleId, ArticleCandidate Candidate);
public sealed record LocalAiAssessment(
    Guid ArticleId,
    string Direction,
    double? SuggestedScore,
    double Confidence,
    string Reason,
    string? MatchedExample,
    string Model,
    DateTimeOffset AssessedAt);
public sealed record AutomaticScoreUpdate(
    Guid ArticleId,
    double BaselineScore,
    string? BaselineReason,
    double AutomaticScore,
    string? AutomaticReason,
    double Confidence,
    int MatchingFeedbackCount,
    double PositiveEvidence,
    double NegativeEvidence,
    string? ConfidenceReason);
