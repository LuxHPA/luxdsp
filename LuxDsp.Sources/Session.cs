// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Sources;

/// <summary>
/// The kinds of event reported to the source
/// </summary>
public enum SessionEventKind
{
    /// <summary>
    /// The stream of the track is connected
    /// </summary>
    SourceConnected,

    /// <summary>
    /// The player holds enough audio to start on the source's command
    /// </summary>
    BufferReady,

    /// <summary>
    /// Playback started
    /// </summary>
    Started,

    /// <summary>
    /// Playback resumed
    /// </summary>
    Resumed,

    /// <summary>
    /// The whole source has been read
    /// </summary>
    SourceComplete,

    /// <summary>
    /// The output has played the end of the track
    /// </summary>
    TrackEnded,

    /// <summary>
    /// The track failed
    /// </summary>
    Failed,

    /// <summary>
    /// A status report, carrying the echo the source asked for
    /// </summary>
    Status,
}

/// <summary>
/// An event reported to the source
/// </summary>
/// <param name="Kind">What happened</param>
/// <param name="Track">
/// The request of the track it happened to: for <see cref="SessionEventKind.Resumed"/> and
/// <see cref="SessionEventKind.Status"/> the last one the output has reached, or the first of its stream;
/// <see langword="null"/> while the engine has no track
/// </param>
/// <param name="Echo">For <see cref="SessionEventKind.Status"/>, the four bytes to echo as a big-endian word</param>
public readonly record struct SessionEvent(SessionEventKind Kind, TrackRequest? Track, uint Echo = 0);

/// <summary>
/// The playback state sent with every event
/// </summary>
public record struct PlaybackReport
{
    /// <summary>
    /// The epoch of the stream being reported, if any
    /// </summary>
    public WireU64? Epoch { get; set; }

    /// <summary>
    /// The position reached by the output
    /// </summary>
    public ulong Position { get; set; }

    /// <summary>
    /// Bytes read from the source of the track
    /// </summary>
    public ulong SourceBytes { get; set; }

    /// <summary>
    /// The size of the data read ahead of the chain, in source bytes
    /// </summary>
    public uint StreamBufferSize { get; set; }

    /// <summary>
    /// The fullness of the data read ahead of the chain, in source bytes
    /// </summary>
    public uint StreamBufferFullness { get; set; }

    /// <summary>
    /// The size of the output buffer
    /// </summary>
    public uint OutputBufferSize { get; set; }

    /// <summary>
    /// The fullness of the output buffer
    /// </summary>
    public uint OutputBufferFullness { get; set; }

    /// <summary>
    /// The audible time of the current track at the instant <see cref="PlayerJiffies"/>
    /// </summary>
    public uint ElapsedMs { get; set; }

    /// <summary>
    /// The audible time of the current track when the player last told its position: <see cref="ElapsedMs"/> without
    /// the estimate, which goes on while the player is out of reach
    /// </summary>
    public uint HeardMs { get; set; }

    /// <summary>
    /// The player clock at the instant of sending
    /// </summary>
    public uint PlayerJiffies { get; set; }
}

/// <summary>
/// A player's session with a source
/// </summary>
/// <param name="Commands">The commands of the source</param>
/// <param name="Reports">Where the engine reports the session's events</param>
/// <param name="VolumeReturn">
/// Where the session itself tells the music server the volumes of the player; <see langword="null"/> when only a
/// control of the music server can
/// </param>
public sealed record Session(ICommandSource Commands, IReportSink Reports, IVolumeReturn? VolumeReturn = null);

/// <summary>
/// The commands of a session
/// </summary>
public interface ICommandSource
{
    /// <summary>
    /// The next command, or <see langword="null"/> when the source closed the session. Cancel-safe: a cancelled
    /// wait loses nothing the source sent.
    /// </summary>
    /// <param name="cancellation">Abandons the wait</param>
    /// <returns>The command</returns>
    ValueTask<SessionCommand?> NextAsync(CancellationToken cancellation);
}

/// <summary>
/// Where the engine reports a session's events
/// </summary>
public interface IReportSink
{
    /// <summary>
    /// Becomes the reason when sending to the source fails
    /// </summary>
    Watch<string?> Failure { get; }

    /// <summary>
    /// Reserves room for one report, so that a report is never lost after it is chosen: the next
    /// <see cref="Send"/> takes it
    /// </summary>
    /// <param name="cancellation">Abandons the wait</param>
    /// <returns>A task that completes once the room is reserved</returns>
    ValueTask ReserveAsync(CancellationToken cancellation);

    /// <summary>
    /// Sends a report into the room reserved by <see cref="ReserveAsync"/>
    /// </summary>
    /// <param name="sessionEvent">What happened</param>
    /// <param name="report">The playback state</param>
    void Send(SessionEvent sessionEvent, in PlaybackReport report);

    /// <summary>
    /// Forwards the response head of the track's stream
    /// </summary>
    /// <param name="head">The response head</param>
    void SourceResponse(ReadOnlySpan<byte> head);

    /// <summary>
    /// Forwards in-band stream metadata
    /// </summary>
    /// <param name="bytes">The metadata</param>
    void Metadata(ReadOnlySpan<byte> bytes);

    /// <summary>
    /// Declines a track request that arrived while another one is already queued
    /// </summary>
    void RefuseTrack();

    /// <summary>
    /// Passes a button of the remote the player sent, at the player clock <paramref name="playerJiffies"/>
    /// </summary>
    /// <param name="code">The button code</param>
    /// <param name="playerJiffies">The player clock when it was pressed</param>
    void Ir(uint code, uint playerJiffies);

    /// <summary>
    /// Closes the session, sending what is still queued within a bounded time
    /// </summary>
    /// <returns>A task that completes once the session is closed</returns>
    Task CloseAsync();
}
