using System.Data;
using MySqlConnector;
using WeatherService.Domain;

namespace WeatherService.Data;

/// <summary>
/// Loads the weather stations that should be processed, from envdata: a forecast run claims the stations with the
/// oldest forecast (<c>sp_station_weather_claim</c>), any other run takes a random sample
/// (<c>sp_station_weather_due</c>). Both read <c>v_station_weather_due</c> (port of MSSQL <c>vwWeatherForecastToDay</c>).
///
/// <para><strong>This class holds no station cap of its own.</strong> The caller
/// (<c>StationWorker</c>) passes the limit, which is the provider's remaining daily budget
/// (<c>Weather:Worker:DailyLimit:*</c>, enforced across restarts by <c>WeatherApiUsageTracker</c>).
/// Two unused constants — a 1,400 "default" and a 900 "Weather.gov" limit — used to sit here and
/// shadowed the real knob; they were dead (nothing called the overloads that read them) and are
/// removed so there is exactly one place that decides how many stations a pass may fetch.</para>
/// </summary>
public class WeatherStationRepository
{
    private const string FindSupportedStationsSql = """
        CALL sp_station_weather_due(@country, @limit)
        """;

    private const string ClaimStationsForForecastSql = """
        CALL sp_station_weather_claim(@country, @provider, @limit)
        """;

    private const string CountSupportedStationsSql = """
        SELECT COUNT(1)
        FROM v_station_weather_due
        WHERE country = @country
        """;

    private readonly ISqlConnectionFactory _connectionFactory;

    public WeatherStationRepository(ISqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <summary>
    /// Stations for one country, capped at <paramref name="limit"/> — supplied by the caller from the
    /// provider's remaining daily budget.
    /// </summary>
    public virtual Task<IReadOnlyList<StationRef>> FindSupportedStationsAsync(
        string country, int limit, CancellationToken ct = default) =>
        LoadStationsAsync(FindSupportedStationsSql, country, provider: null, limit, ct);

    /// <summary>
    /// Stations for one forecast run, the oldest forecast first, recorded as taken by <paramref name="provider"/>. Runs
    /// that start at the same time (Java and C#, several providers) therefore take different stations. Only for a
    /// provider that delivers a forecast, and never for a single-station request.
    /// </summary>
    public virtual Task<IReadOnlyList<StationRef>> ClaimStationsForForecastAsync(
        string country, string provider, int limit, CancellationToken ct = default) =>
        LoadStationsAsync(ClaimStationsForForecastSql, country, provider, limit, ct);

    private async Task<IReadOnlyList<StationRef>> LoadStationsAsync(
        string sql, string country, string? provider, int limit, CancellationToken ct)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be positive");
        }

        var stations = new List<StationRef>();

        await using var connection = await _connectionFactory.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.Text;
        command.CommandText = sql;
        command.Parameters.Add("@limit", MySqlDbType.Int32).Value = limit;
        command.Parameters.Add("@country", MySqlDbType.VarChar, 2).Value = country;
        if (provider is not null)
        {
            command.Parameters.Add("@provider", MySqlDbType.VarChar, 32).Value = provider;
        }

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        int mliOrdinal = reader.GetOrdinal("mli");
        int latOrdinal = reader.GetOrdinal("lat");
        int lonOrdinal = reader.GetOrdinal("lon");
        int stateOrdinal = reader.GetOrdinal("state");

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            stations.Add(new StationRef(
                reader.IsDBNull(mliOrdinal) ? string.Empty : reader.GetString(mliOrdinal),
                reader.IsDBNull(latOrdinal) ? 0d : Convert.ToDouble(reader.GetValue(latOrdinal)),
                reader.IsDBNull(lonOrdinal) ? 0d : Convert.ToDouble(reader.GetValue(lonOrdinal)),
                reader.IsDBNull(stateOrdinal) ? string.Empty : reader.GetString(stateOrdinal)));
        }

        return stations;
    }

    /// <summary>
    /// How many stations the view holds for a country, independent of any per-cycle limit. Used to
    /// size the daily API reservation before any station is loaded.
    /// </summary>
    public virtual async Task<int> CountSupportedStationsAsync(string country, CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.Text;
        command.CommandText = CountSupportedStationsSql;
        command.Parameters.Add("@country", MySqlDbType.VarChar, 2).Value = country;

        object? count = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return count is null or DBNull ? 0 : Convert.ToInt32(count);
    }
}
