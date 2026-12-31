using AwesomeAssertions;
using JobManagement.Domain.ValueObjects;
using Xunit;

namespace JobManagement.Tests.Unit.Abstractions;

public sealed class RetryPolicyTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 5)]
    [InlineData(3, 10)]
    [InlineData(4, 20)]
    [InlineData(5, 30)]
    [InlineData(500, 30)]
    public void ExponentialDelayShouldDoubleUpToTheMaximum(int nextAttempt, int expectedSeconds)
    {
        var policy = new RetryPolicy(1000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));

        policy.ComputeDelay(nextAttempt).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public void HugeBaseDelayShouldNotWrapAround()
    {
        var policy = new RetryPolicy(100, TimeSpan.FromDays(30), TimeSpan.FromDays(60));

        policy.ComputeDelay(40).Should().Be(TimeSpan.FromDays(60));
    }

    [Fact]
    public void ConstantDelayShouldNotGrow()
    {
        var policy = new RetryPolicy(10, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1), false);

        policy.ComputeDelay(9).Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void NoRetryShouldHaveNoDelay()
    {
        RetryPolicy.NoRetry.ComputeDelay(2).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void AttemptNumbersBelowOneShouldBeRejected()
    {
        FluentActions.Invoking(() => RetryPolicy.Default.ComputeDelay(0))
            .Should().Throw<ArgumentOutOfRangeException>();
    }
}