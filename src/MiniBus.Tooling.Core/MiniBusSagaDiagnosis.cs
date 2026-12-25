namespace MiniBus.Tooling.Core;

public sealed record MiniBusSagaExpectation(string DataType, int MaxAgeMinutes, int MaxIdleMinutes);

public sealed record MiniBusSagaDiagnosis(
    string DataType,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    TimeSpan? Age,
    TimeSpan? Idle,
    int? MaxAgeMinutes,
    int? MaxIdleMinutes,
    bool? AgeExceeded,
    bool? IdleExceeded,
    string Assessment)
{
    public static MiniBusSagaDiagnosis Assess(
        MiniBusSagaRecord saga, MiniBusSagaExpectation? expectation, DateTimeOffset now)
    {
        if (expectation is not null && (expectation.DataType != saga.DataType
            || expectation.MaxAgeMinutes <= 0 || expectation.MaxIdleMinutes <= 0))
            throw new ArgumentException("Expected positive limits for the saga data type.", nameof(expectation));

        var valid = saga.CreatedUtc != default && saga.CreatedUtc <= saga.UpdatedUtc && saga.UpdatedUtc <= now;
        TimeSpan? age = valid ? now - saga.CreatedUtc : null;
        TimeSpan? idle = valid ? now - saga.UpdatedUtc : null;
        bool? ageExceeded = null;
        bool? idleExceeded = null;
        var assessment = saga.IsCompleted ? "completed" : "unknown";
        if (!saga.IsCompleted && valid && expectation is not null)
        {
            ageExceeded = age >= TimeSpan.FromMinutes(expectation.MaxAgeMinutes);
            idleExceeded = idle >= TimeSpan.FromMinutes(expectation.MaxIdleMinutes);
            assessment = ageExceeded.Value || idleExceeded.Value ? "overdue" : "within-limits";
        }

        return new(saga.DataType, saga.CreatedUtc, saga.UpdatedUtc, age, idle,
            expectation?.MaxAgeMinutes, expectation?.MaxIdleMinutes, ageExceeded, idleExceeded, assessment);
    }
}
