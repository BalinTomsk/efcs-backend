using AdminService.Data;

namespace AdminService.Status;

/// <summary>
/// Measures the databases adminservice can reach (production SQL Server and the configured MySQL databases) at
/// start and then once a day, and stores each size for the "Databases and sizes" tab of stats/Default.aspx.
/// The CTRL databases are reported by <c>tools/Report-CtrlDatabaseSizes.ps1</c>.
/// </summary>
public sealed class DatabaseSizeReporter : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly IReadOnlyList<IDatabaseSizeSource> _sources;
    private readonly IDatabaseSizeRepository _repository;
    private readonly TimeProvider _time;
    private readonly ILogger<DatabaseSizeReporter> _logger;

    public DatabaseSizeReporter(
        IEnumerable<IDatabaseSizeSource> sources, IDatabaseSizeRepository repository, TimeProvider time,
        ILogger<DatabaseSizeReporter> logger)
    {
        _sources = sources.ToList();
        _repository = repository;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await ReportAllAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Interval, _time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One source that fails does not stop the others; its row keeps the last size and date.</summary>
    internal async Task ReportAllAsync(CancellationToken cancellationToken)
    {
        foreach (IDatabaseSizeSource source in _sources)
        {
            try
            {
                long? size = await source.MeasureAsync(cancellationToken).ConfigureAwait(false);
                if (size is null)
                {
                    _logger.LogWarning("No size returned. database={Database} machine={Machine}", source.Database, source.Machine);
                    continue;
                }
                bool applied = await _repository.ReportAsync(source.Database, source.Machine, size.Value,
                    _time.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
                if (!applied)
                {
                    _logger.LogWarning("Size not stored: no row. database={Database} machine={Machine}", source.Database, source.Machine);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Size not measured. database={Database} machine={Machine}", source.Database, source.Machine);
            }
        }
    }
}
