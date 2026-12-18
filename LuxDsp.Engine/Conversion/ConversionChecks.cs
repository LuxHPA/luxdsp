// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxHPA.Common.BaseModels;
using LuxHPA.Protocol.Messages;
using System.Text.Json;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// A conversion with the options and issues it has on its player
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="Conversion">The saved or received conversion</param>
/// <param name="Connected">Options and checks need the capabilities of a connected player</param>
/// <param name="Options">The valid choices with the declared capabilities; <see langword="null"/> when not connected</param>
/// <param name="Issues">Why the conversion does not hold</param>
public sealed record ConversionView(string PlayerId, PlayerConversion Conversion, bool Connected, ConversionOptions? Options, List<Issue> Issues);

/// <summary>
/// The conversion of each registered player: read, checked against its profile and the capabilities it declares,
/// and saved; and the checks of a profile assignment
/// </summary>
public sealed partial class ConversionChecks
{
    #region Fields

    /// <summary>
    /// The registry of the players and their saved settings
    /// </summary>
    private readonly PlayerRegistry _players;

    /// <summary>
    /// The profiles the players are assigned
    /// </summary>
    private readonly ProfileRepository _profiles;

    /// <summary>
    /// The Vulkan probe, which decides the chains a backend can run
    /// </summary>
    private readonly VulkanEngine _vulkan;

