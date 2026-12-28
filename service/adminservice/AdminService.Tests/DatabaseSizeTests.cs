using AdminService.Data;
using AdminService.Status;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminService.Tests;

public class DatabaseSizeTests
{
    private sealed class Source(string database, Func<long?> measure) : IDatabaseSizeSource
    {
        public string Database => database;
        public string Machine => "host";
        public Task<long?> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(measure());
    }

    private sealed class Repository : IDatabaseSizeRepository
    {
        public List<(string Database, long Size)> Stored { get; } = [];

        public Task<bool> ReportAsync(string database, string machine, long sizeBytes, DateTime measuredUtc,
            CancellationToken cancellationToken)
        {
            Stored.Add((database, sizeBytes));
            return Task.FromResult(true);
        }
    }

    [Test]
    public async Task A_failed_or_empty_source_does_not_stop_the_others()
    {
        var repository = new Repository();
        var reporter = new DatabaseSizeReporter(
            [new Source("down", () => throw new InvalidOperationException()), new Source("empty", () => null), new Source("ok", () => 5)],
            repository, TimeProvider.System, NullLogger<DatabaseSizeReporter>.Instance);

        await reporter.ReportAllAsync(CancellationToken.None);

        await Assert.That(repository.Stored.Count).IsEqualTo(1);
        await Assert.That(repository.Stored[0]).IsEqualTo(("ok", 5L));
    }
}
