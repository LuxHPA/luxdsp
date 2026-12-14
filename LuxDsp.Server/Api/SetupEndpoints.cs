using Microsoft.Data.Sqlite;
using LuxDsp.Server.Security;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Api;

/// <summary>
/// The first-start state
/// </summary>
public static class SetupEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the first-start state
    /// </summary>
    /// <param name="api">The group of the public routes</param>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder session)
    {
        api.MapGetAndHead("/setup", async (HttpContext http, SqliteDatabase database) =>
        {
            await using SqliteConnection connection = await database.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT EXISTS (SELECT 1 FROM setup_state)";
            bool completed = (long)(await command.ExecuteScalarAsync())! == 1;
            return TypedResults.Json(new SetupState(http.Origin() == RequestOrigin.Proxy, !completed), ApiJsonContext.Relaxed.SetupState);
        });

        session.MapPut("/setup/wizard", async (SqliteDatabase database) =>
        {
            await using SqliteConnection connection = await database.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO setup_state (id, completed_at) VALUES (1, CURRENT_TIMESTAMP)";
            await command.ExecuteNonQueryAsync();
            return TypedResults.NoContent();
        });
    }

    #endregion
}
