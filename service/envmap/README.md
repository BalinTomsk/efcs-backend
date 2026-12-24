# envmap

The FishFind map service on csnode (C# / .NET 10). The only code with access to the MySQL `envmap` database. It serves
the map layers of the river viewer (water-body contours, dams, waterfalls) and the read/write API of the lake "Maps"
editor (attachments in `lake_map`). Internal: docapi calls it (frontend → cproxy → docapi → envmap); cproxy never
routes `/api/v1/envmap/`.

All JSON answers use the platform envelope `{ data, error, meta }`. Errors: 400 `invalid_request`, 404 `not_found`,
409 `conflict`, 503 `unavailable` (with `Retry-After: 30`).

| Method | Path (under `/api/v1/envmap`) | Database object | Notes |
|--------|------|------|------|
| GET | `/lake/{lakeId}/shapes[?detail=N]` | `fn_lake_shape_geojson` | GeoJSON FeatureCollection; `features: []` when none. `detail` ≈ vertices to keep |
| GET | `/lake/{lakeId}/depth[?detail=N][&limit]` | `fn_lake_depth_geojson` | depth contours inside the lake outline, shallowest first; `features: []` when none. `detail` = steps across the lake to keep, `limit` 1..2000 (default 600, longest first), `truncated` (always for the Great Lakes, with no features) |
| GET | `/shapes?west&south&east&north&zoom[&limit]` | `fn_shapes_bbox_geojson` | box ≤ 5°, lat −85..85, zoom 0..22, limit 1..2000 |
| GET | `/lake/{lakeId}/barriers` | `fn_lake_barriers_json` | `{lakeId, waterfalls:[…], dams:[…]}` |
| GET | `/barriers?west&south&east&north[&limit]` | `fn_barriers_bbox_geojson` | dams + waterfalls as GeoJSON points |
| GET | `/lake/{lakeId}/maps` | `fn_lake_map_list_json` | attachments, oldest first, no bytes; adds `typeName`, `kindName`, `hasFile` |
| GET | `/lake/{lakeId}/maps/{mapId}` | `fn_lake_map_list_json` | one attachment |
| GET | `/lake/{lakeId}/maps/{mapId}/file` | `fn_lake_map_pic_size`, `fn_lake_map_pic_part` | bytes in 2 MiB parts; images/PDF inline, other formats as a download |
| POST | `/lake/{lakeId}/maps` | `sp_lake_map_insert` | 201 `created`, or 200 `existing` (same file/link already attached) |
| PUT | `/lake/{lakeId}/maps/{mapId}` | `sp_lake_map_update` | no `data` keeps the stored file; 404, 409 duplicate |
| DELETE | `/lake/{lakeId}/maps/{mapId}` | `sp_lake_map_delete` | 404 when not an attachment of this water body |
| GET | `/lake/{lakeId}/documents` | `fn_lake_doc_list_json` | documents, oldest first, no bytes; adds `typeName`, `contentType` |
| GET | `/lake/{lakeId}/documents/{documentId}` | `fn_lake_doc_list_json` | one document |
| GET | `/lake/{lakeId}/documents/{documentId}/file` | `fn_lake_doc_file_part` | bytes in 2 MiB parts; PDF and plain text inline, other formats as a download |
| POST | `/lake/{lakeId}/documents` | `sp_lake_doc_insert` | 201 `created`, or 200 `existing` (same file already attached) |
| DELETE | `/lake/{lakeId}/documents/{documentId}` | `sp_lake_doc_delete` | 404 when not a document of this water body |
| GET | `/zones[?country=CA[&state=ON]]` | `fn_regulation_zone_list_json` | regulation zones by country, state, zone; no shape; `bbox` [w, s, e, n] |
| GET | `/zones/at?lon&lat[&country&state]` | `fn_regulation_zone_at_json` | every zone containing the point (zones may overlap: border waters, special areas); filter by the point's country / state |
| GET | `/zones/{zoneId}` | `fn_regulation_zone_geojson` | one zone as a GeoJSON Feature with its shape |
| POST | `/zones` | `sp_regulation_zone_insert`, `fn_regulation_zone_overlaps_json` | 201 `created` + `overlaps` warning; 409 when the zone of that country/state is stored; 400 invalid shape |
| PATCH | `/zones/{zoneId}` | `sp_regulation_zone_update` | given fields only; 404, 409 duplicate, 400 invalid shape |
| DELETE | `/zones/{zoneId}` | `sp_regulation_zone_delete` | 404 when unknown |
| GET | `/map-zones[?country&state&level&county&q&limit]` | `fn_map_zone_list_json` | administrative areas (country, state, region, county, municipality); no shape; `bbox`; `limit` 1..5000 (500) |
| GET | `/map-zones/at?lon&lat[&country&level]` | `fn_map_zone_at_json` | every area containing the point, country down to municipality |
| GET | `/map-zones/{zoneId}` | `fn_map_zone_geojson` | one area as a GeoJSON Feature with its shape |
| POST | `/map-zones` | `sp_map_zone_insert` | 201 `created`; 409 when the area is stored; 400 names do not fit the level / invalid shape |
| PATCH | `/map-zones/{zoneId}` | `sp_map_zone_update` | given fields only; 404, 409 duplicate, 400 level / shape |
| DELETE | `/map-zones/{zoneId}` | `sp_map_zone_delete` | 404 when unknown |
| GET | `/ping` | `SELECT 1` | 503 when MySQL does not answer |
| GET | `/health` (port 8080) | — | `{status, version, uptime}` |
| GET | `/health/live`, `/health/ready`, `/metrics` | — | port 8081 only (never publish) |

Write body (POST/PUT), the fields of the editor:

```json
{ "kind": 1, "label": "depth-chart.pdf", "data": "<base64>", "source": "MNR", "author": "",
  "link": "", "location": "", "lat": 45.5, "lon": -79.1, "tag": null, "stamp": "2026-12-01T00:00:00Z" }
```

Rules from `Editor/LakeMap.aspx`: a file wins over a link; the `label` extension must be one of jpg, jpeg, png, gif, bmp,
tif, tiff, webp, pdf, doc, docx, xls, xlsx, kml, kmz, geojson, json, gpx and sets the format; a file with kind 4 (Link)
is stored as kind 8 (Image); without `data` the entry is a link (type 0, kind 4) and needs an http(s) `link`. `kind`:
1 map, 2 document, 4 link, 8 image (default 8). Files at most 10 MB (`EnvMap__MaxFileBytes`).

Document body (POST `/lake/{lakeId}/documents`):

```json
{ "name": "survey-2024.pdf", "data": "<base64>", "title": "Depth survey", "source": "MNR", "author": "",
  "stamp": "2026-12-01T00:00:00Z" }
```

Document rules (`Maps/DocumentFileTypes.cs`): the `name` extension must be one of pdf, doc, docx, odt, rtf, txt, text,
log, md, markdown, csv, tsv, xml, json, yaml, yml, and the bytes must match it (PDF, OLE, ZIP and RTF signatures; text
formats valid UTF-8 without NUL bytes). HTML and SVG are refused. A path in `name` is cut to its last part. The same
bytes twice on one water body are one document. Files at most 10 MB (`EnvMap__MaxFileBytes`). Documents are in the
envmap-only table `lake_doc`; `sp_merge_lakes` moves them with the other water-body rows.

Regulation-zone body (POST `/zones`, PATCH `/zones/{zoneId}`; docapi lets only admins call these routes):

```json
{ "country": "CA", "state": "ON", "zone": 10, "name": "FMZ 10", "source": "https://geohub.lio.gov.on.ca/...",
  "geometry": { "type": "MultiPolygon", "coordinates": [[[[-80.1, 45.0], [-79.0, 45.0], [-79.0, 46.2], [-80.1, 45.0]]]] } }
```

Zone rules (`Maps/RegulationZoneShape.cs`, `RegulationZoneController`): `zone` is the number stored in MSSQL
`dbo.Tributaries.zone` (1..9999); one row per (country, state, zone), so sub-zones that share a number are one
MultiPolygon. `geometry` is GeoJSON in [longitude, latitude]: a Polygon, a MultiPolygon, a Feature with one, or a
FeatureCollection of polygon features (they become one MultiPolygon); it may also come as a string that holds the
GeoJSON. Heights are dropped and open rings closed; the database refuses a shape that is not valid (a ring that
crosses itself). At most `EnvMap__MaxFileBytes` characters of GeoJSON. PATCH: a missing or null field keeps the stored
value, an empty `name` / `source` clears it, a new geometry sets the stamp.

Zones may overlap, within one jurisdiction (a special area on a regular zone) and across the border (an Ontario FMZ
and a New York DEC region on Lake Ontario both carry number 6). Nothing refuses an overlap. A create or update answers
with `overlaps` (the stored zones, any country, that share area with it; edge neighbours do not count) as a warning,
and `/zones/at` returns every zone at a point. To find the zone of a source / mouth, give the point's country and
state (`dbo.Tributaries.state`): the zone number only means something inside one jurisdiction. Zones are in the envmap-only table
`regulation_zone`.

Map-zone body (POST `/map-zones`, PATCH `/map-zones/{zoneId}`; docapi lets only admins call these routes). A map zone
is an administrative area that fishing regulations name, at one of four levels:

```json
{ "level": "county", "country": "US", "state": "AL", "county": "Bibb", "code": "01007", "name": "Bibb County",
  "source": "https://www2.census.gov/geo/tiger/...", "geometry": { "type": "Polygon", "coordinates": [[[-87.4, 32.8], ...]] } }
```

| `level` | names that must be set |
|---|---|
| `country` | `country` only |
| `state` | `country`, `state` |
| `region` | `country`, `state`, `region` (an area above the counties, e.g. a Quebec administrative region) |
| `county` | `country`, `state`, `county` |
| `municipality` | `country`, `state`, `municipality`; `county` optional (the county it is in) |

One row per (level, country, state, region, county, municipality); names compare case-insensitive. `code` is the official code
when there is one (US FIPS, StatCan CDUID / CSDUID). `geometry` follows the regulation-zone rules above. PATCH: a missing
or null field keeps the stored value; an empty `state`, `region`, `county`, `municipality`, `code`, `name` or `source` clears it;
the names must still fit the level. Areas of different levels nest; `/map-zones/at` returns all of them at a point.
Areas are in the envmap-only table `map_zone`.

Configuration (env file, `enc:v1:` values allowed with `FF_MASTER_KEY_FILE`): `MYSQL_ENVMAP_URL` (JDBC URL or
MySqlConnector string), `MYSQL_ENVMAP_USERNAME`, `MYSQL_ENVMAP_PASSWORD`; the `RABBITMQ_*` / `STATUS_*` keys for the
admin status page. See `.env.example`.

Build and test: see `CLAUDE.md`.
