# Changelog

## [Unreleased]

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
