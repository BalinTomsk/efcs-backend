# Changelog — env_service

All notable changes go in this file, newest first, with the reason. Format:
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Each project's version is its csproj `<Version>`.

## [Unreleased]

### Fixed
- **EnvService 0.8.0** (2026-12-30, not deployed; needs `env.sp_update_probability` with `@stations_on_day_before` in SQL
  Server first): the stored forecast score is for each station's own day, so the website's forecast map no longer shows
  tomorrow's chance in the evening. The hand-over names the stations whose date is still behind the UTC date. It also runs
  at the next poll (5 min) after a station's midnight, not only hourly, so the map moves to the new day in time. Its result
  line has `dayBefore=<stations>`. Before the station list is loaded (service start) every station counts as on the UTC
  date, and the next poll corrects it. Tests 72/72 (8 new).
- **EnvService 0.7.0** (2026-12-30, LIVE on csnode 2026-12-31 03:23 UTC; needs `env.fn_station_chance_json` in SQL Server first): in the
  evening the station list shows today's chance, not tomorrow's. `today` and `marker` of
  `GET /api/v1/env/forecast/stations` are the stored score, computed for the UTC date, so from 19:00 EST (16:00 PST) they
  were tomorrow's (measured: 89 in the list, 50 on the station screen). For the stations whose own date is still behind
  the UTC date the service now asks SQL Server for the chance of their date, with one call for the whole list; it is the
  value `week[0]` of `/forecast/plot/{sid}` has. While the dates are equal nothing changes. The stored score stays on the
  UTC date because the website's forecast map reads it. A kept answer no longer outlives a station's midnight. The body's
  shape is the same. Tests 64/64 (10 new).
- **EnvService 0.6.0** (2026-12-30, LIVE on csnode 2026-12-31 02:32 UTC): the forecast has the station's own day after 00:00 UTC. `week` of
  `GET /api/v1/env/forecast/plot/{sid}` and day 0 of `/forecast/reasoning/{sid}` now start on the station's local date;
  they started on the UTC date, so from 19:00 EST (16:00 PST) the answer began with tomorrow and had no chance for today.
  The body's shape is the same (7 days, `day` 0..6), and while the two dates are equal the answer is unchanged. In the
  evening each later date keeps its score. The zone comes from the province or state and the station's place, as in the
  Android app (`StationZone`), because `station.tz` is 0 for every US station and has no daylight saving; an unknown zone
  uses the UTC date. Not changed: the `plot` series and `calendar` (the website reads them by position) and
  `/forecast/stations` `today`, which the hand-over computes for the UTC date. Tests 54/54 (15 new).

