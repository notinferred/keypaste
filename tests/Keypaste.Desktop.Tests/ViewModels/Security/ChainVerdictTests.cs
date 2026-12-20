using Keypaste.Core.Audit;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Security;

[Trait("Level", "Unit")]
public sealed class ChainVerdictTests
{
    [Theory]
    [InlineData(1, "1 record was written by a newer keypaste, so nothing here can vouch for it. Its row is marked.")]
    [InlineData(2, "2 records were written by a newer keypaste, so nothing here can vouch for them. Their rows are marked.")]
    public void The_warning_agrees_with_the_number_of_newer_records(int newer, string warning)
    {
        var report = new AuditChainReport { Verdict = AuditChainVerdict.Intact, Path = string.Empty, Records = 3, Newer = newer };

        var verdict = ChainVerdict.From(report, TimeZoneInfo.Utc, default);

        Assert.Contains(warning, verdict.Paragraphs);
    }
}
