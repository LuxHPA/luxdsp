// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Players;
using LuxDsp.Server.Api;
using LuxDsp.Server.Data;
using LuxDsp.Sources;
using LuxHPA.Api;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace LuxDsp.Server.Logging;

/// <summary>
/// The server's own log: stdout, the file at <c>LUXDSP_LOG_FILE</c> when set and the recent lines kept in memory
/// for the API receive the same events, under one filter that can change while the server runs. The lines the players
/// send go to stdout and the file too, marked with their player, and each player keeps its own recent lines in memory,
/// whether it is connected or not. A <see cref="LimitedLine"/> goes the first time for its reason within
/// <see cref="LimitPeriod"/>; the next ones are counted and summed up in one line once the period ends
/// </summary>
public sealed class ServerLog : ILoggerProvider, ISupportExternalScope
{
    #region Constants

    /// <summary>
    /// Lines kept in memory, of the server and of each player; older ones are dropped
    /// </summary>
    private const int RetainedLines = 2000;

    /// <summary>
    /// Longest message kept, in UTF-8 bytes
    /// </summary>
    private const int MaxMessageBytes = 16 * 1024;

    /// <summary>
    /// The component of the lines the server adds to the log of a player
    /// </summary>
    private const string PlayerLogComponent = "luxdsp";

    /// <summary>
    /// Field that ties an event, or any scope around it, to a player
    /// </summary>
    private const string PlayerField = "player_id";

    /// <summary>
    /// The variable whose filter, when set, holds the log level for the whole run
    /// </summary>
    private const string LevelVariable = "LUXDSP_LOG_LEVEL";

    /// <summary>
    /// The target of the server's own code in the filter directives
    /// </summary>
    private const string ServerTarget = "luxdsp";

    /// <summary>
    /// Most reasons of limited lines followed at once
    /// </summary>
    private const int MaxReasons = 1024;

    #endregion

    #region Fields

    /// <summary>
    /// Guards the lines, the level and the writes to the outputs
    /// </summary>
    private readonly Lock _lock = new Lock();

    /// <summary>
    /// The recent lines, for the API
    /// </summary>
    private readonly Queue<ServerLogLine> _lines = new Queue<ServerLogLine>();

    /// <summary>
    /// The recent lines of each player, by player id, for the API
    /// </summary>
    private readonly Dictionary<string, PlayerArchive> _players = new Dictionary<string, PlayerArchive>(StringComparer.Ordinal);

    /// <summary>
    /// The log file, if the log has one
    /// </summary>
    private readonly LogFile? _file;

    /// <summary>
    /// The reasons of the limited lines in their period and the lines counted, under <see cref="_lock"/>; at most
    /// <see cref="MaxReasons"/>, since the peers of the reasons come from outside
    /// </summary>
    private readonly Dictionary<string, Burst> _bursts = new Dictionary<string, Burst>(StringComparer.Ordinal);

    /// <summary>
    /// Sums up the limited lines every second, for the life of the process
    /// </summary>
    private readonly Timer _summaries;

    /// <summary>
    /// The scopes around the events, which may name their player
    /// </summary>
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    /// <summary>
    /// The sequence of the last line
    /// </summary>
    private ulong _latest;

    /// <summary>
    /// The filter in force
    /// </summary>
    private volatile LogFilter _filter;

