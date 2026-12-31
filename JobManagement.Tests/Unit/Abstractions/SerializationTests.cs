using AwesomeAssertions;
using JobManagement.Domain.Models;
using JobManagement.Domain.ValueObjects;
using System.Text.Json;
using Xunit;

namespace JobManagement.Tests.Unit.Abstractions;

public sealed class SerializationTests
{
    /// <summary>
    ///     Custom stores commonly persist the whole job as one JSON document.
    /// </summary>
    [Fact]
    public void JobShouldSurviveAJsonRoundTrip()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var headers = new Dictionary<string, string> { ["trace"] = "1" };
        var definition = new JobDefinition(new JobPayload("X", "{}", "application/json", headers))
        {
            RetryPolicy = new RetryPolicy(7, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)),
            AttemptTimeout = TimeSpan.FromSeconds(9),
        };
        var job = Job.CreateScheduled(definition, now.AddHours(1), now);
        job = job with
        {
            State = job.State with
            {
                Attempts = [JobAttempt.Start(1, now).Fail(now, "error")],
                Tags = new Dictionary<string, string> { ["tenant"] = "a" },
            },
        };

        Job copy = JsonSerializer.Deserialize<Job>(JsonSerializer.Serialize(job));

        copy.Should().BeEquivalentTo(job);
        copy.Id.Should().Be(job.Id);
        copy.State.LastAttempt.RunId.Should().Be(job.State.LastAttempt.RunId);
    }
}