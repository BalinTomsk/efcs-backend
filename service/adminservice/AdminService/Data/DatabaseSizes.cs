using System.Data;
using Microsoft.Data.SqlClient;
using MySqlConnector;

namespace AdminService.Data;

/// <summary>One database adminservice measures. The names match the rows of <c>dbo.DatabaseSize</c>.</summary>
public interface IDatabaseSizeSource
{
    string Database { get; }
    string Machine { get; }

    /// <summary>Size in bytes; <c>null</c> when the server shows no tables to this account.</summary>
    Task<long?> MeasureAsync(CancellationToken cancellationToken);
}

/// <summary>Data plus log files of the database <c>DB_URL</c> points to (production).</summary>
public sealed class SqlDatabaseSizeSource(ISqlConnectionFactory connections) : IDatabaseSizeSource
{
    public string Database => "production";
    public string Machine => "Winhost";

    public async Task<long?> MeasureAsync(CancellationToken cancellationToken)
    {
        await using SqlConnection connection = await connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT SUM(CAST(size AS bigint)) * 8192 FROM sys.database_files";
        command.CommandTimeout = 30;
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as long?;
    }
}

/// <summary>Data plus indexes of the connection's own database, as MySQL reports them.</summary>
public sealed class MySqlDatabaseSizeSource(string database, string machine, string connectionString) : IDatabaseSizeSource
{
    public string Database => database;
    public string Machine => machine;

    public async Task<long?> MeasureAsync(CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using MySqlCommand command = connection.CreateCommand();
        // information_schema is the server catalogue, not an application table.
        command.CommandText = "SELECT SUM(data_length + index_length) FROM information_schema.tables WHERE table_schema = DATABASE()";
        command.CommandTimeout = 60;
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }
}

public interface IDatabaseSizeRepository
{
    /// <summary><c>false</c> when there is no row for the database, or the row holds a newer measurement.</summary>
    Task<bool> ReportAsync(string database, string machine, long sizeBytes, DateTime measuredUtc, CancellationToken cancellationToken);
}

/// <summary>Calls <c>dbo.sp_database_size_report</c> (envfish-db <c>script02_Proc.sql</c>).</summary>
public sealed class SqlDatabaseSizeRepository(ISqlConnectionFactory connections) : IDatabaseSizeRepository
{
    public async Task<bool> ReportAsync(string database, string machine, long sizeBytes, DateTime measuredUtc,
        CancellationToken cancellationToken)
    {
        await using SqlConnection connection = await connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using SqlCommand command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "dbo.sp_database_size_report";
        command.CommandTimeout = 15;
        command.Parameters.Add("@databaseName", SqlDbType.VarChar, 64).Value = database;
        command.Parameters.Add("@machineName", SqlDbType.VarChar, 64).Value = machine;
        command.Parameters.Add("@sizeBytes", SqlDbType.BigInt).Value = sizeBytes;
        command.Parameters.Add("@measuredUtc", SqlDbType.DateTime2).Value = measuredUtc;
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }
}
