// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources;
using LuxHPA.RoonBroker.Raat;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Endianness = LuxHPA.Protocol.Messages.Endianness;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// The session of a player as an audio device of the Core: what the Core asks of the device becomes a command to the
/// engine
/// </summary>
internal sealed partial class RaatSession : ICommandSource, IReportSink, IVolumeReturn, IRaatPlayer
{
    #region Constants

    /// <summary>
    /// How far from the sample heard at the stop, in milliseconds, the Core may resume for the player to go on with the
    /// audio it holds; beyond it the track starts again from the sample
    /// </summary>
    private const int ResumeToleranceMs = 50;

    #endregion

    #region Static fields

    /// <summary>
    /// The formats a device takes: the raw PCM and DSD the engine reads
    /// </summary>
    private static readonly RaatFormat[] s_formats =
    [
        .. from rate in SourceFormat.PcmRatesHz
           from bits in new[] { 16, 24, 32 }
           from channels in new[] { 1, 2 }
           select new RaatFormat(false, (int)rate, bits, channels),
        .. from rate in SourceFormat.DsdRatesHz
           select new RaatFormat(true, (int)rate, 1, 2),
    ];

    #endregion

    #region Fields

    /// <summary>
    /// The player
    /// </summary>
    private readonly PlayerIdentity _player;

    /// <summary>
    /// What the device keeps between the sessions
    /// </summary>
    private readonly RaatDeviceState _state;

    /// <summary>
    /// The curve of the volumes the Core sets
    /// </summary>
    private readonly VolumeCurve _volumeCurve;

    /// <summary>
    /// The endpoint that shows the device
    /// </summary>
    private readonly RaatEndpoint _endpoint;

    /// <summary>
    /// The logger
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The commands the engine has not taken yet
    /// </summary>
    private readonly Channel<SessionCommand> _commands = Channel.CreateUnbounded<SessionCommand>();

    /// <summary>
    /// Guards the fields below, which the Core and the engine change
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// What the Core plays; <see langword="null"/> without a track in the engine
    /// </summary>
    private Playback? _playback;

    /// <summary>
    /// The last start or stop the engine took: a report belongs to the track of that command
    /// </summary>
    private SessionCommand? _taken;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the session, which gives the player the volume of the device at once
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="state">What the device keeps between the sessions</param>
    /// <param name="volumeCurve">The curve of the volumes the Core sets</param>
    /// <param name="endpoint">The endpoint that shows the device</param>
    /// <param name="logger">The logger</param>
    public RaatSession(PlayerIdentity player, RaatDeviceState state, VolumeCurve volumeCurve, RaatEndpoint endpoint, ILogger logger)
    {
        this._player = player;
        this._state = state;
        this._volumeCurve = volumeCurve;
        this._endpoint = endpoint;
        this._logger = logger;
        this.Id = RaatTransport.DeviceIdOf(player);
        this.ApplyVolume(volume => volume);
    }

    #endregion

    #region Events

    /// <inheritdoc/>
    public event Action? OutputLost;

