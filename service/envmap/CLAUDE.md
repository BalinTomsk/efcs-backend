# envmap (C# / .NET 10) — Agent Context

The map service on **csnode**. It is the only code that talks to the MySQL `envmap` database (debian-mysql droplet,
`envfish-db/mysql/envmap`). Five surfaces, all under `/api/v1/envmap/`:

1. **Map layers of `Resources/wfRiverViewer.aspx`** (read): water-body contours (`Lake_Shape`: river centre lines,
   lake outlines), dams and waterfalls — per water body and per map box; depth contours (`lake_depth`) per water body.
2. **Attachments of `Editor/LakeMap.aspx`** (CRUD on `lake_map`): list, one item, file bytes, create, update, delete.
   envmap is the master of `lake_map` for this path (envfish-db `script02_Proc.sql`, `sp_lake_map_*`).
3. **Documents of a water body** (`LakeDocumentController`, envmap-only table `lake_doc`): list, one item, file bytes,
   create, delete (`sp_lake_doc_*`). File rules: `Maps/DocumentFileTypes.cs`.
4. **Regulation-zone shapes** (`RegulationZoneController`, envmap-only table `regulation_zone`): list, one zone as
   GeoJSON, create, update, delete (`sp_regulation_zone_*`). Shape rules: `Maps/RegulationZoneShape.cs`. docapi lets
   only admins call these routes, reads included.
5. **Map-zone shapes** (`MapZoneController`, envmap-only table `map_zone`): administrative areas that fishing
   regulations name (country, state / province, region, county, municipality): list, areas at a point, one area as GeoJSON,
   create, update, delete (`sp_map_zone_*`). Same shape rules; admins only through docapi.

**Caller chain:** frontend → cproxy → **docapi** → envmap. docapi is the only caller; it keeps the public routes, the
admin-role check for writes and any cache. History: `CHANGELOG.md`. Local runbook with host details: `docs/do-update.md`
(the `docs/` folder is git-ignored).

## Rules

- **DO NOT COMMIT / PUSH / open-merge-close PRs without explicit user permission.**
- **`/api/v1/envmap/` is never routed by cproxy.** Writes trust their caller. The host port (8094) is bound to
  localhost + the csnode VPC address only.
- **Never call docapi from here.** The dependency is one-way: docapi → envmap.
- **No table access.** Reads only through the `fn_*` functions, writes only through `sp_lake_map_insert/update/delete`,
  `sp_lake_doc_insert/delete`, `sp_regulation_zone_insert/update/delete` and `sp_map_zone_insert/update/delete`
  (`envfish-db/mysql/envmap`, test-first there: `UNIT_TESTS/unit_test@EnvmapWrite.sql`). A new read or write is a new
  database object there first, then a store method here.
- **envmap replicates two-way** (droplet ↔ local mysql-local, `envfish-db/mysql/envmap/replication/README.md`). A write
  on either copy reaches the other; envmap DDL must run with `USE envmap` as default database.
- **Check input before the database** (GUID ids, box rules of the box functions, `limit`, `detail`, LakeMap file rules),
  so bad input is a 400 and never a fault that counts against the breaker. The database down is a 503, never a 500.
- **LakeMap rules stay in step** with `fishfind-frontend/aspnet/Editor/LakeMap.aspx.cs` (extensions → type, kind rules)
  and `Editor/HandlerImage.ashx.cs` (MIME type, inline or download): `Maps/MapFileTypes.cs`.
- **csnode is small**: memory cap 160 MB, `DOTNET_GCHeapHardLimit=0x6400000`, workstation GC, the 150 MB free-memory
  guard of the swap script. Files are at most `EnvMap__MaxFileBytes` (10 MB).
- **Validate SQL against a real engine** (`MySqlEngineTests` with `ENVMAP_TEST_MYSQL`). A fake store never parses SQL.
- Keep docs in sync: code, `README.md` (endpoint table), and `CHANGELOG.md` under `[Unreleased]`. A change to a route
  shape changes docapi's caller too.
- Give variables, functions, modules, etc. names that unambiguously indicate their purpose
- Use ASD-STE100 for instructions and answers

## Build & test

No .NET 10 SDK on CTRL: build and test in the SDK container (from this folder, Git Bash):

```bash
MSYS_NO_PATHCONV=1 docker run --rm --network container:mysql-local \
  -e "ENVMAP_TEST_MYSQL=Server=127.0.0.1;Port=3306;Database=envmap;User ID=root;Password=<local root>;SslMode=None" \
  -v "$(pwd -W):/src" -w /src -v envmap-nuget:/root/.nuget/packages mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet run --project EnvMap.Tests -c Release
```

Without `ENVMAP_TEST_MYSQL` the real-engine tests return at once (they pass without checking anything).