### Added
- **EnvService 0.5.0** (2026-11-25, LIVE on csnode 06:25 UTC; CA 1,777 + US 8,876 pins, all identical to waterapi's; waterapi's 855 extra pins are stations silent 15+ days with no envdata state row): `GET /api/v1/env/stations/map?country=&state=`, the station
  map, so the portal can leave waterapi (plan step 6c, "moves the waterapi map path"; waterapi retires in step 7).
  waterapi's `/api/v1/water/station/map` body field for field (`{country, state, count, loadedUtc, stations:[{sid, key,
  lat, lon, state, stamp}]}`, `key` = sid in base 36), the same ETag shape (`"CA-ALL-<load ticks hex>-<count>"`), 304
  on `If-None-Match`, `Cache-Control: public, max-age=300`, CA and US only, the same 400 messages. Pins = the stations
  that have reported (`lastReading` not null), outside HI and PR, as `dbo.vMapView` chose; `stamp` = the last reading.
  Answered from the station cache (computed once per load), never a database read. Tests 39/39 (3 new).

### Changed
- **EnvService 0.4.1** (2026-11-25, LIVE on csnode 04:44 UTC): the forecast plot's pressure series is `pressureMm` (was
  `pressure`). The envfish-droid app reads `plot.pressure` as hPa (inHg for US stations, an hPa-sized axis), so mm
  values under the old key would be drawn as hPa; renamed, not refilled (plan decision 2), an app build that does not
  know mm shows no pressure instead of a wrong one. `units.pressure` stays `mmHg`.

### Added
- **EnvService 0.4.0** (2026-11-25, LIVE on csnode 2026-11-24 23:32 UTC): plan step 6b, the three forecast documents, the bodies docapi's
  `/api/v1/forecast/*` will return from step 6c on: `GET /api/v1/env/forecast/stations?fish=&lat=&lon=&radius=&country=&limit=`,
  `GET /api/v1/env/forecast/plot/{sid}?fish=`, `GET /api/v1/env/forecast/reasoning/{sid}?fish=&day=`. Same parameters,
  clamps and 400 / 404 rules as docapi's ForecastController. The fish half comes from SQL Server (`env.fn_forecast_stations_json`,
  `env.fn_fish_reasoning_json`, `env.fn_forecast_plot_meta_json`, through `sql-read`), the water and weather half from
  envdata: the reasoning's weather blocks (day 0 and each week day) from `v_weather_day`; the plot's 23-day series
  (today - 15 .. + 7) from `v_water_day` (daily means) and `v_weather_day`, and its 23-row calendar. Pressure in mm Hg
  (`pressure.mm`, `swingMm`, `units.pressure = "mmHg"`). Answers are kept 5 minutes (at most 2,000), and sent with
  `Cache-Control: private, max-age=300` as docapi does. Tests 36/36 (9 new); end to end on local SQL Server + MySQL.
- **EnvService 0.3.0** (2026-11-25, LIVE on csnode 2026-11-24 21:07 UTC): plan step 6a, the first public read API on port 8080, so docapi
  (and later mcp-env and the portal) can read water and weather without SQL. Station and water-body reads, all from
  MySQL `envdata` (new views `v_station_info`, `v_weather_day`):
  - `GET /api/v1/env/stations/{sid}`
  - `GET /api/v1/env/stations/{sid}/current` (newest values + flow state)
  - `GET /api/v1/env/stations/{sid}/weather?from=&to=` (daily, with the day's pressure state; at most 31 days)
  - `GET /api/v1/env/lakes/{lakeId}/stations`
  - `GET /api/v1/env/lakes/{lakeId}/weather?date=` (each station's current values and that day's weather; backs the
    river Weather tab and the catch-log weather fill)

  Metric, pressure in mm Hg, times UTC. Stations come from an in-memory cache of `v_station_info` (job `stations`, at
  startup and every 15 min; a failed refresh keeps the last snapshot; 503 until the first load), so no request scans a
  table. Per-request reads are primary-key ranges through their own Polly pipeline `sql-read` (one 250 ms retry, own
  breaker), so HTTP callers never wait for the jobs' 2 s retries and never trip the jobs' breaker. Validation comes
  first: a bad sid / lakeId / date / range is a 400 before any read. `/health/ready` also requires the cache;
  `POST /admin/run/stations` reloads it. Tests 27/27 (11 new). Verified end to end on a local envdata.
- **EnvService 0.2.0** (2026-11-25, LIVE on csnode 2026-11-24 20:33 UTC): plan step 5. After every hand-over the job runs the fish model
  on the env path: `env.sp_push_species`, then `env.sp_update_probability` (`fish_location.today` from `env.StationState`
  / `env.StationDay`). Both do nothing (-1, `probability=legacy` in the result line) until SQL Server's
  `env.Setting probability_source` is `env`; then the Java weather service's `dbo.spTotalUpdateProbability` returns at
  once. So the cut-over and its rollback are one UPDATE each, with no deploy. The job is no longer labelled shadow.
- **EnvService 0.1.0** (2026-11-25, built, not deployed): plan step 4. Two background jobs: **mirror** (SQL Server
  `env.fn_station_list()` → envdata `sp_station_mirror`, at startup and hourly) and **handover** in SHADOW mode (flow +
  pressure fills in envdata, then `v_station_state` / `v_station_day` pushed into SQL Server `env.StationState` /
  `env.StationDay` by table-valued parameter, trimmed, and the pending `job_run` cycles marked only after every push
  succeeded). The fish procedures are not run yet (the Java weather service still runs them until step 5). Ops on the
  private port: `/health/live`, `/health/ready` (both databases), `/metrics` (`env_job_runs_total`,
  `env_job_last_success_timestamp_seconds`), `GET /admin/jobs`, `POST /admin/run/{job}`. Verified end to end on local
  MySQL + SQL Server: 11,719 stations mirrored in 3.5 s, 10,030 station states pushed, a recorded cycle handed over and
  marked. Needs schema `env` in SQL Server (envfish-db, `unit_test@EnvHandOver.sql` 4/4).
- **EnvService.Migrator 0.1.0** (2026-11-25): the one-off copy of the SQL Server water/weather data into MySQL
  `envdata` (plan step 3), so `envdata` starts with the 30 days of readings the flow median needs and the current
  forecast window. Steps `stations` (`sp_station_mirror`, incl. `hasFish`), `water` (`sp_water_backfill`), `weather`
  (`sp_weather_save` with a canonical envelope per station), `fills`. Conversions pinned by `ConversionsTests`:
  `WaterData.pressure` holds mm Hg and hPa per station (> 800 = hPa: mm Hg never exceeds ~800, and a high gauge
  reports 845..885 hPa station pressure), `-999` = no reading, WaterData's
  truncated US pH is not copied. Reads SQL Server only; writes `envdata` only through procedures; idempotent.