    /// <summary>
    /// The log of the failures
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the checks
    /// </summary>
    /// <param name="players">The registry of the players and their saved settings</param>
    /// <param name="profiles">The profiles the players are assigned</param>
    /// <param name="vulkan">The Vulkan probe, which decides the chains a backend can run</param>
    /// <param name="logger">The log of the failures</param>
    public ConversionChecks(PlayerRegistry players, ProfileRepository profiles, VulkanEngine vulkan, ILogger logger)
    {
        this._players = players;
        this._profiles = profiles;
        this._vulkan = vulkan;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The conversion context of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved settings of the player and, when it is connected, its capabilities</returns>
    /// <exception cref="EngineError"><c>not_found</c>, or an internal error when the database fails</exception>
    public async Task<ConversionContext> ContextAsync(string playerId, CancellationToken cancellation)
    {
        ConversionContext? context;
        try
        {
            context = await this._players.ConversionContextAsync(playerId, cancellation);
        }
        catch (Exception error)
        {
            if (error is not SqliteException && error is not JsonException)
                throw;
            LogContextFailed(this._logger, error.Message);
            throw EngineError.Internal();
        }
        return context ?? throw EngineError.NotFound("player");
    }

    /// <summary>
    /// Like <see cref="ContextAsync"/>, failing with <c>player_offline</c> when the player is not connected
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved settings and the capabilities of the player</returns>
    /// <exception cref="EngineError"><c>not_found</c>, <c>player_offline</c>, or an internal error</exception>
    public async Task<ConversionContext> ConnectedContextAsync(string playerId, CancellationToken cancellation)
    {
        ConversionContext context = await this.ContextAsync(playerId, cancellation);
        if (context.Capabilities is null)
            throw EngineError.Conflict("player_offline");
        return context;
    }

    /// <summary>
    /// Checks <paramref name="conversion"/> against the player's profile and, when connected, its capabilities, for
    /// the chains on <paramref name="backend"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="context">The saved settings of the player and, when it is connected, its capabilities</param>
    /// <param name="conversion">The conversion to check</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The conversion with its options and issues</returns>
    /// <exception cref="EngineError">An internal error when the assigned profile cannot be loaded</exception>
    public async Task<ConversionView> EvaluateAsync(string playerId, ConversionContext context, PlayerConversion conversion, Backend backend)
    {
        List<Issue> issues = new List<Issue>();
        if (conversion.BitPerfect && context.Profile is not null)
            issues.Add(new Issue(IssueCode.ProfileWithBitPerfect) { Field = Field.Profile });
        ChainBackend chainBackend = ChainBackend.For(backend, this._vulkan);
        ConversionOptions? options = null;
        if (context.Capabilities is Capabilities capabilities)
        {
            issues.AddRange(Conversions.Validate(conversion, capabilities, chainBackend));
            if (context.Profile is string profileId && !conversion.BitPerfect)
                issues.AddRange(await this.MissingVariantsAsync(profileId, conversion, capabilities, chainBackend));
            options = Conversions.Options(capabilities, conversion, chainBackend);
        }
        Issue.ExplainDsd(issues, context.DsdCause);
        return new ConversionView(playerId, conversion, context.Capabilities is not null, options, issues);
    }

    /// <summary>
    /// Saves the conversion of a view without issues; a connected player uses it from the next track
    /// </summary>
    /// <param name="view">The checked conversion of the player</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <exception cref="EngineError">An internal error when the conversion cannot be saved</exception>
    public async Task SaveAsync(ConversionView view, CancellationToken cancellation)
    {
        try
        {
            await this._players.SetConversionAsync(view.PlayerId, view.Conversion, cancellation);
        }
        catch (Exception error)
        {
            if (error is not SqliteException && error is not InvalidOperationException)
                throw;
            LogSaveFailed(this._logger, error.Message);
            throw EngineError.Internal();
        }
    }

    /// <summary>
    /// Why <paramref name="profileId"/> cannot be assigned to a player with <paramref name="context"/>: bit-perfect,
    /// or an impulse without the variant at a rate the conversion may run the profile at. The variants are checked
    /// only on a connected player.
    /// </summary>
    /// <param name="context">The saved settings of the player and, when it is connected, its capabilities</param>
    /// <param name="profileId">The profile to assign</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The issues; empty when the profile can be assigned</returns>
    /// <exception cref="EngineError"><c>invalid_assignment</c> when the profile does not exist, or an internal error</exception>
    public async Task<List<Issue>> AssignmentIssuesAsync(ConversionContext context, string profileId, Backend backend)
    {
        try
        {
            await this._profiles.GetAsync(profileId);
        }
        catch (EngineError)
        {
            throw EngineError.Unprocessable("invalid_assignment", new ErrorParameter("reason", "profile_not_found"));
        }
        if (context.Conversion.BitPerfect)
            return [new Issue(IssueCode.ProfileWithBitPerfect) { Field = Field.Profile }];
        if (context.Capabilities is not Capabilities capabilities)
            return [];
        return await this.MissingVariantsAsync(profileId, context.Conversion, capabilities, ChainBackend.For(backend, this._vulkan));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Issues for the FIR variants the profile lacks at the conversion's working rates
    /// </summary>
    /// <param name="profileId">The profile</param>
    /// <param name="conversion">The conversion of the player</param>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The issues; empty when the profile has every variant</returns>
    /// <exception cref="EngineError">An internal error when the profile cannot be loaded</exception>
    private async Task<List<Issue>> MissingVariantsAsync(
        string profileId,
        PlayerConversion conversion,
        Capabilities capabilities,
        ChainBackend backend)
    {
        LoadedProfile profile;
        try
        {
            profile = await this._profiles.LoadAsync(profileId);
        }
        catch (InvalidOperationException error)
        {
            LogProfileLoadFailed(this._logger, error.Message);
            throw EngineError.Internal();
        }
        using (profile.Resolver)
        {
            return profile.MissingVariants(Conversions.WorkingRates(conversion, capabilities, backend));
        }
    }

    /// <summary>
    /// Logs that the conversion of a player could not be read
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "player conversion could not be read error={Error}")]
    private static partial void LogContextFailed(ILogger logger, string error);

    /// <summary>
    /// Logs that the conversion of a player could not be saved
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "player conversion could not be saved error={Error}")]
    private static partial void LogSaveFailed(ILogger logger, string error);

    /// <summary>
    /// Logs that the profile assigned to a player could not be loaded
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "assigned profile could not be loaded error={Error}")]
    private static partial void LogProfileLoadFailed(ILogger logger, string error);

    #endregion
}
