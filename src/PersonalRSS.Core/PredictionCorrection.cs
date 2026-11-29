namespace PersonalRSS.Core;

public sealed record ReaderPrediction(double Score, double Confidence, string? Reason, string? ConfidenceReason);

public sealed class PredictionCorrection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ArticleId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? WithdrawnAt { get; set; }
    public required string Title { get; set; }
    public required string Link { get; set; }
    public string? Summary { get; set; }
    public required string FeedName { get; set; }
    public required string PredictedBand { get; set; }
    public double AutomaticScore { get; set; }
    public double AutomaticConfidence { get; set; }
    public string? AutomaticReason { get; set; }
    public string? ConfidenceReason { get; set; }
    public FeedbackKind? PreviousVote { get; set; }
    public FeedbackKind Vote { get; set; }
    public string? TopicPhrase { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
}