    /// <inheritdoc/>
    public event Action? VolumeChanged;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask<SessionCommand?> NextAsync(CancellationToken cancellation)
    {
        while (await this._commands.Reader.WaitToReadAsync(cancellation))
        {
            lock (this._gate)
            {
                if (!this._commands.Reader.TryRead(out SessionCommand? command))
                    continue;

                if (command is SessionCommand.Start || command == SessionCommand.Stop)
                    this._taken = command;
                return command;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public ValueTask ReserveAsync(CancellationToken cancellation) => ValueTask.CompletedTask;

    /// <inheritdoc/>
    public void Send(SessionEvent sessionEvent, in PlaybackReport report)
    {
        lock (this._gate)
        {
            if (this._playback is not Playback playback || this._taken != playback.Command)
                return;

            // The report carries the player clock of this moment, which turns the instant of the Core into one of the player
            if (playback.State == PlaybackPhase.Preparing && sessionEvent.Kind == SessionEventKind.BufferReady
                || playback.State == PlaybackPhase.Resuming && sessionEvent.Kind == SessionEventKind.Status)
            {
                double ahead = (playback.Timestamp - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                if (ahead < 0)
                    LogLate(this._logger, this._player.Name, -ahead);

                // Zero would resume at once
                uint at = unchecked((uint)(report.PlayerJiffies + (long)Math.Round(ahead)));
                this._commands.Writer.TryWrite(new SessionCommand.Resume(at == 0 ? 1 : at));
                playback.State = PlaybackPhase.Playing;
            }
        }

        // Outside the lock, which the endpoint takes while it holds its own
        if (sessionEvent.Kind == SessionEventKind.Failed)
            this.OutputLost?.Invoke();
    }

    /// <inheritdoc/>
    public void SourceResponse(ReadOnlySpan<byte> head)
    {
    }

    /// <inheritdoc/>
    public void Metadata(ReadOnlySpan<byte> bytes)
    {
    }

    /// <inheritdoc/>
    public void RefuseTrack() => this.OutputLost?.Invoke();

    /// <inheritdoc/>
    public void Ir(uint code, uint playerJiffies)
    {
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        this._commands.Writer.TryComplete();
        this._endpoint.Remove(this);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SetUpAsync(RaatFormat format, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task TearDownAsync()
    {
        lock (this._gate)
            this.StopTrack();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Start(RaatStream stream, long sample, long timestamp)
    {
        RaatFormat format = stream.Format;
        lock (this._gate)
        {
            if (this._playback is Playback paused
                && paused.State == PlaybackPhase.Paused
                && paused.Stream == stream
                && paused.Revision == stream.Revision
                && Math.Abs(sample - paused.Sample) <= (long)format.SampleRate * ResumeToleranceMs / 1000)
            {
                paused.Sample = sample;
                paused.Timestamp = timestamp;
                paused.State = PlaybackPhase.Resuming;
                this._commands.Writer.TryWrite(new SessionCommand.Status(0));
                return;
            }

            this.StopTrack();
            SourceFormat source = format.IsDsd
                ? new SourceFormat.RawDsd((uint)format.SampleRate)
                : new SourceFormat.Pcm(new PcmLayout((ushort)format.BitsPerSample, (uint)format.SampleRate, (ushort)format.Channels, Endianness.Little));
            Playback playback = new Playback(stream) { Sample = sample, Timestamp = timestamp, Revision = stream.Revision };
            playback.Command = new SessionCommand.Start(new TrackRequest(
                new PushedOrigin(new RaatAudio(stream, sample, next => this.UntilHeard(playback, next), this._logger)),
                source,
                Autoplay: false,
                AwaitsRelease: false));
            this._playback = playback;
            this._commands.Writer.TryWrite(playback.Command);
        }
    }

    /// <inheritdoc/>
    public void Stop()
    {
        lock (this._gate)
        {
            if (this._playback is not Playback playback)
                return;

            long heard = Stopwatch.GetTimestamp() - playback.Timestamp;
            if (playback.State != PlaybackPhase.Playing || heard < 0)
            {
                // Nothing of it was heard: there is nothing to hold in pause
                this.StopTrack();
                return;
            }

            playback.Sample += (long)((double)heard / Stopwatch.Frequency * playback.Stream.Format.SampleRate);
            playback.Revision = playback.Stream.Revision;
            playback.State = PlaybackPhase.Paused;
            this._commands.Writer.TryWrite(new SessionCommand.Pause(0));
        }
    }

    /// <inheritdoc/>
    public void SetVolume(int value) => this.ApplyVolume(volume => volume with { Value = value });

    /// <inheritdoc/>
    public void SetMute(bool muted) => this.ApplyVolume(volume => volume with { IsMuted = muted });

    /// <summary>
    /// Sets the volume of the device, which the Core then shows; a muted device stays muted, and gives the player the
    /// volume once the Core unmutes it
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>The volume</returns>
    public int? Send(int volume)
    {
        this.SetVolume(volume);
        return volume;
    }

    /// <summary>
    /// Makes the zone of the player private or not. A change stops its playback.
    /// </summary>
    /// <param name="isPrivate">Whether to make it private</param>
    /// <returns><see langword="false"/> once the session is closed</returns>
    public bool SetPrivate(bool isPrivate) => this._endpoint.SetPrivate(this, isPrivate);

    #endregion

    #region Private methods

    /// <summary>
    /// How long until a sample must be heard
    /// </summary>
    /// <param name="playback">The track of the sample</param>
    /// <param name="sample">The sample</param>
    /// <returns>The time, negative when it has passed; <see langword="null"/> in pause</returns>
    private TimeSpan? UntilHeard(Playback playback, long sample)
    {
        lock (this._gate)
        {
            if (playback.State == PlaybackPhase.Paused)
                return null;

            return Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), playback.Timestamp)
                + TimeSpan.FromSeconds((double)(sample - playback.Sample) / playback.Stream.Format.SampleRate);
        }
    }

    /// <summary>
    /// Ends the track of the engine, if it has one
    /// </summary>
    private void StopTrack()
    {
        if (this._playback is null)
            return;

        this._playback = null;
        this._commands.Writer.TryWrite(SessionCommand.Stop);
    }

    /// <summary>
    /// Changes the volume of the device and gives it to the player: a muted one is silence at the same volume
    /// </summary>
    /// <param name="change">The change</param>
    private void ApplyVolume(Func<RaatVolume, RaatVolume> change)
    {
        lock (this._gate)
        {
            RaatVolume volume = change(this._state.Volume);
            uint gain = volume.IsMuted ? 0 : (uint)this._volumeCurve.GainForVolume(volume.Value);
            this._state.Volume = volume;
            this._commands.Writer.TryWrite(new SessionCommand.Volume(gain, gain, volume.Value, false));
        }

        // Outside the lock, which the endpoint takes while it holds its own
        this.VolumeChanged?.Invoke();
    }

    /// <summary>
    /// The player was ready after the instant the Core asked for
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "RAAT playback starts late player={Player} late_ms={LateMs:F0}")]
    private static partial void LogLate(ILogger logger, string player, double lateMs);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    /// <inheritdoc/>
    public Guid Id { get; }

    /// <inheritdoc/>
    public string Name => this._player.Name;

    /// <summary>
    /// Whether the player configures its own output
    /// </summary>
    public bool SelfConfigured => this._player.SelfConfigured;

    /// <summary>
    /// Whether the zone of the player is private; <see langword="null"/> once the session is closed
    /// </summary>
    public bool? IsPrivate => this._endpoint.IsPrivate(this);

    /// <inheritdoc/>
    public IReadOnlyList<RaatFormat> Formats => s_formats;

    /// <inheritdoc/>
    public RaatVolume? Volume => this._state.Volume;

    /// <inheritdoc/>
    public TimeSpan OutputDelay { get; } = TimeSpan.FromSeconds(1);

    /// <inheritdoc/>
    public JsonArray SignalPath { get; } = [];

    /// <inheritdoc/>
    public JsonObject? Configuration
    {
        get => this._state.Configuration;
        set => this._state.Configuration = value;
    }

    #endregion

    #region Nested types

    /// <summary>
    /// Where a track of the Core is
    /// </summary>
    private enum PlaybackPhase
    {
        /// <summary>
        /// The player fills its buffer
        /// </summary>
        Preparing,

        /// <summary>
        /// The player starts at the instant of the Core, or already plays
        /// </summary>
        Playing,

        /// <summary>
        /// The player holds the audio it has not played
        /// </summary>
        Paused,

        /// <summary>
        /// The player clock is asked for, to resume at the instant of the Core
        /// </summary>
        Resuming,
    }

    /// <summary>
    /// A track of the engine and the last start of the Core
    /// </summary>
    /// <param name="stream">The stream of the Core</param>
    private sealed class Playback(RaatStream stream)
    {
        /// <summary>
        /// The stream of the Core
        /// </summary>
        public RaatStream Stream { get; } = stream;

        /// <summary>
        /// The command that started the track
        /// </summary>
        public SessionCommand? Command { get; set; }

        /// <summary>
        /// The sample heard at <see cref="Timestamp"/>, or at the pause
        /// </summary>
        public required long Sample { get; set; }

        /// <summary>
        /// The <see cref="Stopwatch"/> timestamp the Core gave to the start
        /// </summary>
        public required long Timestamp { get; set; }

        /// <summary>
        /// The revision of the stream the engine reads
        /// </summary>
        public required long Revision { get; set; }

        /// <summary>
        /// Where the track is
        /// </summary>
        public PlaybackPhase State { get; set; } = PlaybackPhase.Preparing;
    }

    #endregion
}
