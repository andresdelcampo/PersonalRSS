using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using PersonalRSS.Core;
using PersonalRSS.Infrastructure;

namespace PersonalRSS.Tests;

public sealed class SqliteFeedRepositoryTests
{
    [Fact]
    public async Task Corrections_keep_the_prediction_seen_by_the_reader_and_survive_undo_and_revote()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite(connection).Options;
        var repository = new SqliteFeedRepository(new TestContextFactory(options));
        await repository.InitializeAsync();
        var feed = new FeedSource { Name = "Test", Slug = "test", Url = "https://example.test/rss" };
        await repository.AddFeedAsync(feed);
        var article = Article(feed.Id, "Hands off the Amiga", DateTimeOffset.UtcNow);
        article.AutomaticScore = .8;
        article.AutomaticConfidence = .9;
        await repository.UpsertArticlesAsync([article]);

        var displayed = new ReaderPrediction(0, 1, "Matched your avoided topic.", "Exact match.");
        var missed = await repository.SetFeedbackAsync(article.Id, FeedbackKind.Interested, displayedPrediction: displayed);
        Assert.NotNull(missed);
        Assert.Equal("Filtered", missed.PredictedBand);
        Assert.Equal(displayed.Reason, missed.AutomaticReason);
        Assert.True(await repository.AnnotateCorrectionAsync(missed.Id, "Topic rule too broad", "Amiga preservation"));
        Assert.Null(await repository.SetFeedbackAsync(article.Id, FeedbackKind.VeryInterested, displayedPrediction: displayed));
        await repository.ClearFeedbackAsync(article.Id);
        var unwanted = await repository.SetFeedbackAsync(article.Id, FeedbackKind.NotInterested);
        Assert.Equal("High", unwanted?.PredictedBand);
        Assert.Null(await repository.SetFeedbackAsync(article.Id, FeedbackKind.Interested));
        await repository.ClearFeedbackAsync(article.Id);
        Assert.Null(await repository.SetFeedbackAsync(article.Id, FeedbackKind.NotInterested,
            displayedPrediction: new ReaderPrediction(.8, .2, "Too little evidence.", null)));