    /// <summary>
    /// The single level in force, or <see langword="null"/> while a <c>LUXDSP_LOG_LEVEL</c> filter applies
    /// </summary>
    private ServerLogLevel? _level;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the log
    /// </summary>
    /// <param name="filter">The starting filter</param>
    /// <param name="level">The single level in force, or <see langword="null"/> while a <c>LUXDSP_LOG_LEVEL</c> filter applies</param>
    /// <param name="file">The log file, or <see langword="null"/> for none</param>
    private ServerLog(LogFilter filter, ServerLogLevel? level, LogFile? file)
    {
        this._filter = filter;
        this._level = level;
        this._file = file;
        this._summaries = new Timer(_ => this.SumUp(Stopwatch.GetTimestamp()), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the log: <c>LUXDSP_LOG_LEVEL</c> sets the starting filter; without it the server's code logs at info and
    /// the libraries keep only their errors. With a file, the unhandled exceptions reach it too
    /// </summary>
    /// <param name="filePath">The path of the log file, or <see langword="null"/> for none</param>
    /// <returns>The log</returns>
    public static ServerLog Install(string? filePath)
    {
        string? variable = Environment.GetEnvironmentVariable(LevelVariable);
        LogFile? file = null;
        string? fileError = null;
        if (filePath is not null)
        {
            try
            {
                file = new LogFile(filePath);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException))
                    throw;
                fileError = error.Message;
            }
        }

        ServerLog log = new ServerLog(
            LogFilter.Parse(variable ?? $"error,{ServerTarget}=info"),
            variable is null ? ServerLogLevel.Info : null,
            file);
        ILogger logger = log.CreateLogger(typeof(ServerLog).FullName!);
        if (fileError is not null)
            logger.LogError("the log file cannot be opened path={Path} error={Error}", filePath, fileError);
        if (file is not null)
        {
            // An unhandled exception is otherwise written only to stderr, which a parent process that reads
            // the file may discard
            AppDomain.CurrentDomain.UnhandledException += (_, arguments) =>
                logger.LogError("{Exception}", arguments.ExceptionObject);
        }
        return log;
    }

    /// <summary>
    /// Lines after <paramref name="after"/>, at <paramref name="level"/> or more severe, of <paramref name="player"/>
    /// when given: the oldest <paramref name="limit"/> of them, or the newest with <paramref name="newest"/>
    /// </summary>
    /// <param name="after">The sequence the lines follow</param>
    /// <param name="limit">The most lines to return</param>
    /// <param name="level">The least severe level to return</param>
    /// <param name="player">The id of the player the lines belong to, or <see langword="null"/> for every line</param>
    /// <param name="newest">Whether to return the newest lines in place of the oldest</param>
    /// <returns>The lines and the sequence of the last line of the log</returns>
    public ServerLogPage Lines(ulong after, int limit, ServerLogLevel level, string? player, bool newest)
    {
        lock (this._lock)
        {
            IEnumerable<ServerLogLine> matching = this._lines.Where(line =>
                line.Sequence.Value > after && line.Level <= level && (player is null || line.PlayerId == player));
            IEnumerable<ServerLogLine> lines = newest ? matching.Reverse().Take(limit).Reverse() : matching.Take(limit);
            return new ServerLogPage(lines.ToList(), this._latest);
        }
    }

