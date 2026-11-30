using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WeatherService.Canonical;
using WeatherService.Configuration;
using WeatherService.Domain;
using WeatherService.Sources;

namespace WeatherService.Processing;

/// <summary>
/// Completes a forecast from Open-Meteo for a provider that sends no pressure and too few days (Weather.gov):
/// <list type="number">
///   <item>fills the missing <c>pressureHpa</c> — the FishFind pressure forecast factor needs a daily pressure
///   series for every station;</item>
///   <item>appends the Open-Meteo days after the provider's last day, so the station has a forecast for today
///   and the <see cref="ForecastHorizon.DaysAfterToday"/> days after it. Weather.gov publishes about 7 days
///   counting today, which is one day short of that rule.</item>
/// </list>
/// One Open-Meteo call (the full <see cref="OpenMeteoFetcher.FetchAsync"/> document) serves both.
///
/// <para>Best-effort by design: disabled, out of budget, or a failed call all return the forecast
/// unchanged, so an Open-Meteo problem can never cost a station its forecast. Each call is charged
/// before the fetch under <see cref="UsageKey"/>, like every other provider. The class, the ledger key and the
/// <c>OPEN_METEO_PRESSURE_*</c> settings keep their names from when pressure was the only thing filled, so the
/// environment contract and the usage ledger do not change.</para>
///
/// <para>Mirrors <c>com.fishfind.weather.service.PressureBackfill</c> (the horizon extension is not in the Java
/// service yet).</para>
/// </summary>
public class PressureBackfill
{
    /// <summary>Ledger key in <see cref="WeatherApiUsageTracker"/>, separate from the CA Open-Meteo worker.</summary>
    public const string UsageKey = "OpenMeteoPressure";

    private readonly OpenMeteoFetcher _fetcher;
    private readonly OpenMeteoConverter _converter;
    private readonly WeatherApiUsageTracker _usage;
    private readonly WorkerOptions _options;
    private readonly ILogger<PressureBackfill> _log;

    public PressureBackfill(
        OpenMeteoFetcher fetcher,
        OpenMeteoConverter converter,
        WeatherApiUsageTracker usage,
        IOptions<WorkerOptions> options,
        ILogger<PressureBackfill> log)
    {
        _fetcher = fetcher;
        _converter = converter;
        _usage = usage;
        _options = options.Value;
        _log = log;
    }

    /// <summary>
    /// Returns the forecast with missing <c>pressureHpa</c> filled and the days after its last day appended,
    /// where Open-Meteo has them.
    /// </summary>
    public virtual async Task<CanonicalForecast> FillAsync(
        CanonicalForecast forecast, StationRef station, CancellationToken ct = default)
    {
        if (!_options.PressureBackfill.Enabled
            || (!PressureFill.AnyMissing(forecast) && !ForecastHorizon.IsShort(forecast)))
        {
            return forecast;
        }

        if (!await _usage.TryConsumeAsync(
                UsageKey, DateOnly.FromDateTime(DateTime.Now), _options.PressureBackfill.DailyLimit, ct)
            .ConfigureAwait(false))
        {
            _log.LogDebug("Open-Meteo budget spent; saving the forecast as the provider sent it. station={Mli}",
                station.Mli);
            return forecast;
        }

        string json;
        try
        {
            json = await _fetcher.FetchAsync(station.Latitude, station.Longitude, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning("Open-Meteo backfill failed; saving the forecast as the provider sent it. station={Mli} error={Error}",
                station.Mli, ex.Message);
            return forecast;
        }

        CanonicalForecast filled = PressureFill.Fill(forecast, PressureFill.DailyPressure(json));
        try
        {
            filled = ForecastHorizon.Extend(filled, _converter.Convert(json, station.Mli));
        }
        catch (ForecastConversionException ex)
        {
            // a document with pressure but no usable day still fills pressure; only the extension is lost
            _log.LogWarning("Open-Meteo document has no usable day; forecast not extended. station={Mli} error={Error}",
                station.Mli, ex.Message);
        }

        _log.LogDebug("Open-Meteo backfill done. station={Mli} days={Days} withPressure={Pressure}",
            station.Mli, filled.Days.Count, filled.Days.Count(d => d.PressureHpa is not null));
        return filled;
    }
}
