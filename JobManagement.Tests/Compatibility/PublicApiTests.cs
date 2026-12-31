using AwesomeAssertions;
using JobManagement.Execution;
using PublicApiGenerator;
using Xunit;

namespace JobManagement.Tests.Compatibility;

public sealed class PublicApiTests
{
    /// <summary>
    ///     Fails when the public API changes. If the change is intended, copy the received file over
    ///     PublicApi.approved.txt so that the change shows up in review.
    /// </summary>
    [Fact]
    public void PublicApiShouldMatchTheApprovedListing()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Compatibility");
        string approvedPath = Path.Combine(folder, "PublicApi.approved.txt");
        string received = Normalize(typeof(JobEngine).Assembly.GeneratePublicApi(
            new ApiGeneratorOptions
            {
                IncludeAssemblyAttributes = false,
            }));
        string approved = File.Exists(approvedPath) ? Normalize(File.ReadAllText(approvedPath)) : string.Empty;

        if (received != approved)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "PublicApi.received.txt"), received + "\n");
        }

        received.Should().Be(approved, "public API changes must be approved, see {0}", folder);
    }

    private static string Normalize(string text)
    {
        return text.ReplaceLineEndings("\n").Trim();
    }
}