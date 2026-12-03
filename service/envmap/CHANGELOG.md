# Changelog

## [Unreleased]

## [0.1.0] - 2026-12-03

- New service. Reads the map layers of `Resources/wfRiverViewer.aspx` from MySQL `envmap` (water-body contours from
  `Lake_Shape`, dams, waterfalls; per water body and per map box) and gives the attachments of `Editor/LakeMap.aspx`
  (`lake_map`) a full CRUD API through the new `sp_lake_map_insert/update/delete` procedures (envfish-db). The LakeMap
  file rules (allowed extensions, kind rules, MIME types) are ported from `LakeMap.aspx.cs` / `HandlerImage.ashx.cs`.
  Internal only: docapi is the caller; host port 8094 on localhost + the csnode VPC address. Host, configuration,
  status reporting and error envelope copied from csnews-env 0.6.0.