    /// <summary>
    /// Keeps the lines of <paramref name="batch"/> for their player and writes them, marked with the player; the lines
    /// the player dropped become a warning before them
    /// </summary>
    /// <param name="batch">The lines a player sent</param>
    public void KeepPlayerLines(PlayerLogBatch batch)
    {
        lock (this._lock)
        {
            if (!this._players.TryGetValue(batch.PlayerId, out PlayerArchive? player))
            {
                player = new PlayerArchive();
                this._players.Add(batch.PlayerId, player);
            }
            if (batch.Dropped != 0)
            {
                ReceivedLogLine first = batch.Lines.Count != 0
                    ? batch.Lines[0]
                    : new ReceivedLogLine(0, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), LuxHPA.Protocol.Messages.LogLevel.Warn, PlayerLogComponent, string.Empty);
                this.KeepPlayerLine(batch.PlayerId, player, first with
                {
                    Level = LuxHPA.Protocol.Messages.LogLevel.Warn,
                    Component = PlayerLogComponent,
                    Message = $"{batch.Dropped} log lines dropped by the player",
                });
            }
            foreach (ReceivedLogLine line in batch.Lines)
                this.KeepPlayerLine(batch.PlayerId, player, line);
        }
    }

    /// <summary>
    /// Lines of <paramref name="playerId"/> after <paramref name="after"/>, at <paramref name="level"/> or more severe:
    /// the oldest <paramref name="limit"/> of them, or the newest with <paramref name="newest"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="after">The sequence the lines follow</param>
    /// <param name="limit">The most lines to return</param>
    /// <param name="level">The least severe level to return</param>
    /// <param name="newest">Whether to return the newest lines in place of the oldest</param>
    /// <returns>The lines and the sequence of the last line kept of the player</returns>
    public PlayerLogPage PlayerLines(string playerId, ulong after, int limit, PlayerLogLevel level, bool newest)
    {
        lock (this._lock)
        {
            if (!this._players.TryGetValue(playerId, out PlayerArchive? player))
                return new PlayerLogPage(playerId, [], 0);
            IEnumerable<PlayerLogLine> matching = player.Lines.Where(line => line.Sequence.Value > after && line.Level <= level);
            IEnumerable<PlayerLogLine> lines = newest ? matching.Reverse().Take(limit).Reverse() : matching.Take(limit);
            return new PlayerLogPage(playerId, lines.ToList(), player.Latest);
        }
    }

    /// <summary>
    /// Applies the level last saved, unless <c>LUXDSP_LOG_LEVEL</c> sets the filter
    /// </summary>
    /// <param name="store">The store of the level</param>
    public async Task RestoreLevelAsync(ServerLogLevelStore store)
    {
        if (this.Level is null)
            return;

        if (await store.LoadAsync() is ServerLogLevel stored)
            this.SetLevel(stored);
    }

    /// <summary>
    /// Saves <paramref name="level"/>, which then holds after restarts, and applies it
    /// </summary>
    /// <param name="store">The store of the level</param>
    /// <param name="level">The level to save</param>
    public async Task SaveLevelAsync(ServerLogLevelStore store, ServerLogLevel level)
    {
        await store.SaveAsync(level);
        this.SetLevel(level);
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    /// <inheritdoc/>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => this._scopes = scopeProvider;

    /// <summary>
    /// Writes the summary of each reason whose period ended at <paramref name="now"/> with lines counted, and forgets
    /// the reasons with nothing left to sum up. The log calls it every second
    /// </summary>
    /// <param name="now">The <see cref="Stopwatch"/> timestamp the periods are measured to</param>
    public void SumUp(long now)
    {
        lock (this._lock)
        {
            foreach ((string reason, Burst burst) in this._bursts)
            {
                if (Stopwatch.GetElapsedTime(burst.Since, now) < LimitPeriod)
                    continue;
                if (burst.Count > 0)
                    this.Write(burst.Level, burst.Target, burst.Player, $"{burst.Count} more: {reason}");
                this._bursts.Remove(reason);
            }
        }
    }

    /// <summary>
    /// The log outlives the host, to report its failures: the file closes with the process
    /// </summary>
    public void Dispose()
    {
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Keeps <paramref name="line"/> in the lines of <paramref name="player"/> and writes it; under the lock
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="player">The lines of the player</param>
    /// <param name="line">The line</param>
    private void KeepPlayerLine(string playerId, PlayerArchive player, ReceivedLogLine line)
    {
        PlayerLogLevel level = EnumModels.Map<LuxHPA.Protocol.Messages.LogLevel, PlayerLogLevel>(line.Level);
        string text = $"{DateTimeOffset.FromUnixTimeMilliseconds((long)line.UnixMs):yyyy-MM-ddTHH:mm:ss.fffZ} " +
            $"{level.ToString().ToUpperInvariant(),5} player {playerId} {line.Component}: {line.Message}";

        player.Latest++;
        if (player.Lines.Count == RetainedLines)
            player.Lines.Dequeue();
        player.Lines.Enqueue(new PlayerLogLine(player.Latest, line.PlayerJiffies, line.UnixMs, level, line.Component, line.Message));
        Console.Out.WriteLine(text);
        this._file?.WriteLine(text);
    }

    /// <summary>
    /// Keeps the line and writes it to stdout and the file; under the lock
    /// </summary>
    /// <param name="level">The level of the line</param>
    /// <param name="target">The category that wrote it</param>
    /// <param name="player">The player it concerns, if any</param>
    /// <param name="message">The text of the line</param>
    private void Write(ServerLogLevel level, string target, string? player, string message)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string text = $"{now:yyyy-MM-ddTHH:mm:ss.ffffffZ} {level.ToString().ToUpperInvariant(),5} {target}: {message}";

        this._latest++;
        if (this._lines.Count == RetainedLines)
            this._lines.Dequeue();
        this._lines.Enqueue(new ServerLogLine(this._latest, now.ToUnixTimeMilliseconds(), level, target, player, message));
        Console.Out.WriteLine(text);
        this._file?.WriteLine(text);
    }

    /// <summary>
    /// Whether a line of <paramref name="reason"/> is written: the first of its period is, the next ones are counted.
    /// A new period writes first the summary of the one before, when no summary took it yet. Under the lock
    /// </summary>
    /// <param name="reason">The reason of the line</param>
    /// <param name="level">The level of the line</param>
    /// <param name="target">The category that wrote it</param>
    /// <param name="player">The player it concerns, if any</param>
    /// <returns>True when the line is written</returns>
    private bool Admits(string reason, ServerLogLevel level, string target, string? player)
    {
        long now = Stopwatch.GetTimestamp();

        if (this._bursts.TryGetValue(reason, out Burst? burst))
        {
            if (Stopwatch.GetElapsedTime(burst.Since, now) < LimitPeriod)
            {
                burst.Count++;
                return false;
            }
            if (burst.Count > 0)
                this.Write(burst.Level, burst.Target, burst.Player, $"{burst.Count} more: {reason}");
        }
        // Past the bound a reason goes unlimited until the summaries free room
        if (burst is not null || this._bursts.Count < MaxReasons)
            this._bursts[reason] = new Burst(level, target, player, now);
        return true;
    }

    /// <summary>
    /// The server's code logs at <paramref name="level"/>; the libraries keep only their errors
    /// </summary>
    /// <param name="level">The level of the server's code</param>
    private void SetLevel(ServerLogLevel level)
    {
        lock (this._lock)
        {
            this._filter = LogFilter.Parse($"error,{ServerTarget}={level.ToString().ToLowerInvariant()}");
            this._level = level;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// How long the lines of a reason are counted after the first
    /// </summary>
    public static TimeSpan LimitPeriod { get; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The single level in force; <see langword="null"/> while a <c>LUXDSP_LOG_LEVEL</c> filter applies
    /// </summary>
    public ServerLogLevel? Level
    {
        get
        {
            lock (this._lock)
            {
                return this._level;
            }
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The recent lines of a player
    /// </summary>
    private sealed class PlayerArchive
    {
        #region Properties

        /// <summary>
        /// The lines, the oldest first
        /// </summary>
        public Queue<PlayerLogLine> Lines { get; } = new Queue<PlayerLogLine>();

        /// <summary>
        /// The sequence of the last line
        /// </summary>
        public ulong Latest { get; set; }

        #endregion
    }

    /// <summary>
    /// The lines of a reason within its period
    /// </summary>
    /// <param name="level">The level of the first line</param>
    /// <param name="target">The category of the first line</param>
    /// <param name="player">The player of the first line, if any</param>
    /// <param name="since">When the first line was written, as a <see cref="Stopwatch"/> timestamp</param>
    private sealed class Burst(ServerLogLevel level, string target, string? player, long since)
    {
        /// <summary>
        /// The level of the first line
        /// </summary>
        public ServerLogLevel Level { get; } = level;

        /// <summary>
        /// The category of the first line
        /// </summary>
        public string Target { get; } = target;

        /// <summary>
        /// The player of the first line, if any
        /// </summary>
        public string? Player { get; } = player;

        /// <summary>
        /// When the first line was written, as a <see cref="Stopwatch"/> timestamp
        /// </summary>
        public long Since { get; } = since;

        /// <summary>
        /// The lines counted after the first
        /// </summary>
        public long Count { get; set; }
    }

    /// <summary>
    /// The logger of a category
    /// </summary>
    private sealed class Logger : ILogger
    {
        #region Fields

        /// <summary>
        /// The log the logger writes to
        /// </summary>
        private readonly ServerLog _log;

        /// <summary>
        /// The category as a filter and API target: lower case, with <c>::</c> between its parts
        /// </summary>
        private readonly string _target;

        #endregion

        #region Constructor

        /// <summary>
        /// Creates the logger of <paramref name="category"/>
        /// </summary>
        /// <param name="log">The log the logger writes to</param>
        /// <param name="category">The category of the logger</param>
        public Logger(ServerLog log, string category)
        {
            this._log = log;
            this._target = category.ToLowerInvariant().Replace(".", "::", StringComparison.Ordinal);
        }

        #endregion

        #region Public methods

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => this._log._scopes.Push(state);

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && this._log._filter.Enables(this._target, logLevel == LogLevel.Trace ? LogLevel.Debug : logLevel);

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!this.IsEnabled(logLevel))
                return;

            string message = formatter(state, exception);
            if (exception is not null)
                message += $" error={exception.Message}";
            string? player = (state as LimitedLine)?.Player ?? this.PlayerOf(state);
            message = Shortened(message);

            ServerLogLevel level = logLevel switch
            {
                LogLevel.Trace or LogLevel.Debug => ServerLogLevel.Debug,
                LogLevel.Information => ServerLogLevel.Info,
                LogLevel.Warning => ServerLogLevel.Warn,
                _ => ServerLogLevel.Error,
            };
            lock (this._log._lock)
            {
                if (state is LimitedLine limited && !this._log.Admits(limited.Reason, level, this._target, player))
                    return;
                this._log.Write(level, this._target, player, message);
            }
        }

        #endregion

        #region Private methods

        /// <summary>
        /// The player an event belongs to: the one its own fields name, otherwise the one of the innermost scope that
        /// names one
        /// </summary>
        /// <param name="state">The state of the event</param>
        /// <typeparam name="TState">The type of the state</typeparam>
        /// <returns>The id of the player, or <see langword="null"/> when nothing names one</returns>
        private string? PlayerOf<TState>(TState state)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> fields)
            {
                string? named = fields.FirstOrDefault(field => field.Key == PlayerField).Value?.ToString();
                if (named is not null)
                    return named;
            }

            // The scopes come from the outermost to the innermost: the last one that names a player wins
            StrongBox<string?> innermost = new StrongBox<string?>();
            this._log._scopes.ForEachScope((scope, found) =>
            {
                if (scope is not IEnumerable<KeyValuePair<string, object?>> scopeFields)
                    return;
                string? scoped = scopeFields.FirstOrDefault(field => field.Key == PlayerField).Value?.ToString();
                if (scoped is not null)
                    found.Value = scoped;
            }, innermost);
            return innermost.Value;
        }

        /// <summary>
        /// <paramref name="message"/> cut at a character boundary to <see cref="MaxMessageBytes"/> UTF-8 bytes at most
        /// </summary>
        /// <param name="message">The message</param>
        /// <returns>The message, whole when it fits</returns>
        private static string Shortened(string message)
        {
            if (Encoding.UTF8.GetByteCount(message) <= MaxMessageBytes)
                return message;
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            int end = MaxMessageBytes;
            while ((bytes[end] & 0xC0) == 0x80)
                end--;
            return Encoding.UTF8.GetString(bytes, 0, end);
        }

        #endregion
    }

    #endregion
}
