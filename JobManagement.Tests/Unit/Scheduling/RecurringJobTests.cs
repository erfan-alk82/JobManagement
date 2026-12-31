using AwesomeAssertions;
using Cronos;
using JobManagement.DependencyInjection;
using JobManagement.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobManagement.Tests.Unit.Scheduling;

public sealed class RecurringJobTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Theory]
    [InlineData("0 2 * * *", "2026-01-02T01:59:59Z", null)]
    [InlineData("0 2 * * *", "2026-01-02T02:00:00Z", "2026-01-02T02:00:00Z")]
    [InlineData("0 2 * * *", "2026-01-04T12:00:00Z", "2026-01-04T02:00:00Z")]
    [InlineData("*/10 * * * * *", "2026-01-02T00:00:25Z", "2026-01-02T00:00:20Z")]
    [InlineData("0 9 * * MON-FRI", "2026-01-04T12:00:00Z", "2026-01-02T09:00:00Z")]
    [InlineData("@daily", "2026-01-03T05:00:00Z", "2026-01-03T00:00:00Z")]
    public void ShouldFindTheLatestRun(string cron, string until, string expected)
    {
        RecurringJob job = Create(cron, TimeZoneInfo.Utc);

        DateTimeOffset? run = job.GetLatestOccurrence(Utc("2026-01-02T00:00:00Z"), Utc(until));

        run.Should().Be(expected is null ? null : Utc(expected));
    }

    [Fact]
    public void ShouldNotReturnTheRunItStartsFrom()
    {
        RecurringJob job = Create("0 2 * * *", TimeZoneInfo.Utc);
        DateTimeOffset run = Utc("2026-01-02T02:00:00Z");

        job.GetLatestOccurrence(run, run.AddHours(1)).Should().BeNull();
    }

    /// <summary>
    ///     Polls through both daylight saving changes of 2026 (29 March and 25 October) and compares the runs with
    ///     the ones Cronos finds going forward.
    /// </summary>
    [Theory]
    [InlineData("30 2 * * *", "2026-03-27T00:00:00Z")]
    [InlineData("30 2 * * *", "2026-10-23T00:00:00Z")]
    [InlineData("*/20 * * * *", "2026-03-28T20:00:00Z")]
    [InlineData("*/20 * * * *", "2026-10-24T20:00:00Z")]
    [InlineData("0 1-3 * * *", "2026-03-27T00:00:00Z")]
    [InlineData("0 1-3 * * *", "2026-10-23T00:00:00Z")]
    public void ShouldFindEveryRunOnceAcrossDaylightSavingChanges(string cron, string start)
    {
        DateTimeOffset from = Utc(start);
        DateTimeOffset to = from.AddDays(4);
        RecurringJob job = Create(cron, Berlin);
        var found = new List<DateTimeOffset>();
        DateTimeOffset checkedUntil = from;

        for (DateTimeOffset now = from; now <= to; now = now.AddMinutes(1))
        {
            if (job.GetLatestOccurrence(checkedUntil, now) is { } run)
            {
                found.Add(run);
                checkedUntil = run;
            }
        }

        var expected = CronExpression.Parse(cron)
            .GetOccurrences(from, to, Berlin, fromInclusive: false, toInclusive: true)
            .ToList();
        found.Should().Equal(expected).And.NotBeEmpty();

        // A process that starts at any other time must agree on the last run.
        for (DateTimeOffset now = from.AddHours(3); now <= to; now = now.AddMinutes(7))
        {
            DateTimeOffset startedAt = now.AddHours(-3);
            DateTimeOffset? last = expected.Where(r => r > startedAt && r <= now).Cast<DateTimeOffset?>().LastOrDefault();
            job.GetLatestOccurrence(startedAt, now).Should().Be(last);
            job.GetLatestOccurrence(from, now).Should().Be(
                expected.Where(r => r <= now).Cast<DateTimeOffset?>().LastOrDefault());
        }
    }

    [Fact]
    public void JobIdShouldDependOnNameAndInstantOnly()
    {
        DateTimeOffset run = Utc("2026-01-02T02:00:00Z");
        RecurringJob job = Create("0 2 * * *", TimeZoneInfo.Utc);

        job.GetJobId(run).Should().Be(Create("0 3 * * *", Berlin).GetJobId(run.ToOffset(TimeSpan.FromHours(1))));
        job.GetJobId(run).Should().NotBe(job.GetJobId(run.AddTicks(1)));
        job.GetJobId(run).Should().NotBe(Create("0 2 * * *", TimeZoneInfo.Utc, "other").GetJobId(run));

        // Processes with different package versions run side by side during an update, so this must never change.
        job.GetJobId(run).ToString().Should().Be("67f88015-04bb-5804-f3cf-a6c2c9f21b08");
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("61 * * * *")]
    [InlineData("0 0 30 2 *")]
    [InlineData("H * * * *")]
    public void RegistrationShouldRejectBadCronExpressions(string cron)
    {
        FluentActions.Invoking(() => new ServiceCollection().AddRecurringJob("job", cron, new Tick()))
            .Should().Throw<ArgumentException>().WithParameterName(nameof(cron));
    }

    [Fact]
    public void RegistrationShouldRejectBadOptionsAndDuplicateNames()
    {
        IServiceCollection services = new ServiceCollection().AddRecurringJob("job", "* * * * *", new Tick());

        FluentActions.Invoking(() => services.AddRecurringJob("job", "0 * * * *", new Tick()))
            .Should().Throw<ArgumentException>().WithParameterName("name");
        FluentActions.Invoking(() => services.AddRecurringJob("a", "* * * * *", new Tick(), o => o.TimeZone = null))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => services.AddRecurringJob(
                "b",
                "* * * * *",
                new Tick(),
                o => o.CatchUpWindow = TimeSpan.FromTicks(-1)))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => services.AddRecurringJob<object>("c", "* * * * *", new Tick()))
            .Should().Throw<ArgumentException>();
    }

    private static RecurringJob Create(string cron, TimeZoneInfo zone, string name = "nightly")
    {
        return new RecurringJob(name, cron, new RecurringJobOptions { TimeZone = zone }, _ => null);
    }

    private static DateTimeOffset Utc(string value)
    {
        return DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record Tick(int Number = 0);
}