        var history = new List<PredictionCorrection>();
        await foreach (var item in repository.GetCorrectionsAsync()) history.Add(item);
        Assert.Equal(2, history.Count);
        Assert.All(history, item => Assert.NotNull(item.WithdrawnAt));
        Assert.Equal("Amiga preservation", history.Single(item => item.Id == missed.Id).Note);
        Assert.Single(await repository.GetFeedbackExamplesAsync());
    }

    [Fact]
    public async Task Legacy_percent_off_rules_require_the_percent_sign_after_initialization()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite(connection).Options;
        var repository = new SqliteFeedRepository(new TestContextFactory(options));
        await repository.InitializeAsync();
        await using (var db = new PersonalRssDbContext(options))
        {
            db.AvoidedTopicRules.Add(new AvoidedTopicRule { Phrase = "% off", NormalizedPhrase = "off" });
            db.PreferredTopicRules.Add(new PreferredTopicRule { Phrase = "100% retro", NormalizedPhrase = "100 retro" });
            await db.SaveChangesAsync();
        }
        Assert.True(await repository.InitializeAsync());
        Assert.False(await repository.InitializeAsync());
        var rule = Assert.Single(await repository.GetAvoidedTopicRulesAsync());
        var story = new ArticleCandidate("1", "Hands off the Amiga", "", null, null, DateTimeOffset.UtcNow);
        Assert.False(AvoidedTopicText.Matches(story, rule));
        Assert.True(AvoidedTopicText.Matches(story with { Title = "Take 20% off an Amiga" }, rule));
        Assert.True(AvoidedTopicText.Matches(story with { Title = "100% retro" }, Assert.Single(await repository.GetPreferredTopicRulesAsync())));
        Assert.Equal(rule.Id, (await repository.AddAvoidedTopicRuleAsync("% off")).Id);
    }

    [Fact]
    public async Task Feed_quality_counts_all_read_states_uses_current_bands_and_includes_empty_feeds()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite(connection).Options;
        var repository = new SqliteFeedRepository(new TestContextFactory(options));
        await repository.InitializeAsync();
        var feed = new FeedSource { Name = "Mixed", Slug = "mixed", Url = "https://example.test/rss" };
        var empty = new FeedSource { Name = "Empty", Slug = "empty", Url = "https://example.test/empty" };
        await repository.AddFeedsAsync([feed, empty]);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        var articles = Enumerable.Range(0, 6).Select(i => new Article
        {
            Id = Guid.NewGuid(), FeedSourceId = feed.Id, ExternalId = i.ToString(), Title = "Article", Link = "https://example.test/post",
            PublishedAt = cutoff.AddYears(-1), IngestedAt = cutoff.AddDays(1),
            AutomaticScore = i == 1 ? 0.1 : 0.9, AutomaticConfidence = i == 2 ? 0.1 : 0.9,
            ReadAt = i % 2 == 0 ? DateTimeOffset.UtcNow : null
        }).ToArray();
        articles[5].IngestedAt = cutoff.AddTicks(-1);
        articles[5].PublishedAt = cutoff.AddDays(-1);
        articles[4].IngestedAt = cutoff;
        await using (var db = new PersonalRssDbContext(options))
        {
            db.Articles.AddRange(articles);
            // Explicit feedback overrides even a confident automatic prediction.
            db.Feedback.Add(new ArticleFeedback { ArticleId = articles[3].Id, Kind = FeedbackKind.NotInterested });
            db.Feedback.Add(new ArticleFeedback { ArticleId = articles[4].Id, Kind = FeedbackKind.VeryInterested });
            await db.SaveChangesAsync();
        }
        var result = await repository.GetFeedQualityAsync(cutoff);
        var mixed = Assert.Single(result.Where(x => x.Id == feed.Id));
        Assert.Equal((2, 1, 2, 2, 5), (mixed.High, mixed.Maybe, mixed.Filtered, mixed.Rated, mixed.Total));
        Assert.Equal(0.4, mixed.HighShare);
        Assert.Equal(articles[5].PublishedAt, mixed.LastPostDate);
        var noPosts = Assert.Single(result.Where(x => x.Id == empty.Id));
        Assert.Equal(0, noPosts.Total);
        Assert.Null(noPosts.HighShare);
        Assert.Null(noPosts.LastPostDate);
        Assert.Equal(6, (await repository.GetFeedQualityAsync(null)).Single(x => x.Id == feed.Id).Total);
        // Viewing statistics must not alter read state or votes.
        await using var verify = new PersonalRssDbContext(options);
        Assert.Equal(3, await verify.Articles.CountAsync(x => x.ReadAt != null));
        Assert.Equal(2, await verify.Feedback.CountAsync());
    }

    [Fact]
    public async Task Explicit_topic_rules_are_normalized_editable_mutually_exclusive_and_removable()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-topic-rules-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();

            var first = await repository.AddAvoidedTopicRuleAsync("  Virtual   reality  ");
            var duplicate = await repository.AddAvoidedTopicRuleAsync("virtual reality");
            var updated = await repository.UpdateAvoidedTopicRuleAsync(first.Id, "VR headsets");

            Assert.Equal(first.Id, duplicate.Id);
            Assert.NotNull(updated);
            Assert.Equal("VR headsets", updated.Phrase);
            Assert.Equal("vr headsets", updated.NormalizedPhrase);
            Assert.Single(await repository.GetAvoidedTopicRulesAsync());
            var preferred = await repository.AddPreferredTopicRuleAsync("  Amiga   preservation ");
            var preferredDuplicate = await repository.AddPreferredTopicRuleAsync("amiga preservation");
            var preferredUpdated = await repository.UpdatePreferredTopicRuleAsync(preferred.Id, "Classic Amiga");
            Assert.Equal(preferred.Id, preferredDuplicate.Id);
            Assert.Equal("classic amiga", preferredUpdated?.NormalizedPhrase);
            Assert.Single(await repository.GetPreferredTopicRulesAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddAvoidedTopicRuleAsync("Classic Amiga"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddPreferredTopicRuleAsync("VR headsets"));
            Assert.True(await repository.DeleteAvoidedTopicRuleAsync(first.Id));
            Assert.False(await repository.DeleteAvoidedTopicRuleAsync(first.Id));
            Assert.Empty(await repository.GetAvoidedTopicRulesAsync());
            Assert.True(await repository.DeletePreferredTopicRuleAsync(preferred.Id));
            Assert.False(await repository.DeletePreferredTopicRuleAsync(preferred.Id));
            Assert.Empty(await repository.GetPreferredTopicRulesAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Initialize_adds_last_viewed_column_to_an_existing_database()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-legacy-test-{Guid.NewGuid():N}.db");
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                await connection.OpenAsync();
                await using var create = connection.CreateCommand();
                create.CommandText = "CREATE TABLE Feeds (Id TEXT NOT NULL PRIMARY KEY); CREATE TABLE Articles (Id TEXT NOT NULL PRIMARY KEY, Score REAL NOT NULL, ScoreReason TEXT NULL); INSERT INTO Articles (Id, Score, ScoreReason) VALUES ('article-1', 0.73, 'Legacy score.');";
                await create.ExecuteNonQueryAsync();
            }
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;

            await new SqliteFeedRepository(new TestContextFactory(options)).InitializeAsync();

            await using var verify = new SqliteConnection($"Data Source={databasePath}");
            await verify.OpenAsync();
            await using var check = verify.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Feeds') WHERE name = 'LastViewedAt';";
            Assert.Equal(1L, await check.ExecuteScalarAsync());
            check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Articles') WHERE name IN ('ReadAt', 'IsUnreadPinned');";
            Assert.Equal(2L, await check.ExecuteScalarAsync());
            check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Articles') WHERE name IN ('AutomaticConfidence', 'MatchingFeedbackCount', 'PositiveEvidence', 'NegativeEvidence', 'ConfidenceReason');";
            Assert.Equal(5L, await check.ExecuteScalarAsync());
            check.CommandText = "SELECT BaselineScore || '|' || AutomaticScore || '|' || BaselineScoreReason || '|' || AutomaticScoreReason FROM Articles WHERE Id = 'article-1';";
            Assert.Equal("0.73|0.73|Legacy score.|Legacy score.", await check.ExecuteScalarAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Article_read_state_supports_manual_unread_protection_and_bulk_read_actions()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-read-state-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var feed = new FeedSource { Name = "Test", Slug = "test", Url = "https://example.test/rss" };
            await repository.AddFeedAsync(feed);
            await repository.UpsertArticlesAsync([
                Article(feed.Id, "first", DateTimeOffset.UtcNow.AddHours(-2)),
                Article(feed.Id, "second", DateTimeOffset.UtcNow.AddHours(-1))
            ]);
            var articles = await repository.GetArticlesAsync(feed.Id, 0, 100);
            await repository.MarkFeedViewedAsync(feed.Id, DateTimeOffset.UtcNow);

            Assert.True(await repository.SetArticleReadStateAsync(articles[0].Id, true, false, DateTimeOffset.UtcNow));
            var unread = await repository.GetUnreadCountsAsync();
            Assert.Equal(1, unread[feed.Id]);
            var rated = await repository.GetArticlesAsync(feed.Id, 0, 100);
            Assert.True(rated.Single(article => article.Id == articles[0].Id).IsUnread);
            Assert.True(rated.Single(article => article.Id == articles[0].Id).IsUnreadPinned);

            Assert.Equal(0, await repository.MarkArticlesReadAsync([articles[0].Id], true, DateTimeOffset.UtcNow));
            unread = await repository.GetUnreadCountsAsync();
            Assert.Equal(1, unread[feed.Id]);

            Assert.Equal(1, await repository.MarkArticlesReadAsync([articles[0].Id], false, DateTimeOffset.UtcNow));
            Assert.False((await repository.GetUnreadCountsAsync()).ContainsKey(feed.Id));

            Assert.Equal(1, await repository.SetArticlesReadStateAsync([articles[0].Id], true, false, DateTimeOffset.UtcNow));
            var batchUnread = await repository.GetArticlesAsync(feed.Id, 0, 100);
            Assert.True(batchUnread.Single(article => article.Id == articles[0].Id).IsUnread);
            Assert.True(batchUnread.Single(article => article.Id == articles[0].Id).IsUnreadPinned);
            Assert.Equal(1, await repository.SetArticlesReadStateAsync([articles[0].Id], false, false, DateTimeOffset.UtcNow));

            await repository.SetArticleReadStateAsync(articles[1].Id, true, false, DateTimeOffset.UtcNow);
            Assert.True(await repository.MarkFeedViewedAsync(feed.Id, DateTimeOffset.UtcNow));
            Assert.False((await repository.GetUnreadCountsAsync()).ContainsKey(feed.Id));
            Assert.False((await repository.GetArticlesAsync(feed.Id, 0, 100)).Single(article => article.Id == articles[1].Id).IsUnreadPinned);

            Assert.True(await repository.MarkFeedUnreadAsync(feed.Id));
            Assert.Equal(2, (await repository.GetUnreadCountsAsync())[feed.Id]);
            var reset = await repository.GetArticlesAsync(feed.Id, 0, 100);
            Assert.All(reset, article => Assert.True(article.IsUnread));
            Assert.All(reset, article => Assert.False(article.IsUnreadPinned));
            Assert.False(await repository.MarkFeedUnreadAsync(Guid.NewGuid()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Unread_counts_can_match_the_default_preview_score()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-filtered-unread-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var feed = new FeedSource { Name = "Test", Slug = "test", Url = "https://example.test/rss" };
            await repository.AddFeedAsync(feed);
            await repository.UpsertArticlesAsync([
                Article(feed.Id, "below-filter", DateTimeOffset.UtcNow.AddMinutes(-2), 0.4),
                Article(feed.Id, "visible", DateTimeOffset.UtcNow.AddMinutes(-1), 0.8)
            ]);

            var allUnread = await repository.GetUnreadCountsAsync();
            var visibleUnread = await repository.GetUnreadCountsAsync(0.5);

            Assert.Equal(2, allUnread[feed.Id]);
            Assert.Equal(1, visibleUnread[feed.Id]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Unread_counts_can_follow_confidence_aware_relevance_bands()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-band-unread-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var feed = new FeedSource { Name = "Test", Slug = "test", Url = "https://example.test/rss" };
            await repository.AddFeedAsync(feed);
            var high = Article(feed.Id, "high", DateTimeOffset.UtcNow, 0.8);
            high.AutomaticConfidence = 0.5;
            var uncertain = Article(feed.Id, "uncertain", DateTimeOffset.UtcNow, 0.8);
            uncertain.AutomaticConfidence = 0.49;
            var filtered = Article(feed.Id, "filtered", DateTimeOffset.UtcNow, 0.2);
            filtered.AutomaticConfidence = 0.5;
            await repository.UpsertArticlesAsync([high, uncertain, filtered]);

            Assert.Equal(1, (await repository.GetUnreadCountsByBandAsync(RelevanceBand.High))[feed.Id]);
            Assert.Equal(1, (await repository.GetUnreadCountsByBandAsync(RelevanceBand.Maybe))[feed.Id]);
            Assert.Equal(1, (await repository.GetUnreadCountsByBandAsync(RelevanceBand.Filtered))[feed.Id]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Recommended_unread_articles_include_all_feeds_without_the_preview_limit()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-recommended-unread-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var firstFeed = new FeedSource { Name = "First", Slug = "first", Url = "https://example.test/first.xml" };
            var secondFeed = new FeedSource { Name = "Second", Slug = "second", Url = "https://example.test/second.xml" };
            await repository.AddFeedsAsync([firstFeed, secondFeed]);
            var highArticles = Enumerable.Range(0, 501)
                .Select(index => Article(firstFeed.Id, $"high-{index}", DateTimeOffset.UtcNow.AddMinutes(-index), 0.8))
                .ToList();
            foreach (var article in highArticles) article.AutomaticConfidence = 0.5;
            var maybe = Article(secondFeed.Id, "maybe", DateTimeOffset.UtcNow, 0.8);
            maybe.AutomaticConfidence = 0.49;
            var filtered = Article(secondFeed.Id, "filtered", DateTimeOffset.UtcNow, 0.2);
            filtered.AutomaticConfidence = 0.5;
            await repository.UpsertArticlesAsync([.. highArticles, maybe, filtered]);
            await repository.SetArticleReadStateAsync(highArticles[0].Id, false, false, DateTimeOffset.UtcNow);

            var articles = await repository.GetUnreadArticlesByBandsAsync([RelevanceBand.High, RelevanceBand.Maybe]);

            Assert.Equal(501, articles.Count);
            Assert.Contains(articles, article => article.Id == maybe.Id && article.FeedSourceId == secondFeed.Id);
            Assert.DoesNotContain(articles, article => article.Id == filtered.Id || article.Id == highArticles[0].Id);
            Assert.All(articles, article => Assert.True(article.IsUnread));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Delete_feed_removes_its_articles_and_feedback()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-delete-feed-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var removedFeed = new FeedSource { Name = "Remove me", Slug = "remove-me", Url = "https://example.test/remove.xml" };
            var retainedFeed = new FeedSource { Name = "Keep me", Slug = "keep-me", Url = "https://example.test/keep.xml" };
            await repository.AddFeedsAsync([removedFeed, retainedFeed]);
            await repository.UpsertArticlesAsync([
                Article(removedFeed.Id, "removed article", DateTimeOffset.UtcNow),
                Article(retainedFeed.Id, "retained article", DateTimeOffset.UtcNow)
            ]);
            var removedArticle = (await repository.GetArticlesAsync(removedFeed.Id, 0, 100)).Single();
            await repository.SetFeedbackAsync(removedArticle.Id, FeedbackKind.Interested);

            Assert.True(await repository.DeleteFeedAsync(removedFeed.Id));
            Assert.Null(await repository.GetFeedAsync(removedFeed.Id));
            Assert.NotNull(await repository.GetFeedAsync(retainedFeed.Id));
            Assert.Empty(await repository.GetArticlesAsync(removedFeed.Id, 0, 100));
            Assert.Single(await repository.GetArticlesAsync(retainedFeed.Id, 0, 100));
            await using (var verify = new PersonalRssDbContext(options))
                Assert.Empty(await verify.Feedback.Where(item => item.ArticleId == removedArticle.Id).ToListAsync());
            Assert.False(await repository.DeleteFeedAsync(removedFeed.Id));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Articles_are_returned_newest_first()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"personalrss-test-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<PersonalRssDbContext>().UseSqlite($"Data Source={databasePath}").Options;
            var repository = new SqliteFeedRepository(new TestContextFactory(options));
            await repository.InitializeAsync();
            var feed = new FeedSource { Name = "Test", Slug = "test", Url = "https://example.test/rss" };
            await repository.AddFeedAsync(feed);
            var firstInsertCount = await repository.UpsertArticlesAsync([
                Article(feed.Id, "older", new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)),
                Article(feed.Id, "newer", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))
            ]);
            var repeatInsertCount = await repository.UpsertArticlesAsync(await repository.GetArticlesAsync(feed.Id, 0, 100));

            var articles = await repository.GetArticlesAsync(feed.Id, 0, 100);

            Assert.Equal(["newer", "older"], articles.Select(article => article.Title));
            Assert.Equal(2, firstInsertCount);
            Assert.Equal(0, repeatInsertCount);

            var unreadBeforeViewing = await repository.GetUnreadCountsAsync();
            Assert.Equal(2, unreadBeforeViewing[feed.Id]);
            Assert.True(await repository.MarkFeedViewedAsync(feed.Id, DateTimeOffset.UtcNow.AddMinutes(1)));
            var unreadAfterViewing = await repository.GetUnreadCountsAsync();
            Assert.False(unreadAfterViewing.ContainsKey(feed.Id));

            await repository.SetFeedbackAsync(articles[1].Id, FeedbackKind.NotInterested);
            var filtered = await repository.GetArticlesAsync(feed.Id, 0.5, 100);
            var overridden = await repository.GetArticleAsync(articles[1].Id);
            var rated = await repository.GetArticlesAsync(feed.Id, 0, 100);

            Assert.DoesNotContain(filtered, article => article.Id == articles[1].Id);
            Assert.Equal(0.1, overridden?.Score);
            Assert.Equal(0.5, overridden?.BaselineScore);
            Assert.Equal(0.5, overridden?.AutomaticScore);
            Assert.Contains("not interesting", overridden?.ScoreReason);
            Assert.Equal(FeedbackKind.NotInterested, rated.Single(article => article.Id == articles[1].Id).ActiveFeedback);

            await repository.SetFeedbackAsync(articles[1].Id, FeedbackKind.Interested);
            rated = await repository.GetArticlesAsync(feed.Id, 0, 100);
            Assert.Equal(FeedbackKind.Interested, rated.Single(article => article.Id == articles[1].Id).ActiveFeedback);
            Assert.Equal(0.9, rated.Single(article => article.Id == articles[1].Id).Score);
            await using (var verifyFeedback = new PersonalRssDbContext(options))
                Assert.Equal(1, await verifyFeedback.Feedback.CountAsync(item => item.ArticleId == articles[1].Id));

            await repository.ClearFeedbackAsync(articles[1].Id);
            rated = await repository.GetArticlesAsync(feed.Id, 0, 100);
            Assert.Null(rated.Single(article => article.Id == articles[1].Id).ActiveFeedback);
            Assert.Equal(0.5, rated.Single(article => article.Id == articles[1].Id).Score);
            Assert.Equal("Automatic baseline.", rated.Single(article => article.Id == articles[1].Id).ScoreReason);
            await using (var verifyFeedback = new PersonalRssDbContext(options))
                Assert.Empty(await verifyFeedback.Feedback.Where(item => item.ArticleId == articles[1].Id).ToListAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    private static Article Article(Guid feedId, string title, DateTimeOffset publishedAt, double score = 0.5) => new()
    {
        Id = Guid.NewGuid(),
        FeedSourceId = feedId,
        ExternalId = title,
        Title = title,
        Link = $"https://example.test/{title}",
        PublishedAt = publishedAt,
        BaselineScore = score,
        BaselineScoreReason = "Configured baseline.",
        AutomaticScore = score,
        AutomaticScoreReason = "Automatic baseline.",
        Score = score,
        ScoreReason = "Automatic baseline."
    };

    private sealed class TestContextFactory(DbContextOptions<PersonalRssDbContext> options) : IDbContextFactory<PersonalRssDbContext>
    {
        public PersonalRssDbContext CreateDbContext() => new(options);
    }
}
