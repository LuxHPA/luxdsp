using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Impulses;
using LuxDsp.Server.Data;

namespace LuxDsp.Server.Tests;

/// <summary>
/// An impulse file has a channel count with a default channel map
/// </summary>
public sealed class ImpulseChannelTests
{
    #region Public methods

    /// <summary>
    /// A text impulse of 1, 2 or 4 columns is created; one of 3 or 5 columns is refused
    /// by the decoder
    /// </summary>
    /// <param name="columns">The columns of the file</param>
    /// <param name="accepted">Whether the impulse is created</param>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task ChannelCountsWithoutADefaultMapAreRefused(int columns, bool accepted)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"luxdsp-impulse-channels-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Database database = new Database(Path.Combine(directory, "luxdsp.sqlite3"));
            await Schema.CreateAsync(database);
            SoxEngine sox = await SoxEngine.VerifyAsync(Path.Combine(directory, "missing-sox"), CancellationToken.None);
            ImpulseLibrary library = new ImpulseLibrary(database, directory, sox, NullLogger.Instance);
            string line = string.Join(", ", Enumerable.Repeat("0.5", columns));
            byte[] body = Encoding.UTF8.GetBytes($"{line}\n{line}\n");
            Upload upload = new Upload("impulse.txt", UploadFormat.Text, 48_000);

            if (accepted)
            {
                FirImpulse impulse = await library.CreateAsync("Impulse", upload, body, CancellationToken.None);
                Assert.Equal(columns, impulse.Channels);
            }
            else
            {
                EngineError refused = await Assert.ThrowsAsync<EngineError>(() => library.CreateAsync("Impulse", upload, body, CancellationToken.None));
                Assert.Equal("invalid_impulse", refused.Code);
                Assert.Equal("channel_count", refused.Parameters!["reason"]);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    #endregion
}
