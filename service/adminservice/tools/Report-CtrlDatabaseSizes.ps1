<#
.SYNOPSIS
  Reports the sizes of the CTRL databases to dbo.DatabaseSize (stats page, "Databases and sizes"). Run once a day on CTRL.
.DESCRIPTION
  MySQL sizes (envdata, envmap, historical, geomap) come from the mysql-local container, the Qdrant size is the size of
  the F:\news_idx folder. Each is stored through dbo.sp_database_size_report. The SQL Server login is read from the
  .udl file, so no password is in this script. -WhatIf measures and shows, and writes nothing.
  adminservice reports production SQL Server, news, and the droplet's envdata and envmap.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$Udl = 'J:\envionx\fishfind\secrets\db\MSSQL.winhost\winhost.udl',
    [string]$Server,     # with -Database: use Windows authentication instead of the .udl file (tests)
    [string]$Database,
    [string]$Container = 'mysql-local',
    [string]$QdrantFolder = 'F:\news_idx'
)
$ErrorActionPreference = 'Stop'
$sizes = [ordered]@{}

$sql = "SELECT table_schema, SUM(data_length + index_length) FROM information_schema.tables " +
       "WHERE table_schema IN ('envdata','envmap','historical','geomap') GROUP BY table_schema;"
$rows = $sql | docker exec -i $Container sh -c 'MYSQL_PWD=$MYSQL_ROOT_PASSWORD mysql -uroot -N -B'
if ($LASTEXITCODE -ne 0) { Write-Warning "MySQL sizes not measured (container $Container)." }
else { foreach ($row in $rows) { $name, $bytes = $row -split "`t"; $sizes[$name] = [long]$bytes } }

if (Test-Path -LiteralPath $QdrantFolder) {
    $sizes['news_articles, news_articles_bm25'] = [long](Get-ChildItem -LiteralPath $QdrantFolder -Recurse -File -Force -ErrorAction SilentlyContinue |
        Measure-Object Length -Sum).Sum
} else { Write-Warning "Qdrant folder $QdrantFolder not found." }

if ($sizes.Count -eq 0) { throw 'Nothing was measured.' }

$builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
if ($Server) {
    $builder['Data Source'] = $Server; $builder['Initial Catalog'] = $Database; $builder['Integrated Security'] = $true
} else {
    $line = Get-Content -LiteralPath $Udl -Encoding Unicode | Where-Object { $_ -like 'Provider=*' }
    $ole = New-Object System.Data.Common.DbConnectionStringBuilder
    $ole.set_ConnectionString($line)
    foreach ($key in 'Data Source', 'Initial Catalog', 'User ID', 'Password') { $builder[$key] = $ole[$key] }
}

$connection = New-Object System.Data.SqlClient.SqlConnection($builder.ConnectionString)
$now = [DateTime]::UtcNow
try {
    $connection.Open()
    foreach ($name in $sizes.Keys) {
        $gb = '{0:N2} GB' -f ($sizes[$name] / 1GB)
        if (-not $PSCmdlet.ShouldProcess("$name = $gb", 'Store size')) { continue }
        $command = $connection.CreateCommand()
        $command.CommandType = 'StoredProcedure'
        $command.CommandText = 'dbo.sp_database_size_report'
        $command.Parameters.Add('@databaseName', 'VarChar', 64).Value = $name
        $command.Parameters.Add('@machineName', 'VarChar', 64).Value = 'CTRL'
        $command.Parameters.Add('@sizeBytes', 'BigInt').Value = $sizes[$name]
        $command.Parameters.Add('@measuredUtc', 'DateTime2').Value = $now
        "$name $gb applied=$($command.ExecuteScalar())"
    }
} finally { $connection.Dispose() }
