namespace WeatherService.Canonical;

/// <summary>
/// How far ahead every station's forecast must reach: today and the <see cref="DaysAfterToday"/> days after it.
///
/// <para>FishFind rule: each station has a week of forecast after today. Every provider path uses this one
/// value — Open-Meteo asks for <see cref="TotalDays"/> days, Visual Crossing clips its 15-day document to it, and
/// a Weather.gov forecast (about 7 days counting today) is completed from Open-Meteo by
/// <see cref="Processing.PressureBackfill"/>.</para>
/// </summary>
public static class ForecastHorizon
{
    /// <summary>Forecast days required after today.</summary>
    public const int DaysAfterToday = 7;

    /// <summary>Forecast days counting today: the Open-Meteo <c>forecast_days</c> value.</summary>
    public const int TotalDays = DaysAfterToday + 1;

    /// <summary>True when <paramref name="forecast"/> has fewer days than the horizon requires.</summary>
    public static bool IsShort(CanonicalForecast forecast) => forecast.Days.Count < TotalDays;

    /// <summary>
    /// Returns <paramref name="forecast"/> with the days of <paramref name="extension"/> that come after its last
    /// day appended, in date order. The forecast's own days are never replaced: the extension only fills the
    /// horizon the provider does not publish. The appended days keep the forecast's provider stamp.
    /// </summary>
    public static CanonicalForecast Extend(CanonicalForecast forecast, CanonicalForecast extension)
    {
        DateOnly lastOwnDay = forecast.Days.Count == 0 ? DateOnly.MinValue : forecast.Days.Max(d => d.Date);
        List<ForecastDay> laterDays = extension.Days
            .Where(d => d.Date > lastOwnDay)
            .OrderBy(d => d.Date)
            .ToList();
        if (laterDays.Count == 0)
        {
            return forecast;
        }

        return forecast with { Days = forecast.Days.Concat(laterDays).ToList() };
    }
}
