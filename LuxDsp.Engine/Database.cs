using Microsoft.Data.Sqlite;

namespace LuxDsp.Engine;

/// <summary>
/// The SQLite database of the server, <c>luxdsp.sqlite3</c> in the data directory
/// </summary>
public sealed class Database
{
    #region Constants

    /// <summary>
    /// How long a connection waits for a lock held by another one, in seconds
    /// </summary>
    private const int BusyWaitSeconds = 5;

    #endregion

    #region Fields

    /// <summary>
    /// The connection string every connection opens with
    /// </summary>
    private readonly string _connectionString;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the database at <paramref name="path"/>
    /// </summary>
    /// <param name="path">The database file</param>
    public Database(string path)
    {
        this._connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = BusyWaitSeconds,
            Pooling = true,
        }.ToString();
        this.Path = path;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// An open connection, with foreign keys enforced
    /// </summary>
    public async Task<SqliteConnection> OpenAsync()
    {
        SqliteConnection connection = new SqliteConnection(this._connectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>
    /// An open connection, with foreign keys enforced, for a caller that cannot wait asynchronously
    /// </summary>
    public SqliteConnection Open()
    {
        SqliteConnection connection = new SqliteConnection(this._connectionString);
        connection.Open();
        return connection;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The database file
    /// </summary>
    public string Path { get; }

    #endregion
}

/// <summary>
/// A <c>$name</c> parameter of a command
/// </summary>
/// <param name="Name">The name, with its <c>$</c></param>
/// <param name="Value">The value; <see langword="null"/> is SQL <c>NULL</c></param>
internal sealed record CommandParameter(string Name, object? Value);

/// <summary>
/// The commands of the engine's queries
/// </summary>
internal static class DatabaseCommands
{
    /// <summary>
    /// A command of <paramref name="connection"/> in <paramref name="transaction"/>, with the <c>$name</c>
    /// parameters of <paramref name="parameters"/>; a <see langword="null"/> value is SQL <c>NULL</c>
    /// </summary>
    public static SqliteCommand Command(
        this SqliteConnection connection,
        SqliteTransaction? transaction,
        string text,
        params ReadOnlySpan<CommandParameter> parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (CommandParameter parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        }
        return command;
    }
}
