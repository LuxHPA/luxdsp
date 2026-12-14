using Microsoft.Data.Sqlite;
using LuxDsp.Sources.Lms;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The sources of Don't Stop The Music of the LMS players, in the <c>lms_radio_sources</c> table
/// </summary>
public sealed class LmsRadioSourceStore : ILmsRadioSources
{
    #region Fields

    /// <summary>
    /// The database that holds the table
    /// </summary>
    private readonly SqliteDatabase _database;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public LmsRadioSourceStore(SqliteDatabase database)
    {
        this._database = database;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task<string?> GetAsync(string playerId, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this._database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT provider FROM lms_radio_sources WHERE player_id = $player";
        command.Parameters.AddWithValue("$player", playerId);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task SaveAsync(string playerId, string source, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this._database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = @"INSERT INTO lms_radio_sources (player_id, provider) VALUES ($player, $provider)
    ON CONFLICT (player_id) DO UPDATE SET provider = excluded.provider";
        command.Parameters.AddWithValue("$player", playerId);
        command.Parameters.AddWithValue("$provider", source);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    #endregion
}
