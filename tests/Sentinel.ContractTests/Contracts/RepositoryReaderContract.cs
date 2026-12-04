using Sentinel.Contracts;

namespace Sentinel.ContractTests.Contracts;

/// <summary>CT-04, CT-05. Subclasses provide a reader over a repository holding the PaymentsApi history.</summary>
[Trait("Category", "Contract")]
public abstract class RepositoryReaderContract
{
    protected const string KnownFile = "demo/PaymentsApi/src/Services/PaymentProcessor.cs";

    protected abstract Task<IRepositoryReader> CreateSutAsync();

    protected abstract string RepoId { get; }

    [Fact]
    [Trait("Id", "CT-04")]
    public async Task GetFile_ExistingPath_ReturnsContentAndBlobSha()
    {
        var sut = await CreateSutAsync();

        var file = await sut.GetFileAsync(RepoId, KnownFile, null, CancellationToken.None);

        file.ShouldNotBeNull();
        file.Path.ShouldBe(KnownFile);
        file.Content.ShouldContain("ProcessPaymentAsync");
        file.BlobSha.Length.ShouldBe(40);
    }

    [Fact]
    [Trait("Id", "CT-04")]
    public async Task GetFile_MissingPath_ReturnsNull()
    {
        var sut = await CreateSutAsync();
        (await sut.GetFileAsync(RepoId, "does/not/exist.cs", null, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    [Trait("Id", "CT-05")]
    public async Task GetRecentCommits_Count_NewestFirstWithChangedFiles()
    {
        var sut = await CreateSutAsync();

        var commits = await sut.GetRecentCommitsAsync(RepoId, 3, CancellationToken.None);

        commits.Count.ShouldBe(3);
        commits.Select(c => c.CommittedAt).ShouldBeInOrder(SortDirection.Descending);
        commits.ShouldAllBe(c => c.ChangedFiles.Count > 0 && c.Sha.Length >= 7);
    }

    [Fact]
    [Trait("Id", "CT-05")]
    public async Task GetCommitDiff_KnownCommit_ReturnsUnifiedDiff()
    {
        var sut = await CreateSutAsync();
        var newest = (await sut.GetRecentCommitsAsync(RepoId, 1, CancellationToken.None))[0];

        var diff = await sut.GetCommitDiffAsync(RepoId, newest.Sha, CancellationToken.None);

        diff.ShouldContain("diff --git");
        diff.ShouldContain(newest.ChangedFiles[0]);
    }
}
