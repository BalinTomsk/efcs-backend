# Changelog

## [Unreleased]

## [0.6.0] - 2026-12-22

- **New: `GET /lake/{lakeId}/depth[?detail=&limit=]`**, the depth contours (isolines) of one water body for the river
  viewer map, from `fn_lake_depth_geojson` (envfish-db; it must exist on the database before this version runs).
  GeoJSON FeatureCollection with `source`, `yearFrom`, `yearTo`, `maxDepthM`, `truncated`; each feature has
  `depthM`, `kind` (`line` / `area`), `year`. Empty `features` when the water body has no outline or no contours.

## [0.5.0] - 2026-12-09

- **Map zones: new level `region`** (an area of a state / province above its counties, e.g. a Quebec administrative
  region): `country`, `state`, `region` are set, no county / municipality. Body field `region` on POST / PATCH (empty
  clears it on PATCH); list and at-point items carry `region`, ordered country, state, region, county, municipality.
  Needs envfish-db `load/map_zone_region_upgrade.sql` on the envmap database first (`sp_map_zone_insert` / `_update`
  take `p_region` after `p_state`, so 0.4.0 cannot write map zones once it is applied).

## [0.4.0] - 2026-12-09

- **New: map-zone shapes** (administrative areas that fishing regulations name). `MapZoneController` under
  `/api/v1/envmap/map-zones`: list (filter by country, state, level, county, part of a name; `limit` 1..5000, default
  500; no shape, with `bbox`), `GET /map-zones/at?lon&lat[&country&level]` (every area at a point, country down to
  municipality), one area as a GeoJSON Feature, create, update (PATCH, given fields only), delete. `level` is
  `country`, `state`, `county` or `municipality` and fixes which names are set. Shapes use the regulation-zone rules
  (`RegulationZoneShape`). Storage: new envmap-only table `map_zone` with `fn_map_zone_list_json`,
  `fn_map_zone_geojson`, `fn_map_zone_at_json`, `sp_map_zone_insert`, `sp_map_zone_update`, `sp_map_zone_delete`
  (envfish-db; they must exist on the database before this version runs). docapi lets only admins call these routes.

## [0.3.0] - 2026-12-09

- **New: regulation-zone shapes.** `RegulationZoneController` under `/api/v1/envmap/zones`: list (filter by country
  and state, no shape, with `bbox`), one zone as a GeoJSON Feature, create, update (PATCH, given fields only), delete.
  The shape is GeoJSON (Polygon, MultiPolygon, Feature or FeatureCollection of polygons), checked and normalised to one
  Polygon / MultiPolygon by `RegulationZoneShape` before the database. Storage: new envmap-only table
  `regulation_zone` with `fn_regulation_zone_list_json`, `fn_regulation_zone_geojson`, `fn_regulation_zone_bbox`,
  `fn_regulation_zone_shape`, `sp_regulation_zone_insert`, `sp_regulation_zone_update`, `sp_regulation_zone_delete`
  (envfish-db; they must exist on the database before this version runs). docapi lets only admins call these routes.
- **Zones may overlap** (border waters such as Lake Ontario, special areas). `GET /zones/at?lon&lat[&country&state]`
  (`fn_regulation_zone_at_json`) returns every zone that contains a point; create / update answer with an `overlaps`
  warning (`fn_regulation_zone_overlaps_json`: zones of any country that share area; edge neighbours do not count).
  Overlaps are never refused.

## [0.2.0] - 2026-12-08

- **New: documents of a water body.** `LakeDocumentController` under `/api/v1/envmap/lake/{lakeId}/documents`: list,
  one item, file bytes (2 MiB parts), add (base64 JSON body), delete. Formats: PDF, Word (doc, docx), OpenDocument
  text, RTF and UTF-8 text formats (txt, log, md, csv, tsv, xml, json, yaml); the content must match the extension;
  HTML/SVG refused. Storage: new envmap-only table `lake_doc` with `fn_lake_doc_list_json`, `fn_lake_doc_file_part`,
  `sp_lake_doc_insert`, `sp_lake_doc_delete` (envfish-db; they must exist on the database before this version runs).
  `sp_merge_lakes` also moves documents (`docsMoved`, `docsDropped`). The part streaming of map files moved to
  `FilePartStreamer`, which also sends `X-Content-Type-Options: nosniff`. docapi has no route to it yet.

## [0.1.1] - 2026-12-03

- **Fix: large map files killed the service.** `GET /lake/{lakeId}/maps/{mapId}/file` read the whole file with one
  `fn_lake_map_pic` call; MySqlConnector holds a whole row in memory, so a 26.8 MB map (Memphremagog) went over the
  160 MB container cap and the OOM killer stopped envmap (river maps lost their layers until it restarted). The file is
  now sent in 2 MiB parts: `fn_lake_map_pic_size` gives the Content-Length, then `fn_lake_map_pic_part` reads each part
  (new envfish-db functions; they must exist on the database before this version runs). A file that changes while it
  is sent aborts the response instead of a short body. Tests: a 4 MiB + 3 B file is read in 3 parts and arrives
  complete; the real-engine test checks size, parts, the end of the file and the owner check.

## [0.1.0] - 2026-12-03

- New service. Reads the map layers of `Resources/wfRiverViewer.aspx` from MySQL `envmap` (water-body contours from
  `Lake_Shape`, dams, waterfalls; per water body and per map box) and gives the attachments of `Editor/LakeMap.aspx`
  (`lake_map`) a full CRUD API through the new `sp_lake_map_insert/update/delete` procedures (envfish-db). The LakeMap
  file rules (allowed extensions, kind rules, MIME types) are ported from `LakeMap.aspx.cs` / `HandlerImage.ashx.cs`.
  Internal only: docapi is the caller; host port 8094 on localhost + the csnode VPC address. Host, configuration,
  status reporting and error envelope copied from csnews-env 0.6.0.
