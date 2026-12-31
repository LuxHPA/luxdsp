// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol;
using System.Net;

namespace LuxDsp.Sources;

/// <summary>
/// Where a track's bytes come from
/// </summary>
public abstract record TrackOrigin
{
    #region Constructor

    /// <summary>
    /// Restricts the derived origins to this project
    /// </summary>
    private protected TrackOrigin()
    {
    }

    #endregion
}

/// <summary>
/// An HTTP request the engine sends to an endpoint
/// </summary>
/// <param name="Endpoint">The address of the HTTP server</param>
/// <param name="Request">The whole HTTP request, as the source wrote it</param>
public sealed record HttpOrigin(IPEndPoint Endpoint, ReadOnlyMemory<byte> Request) : TrackOrigin;

/// <summary>
/// A stream of raw samples the source hands over, declared as <see cref="SourceFormat.Pcm"/> or
/// <see cref="SourceFormat.RawDsd"/>
/// </summary>
/// <param name="Audio">
/// The bytes, up to the end of the track. The engine disposes the stream once it has opened the track; the stream
/// of a track it never opens stays with the transport.
/// </param>
public sealed record PushedOrigin(Stream Audio) : TrackOrigin;

/// <summary>
/// An audio file the engine opens where it needs it, declared as <see cref="SourceFormat.Encoded"/> or
/// <see cref="SourceFormat.Dsd"/>; the engine recognizes its container from its first bytes
/// </summary>
/// <remarks>
/// FLAC, PCM in WAV and AIFF, and DSF open at the byte of <paramref name="Start"/>. The other formats, and every
/// format when the server ignores the offset, are read from the beginning and discarded up to it. The position the
/// engine reports counts from what it plays: 0 is <paramref name="Start"/>.
/// </remarks>
/// <param name="File">The file</param>
/// <param name="Start">
/// Where the track starts, rounded to the nearest sample, or to the nearest 8 samples of DSD. Zero reads the file in
/// one request; a start past the end leaves a track without audio.
/// </param>
public sealed record FileOrigin(ITrackFile File, TimeSpan Start) : TrackOrigin;

/// <summary>
/// A track the source asks to play. The events of the track carry its request, so a source that adds to it what it
/// knows of the track finds that again in each event.
/// </summary>
/// <param name="Origin">Where its bytes come from</param>
/// <param name="Format">What the source declares about it</param>
/// <param name="Autoplay">Start playback as soon as the player is prepared</param>
/// <param name="AwaitsRelease">Hold the source until the session sends <see cref="SessionCommand.Release"/></param>
public record TrackRequest(TrackOrigin Origin, SourceFormat Format, bool Autoplay, bool AwaitsRelease);

/// <summary>
/// A command from the source
/// </summary>
public abstract record SessionCommand
{
    #region Constructor

    /// <summary>
    /// Restricts the derived commands to the nested ones
    /// </summary>
    private SessionCommand()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// Stops the track and the stream
    /// </summary>
    public static SessionCommand Stop { get; } = new StopCommand();

    /// <summary>
    /// Withdraws what was sent after the track being heard, which plays to its end: a track that starts next follows
    /// it. A track not heard yet is dropped as well.
    /// </summary>
    public static SessionCommand Flush { get; } = new FlushCommand();

    #endregion

    #region Nested classes

    /// <summary>
    /// Starts a track
    /// </summary>
    /// <param name="Track">The track</param>
    public sealed record Start(TrackRequest Track) : SessionCommand;

    /// <summary>
    /// Completes a pending track request whose format was not declared at start
    /// </summary>
    /// <param name="Declared">The declared format</param>
    public sealed record Format(SourceFormat Declared) : SessionCommand;

    /// <summary>
    /// Lets a held source proceed; a non-zero interval enables in-band metadata
    /// </summary>
    /// <param name="MetadataInterval">Bytes of audio between two metadata blocks, zero for none</param>
    public sealed record Release(uint MetadataInterval) : SessionCommand;

    /// <summary>
    /// Zero pauses until resumed; otherwise pauses for that long
    /// </summary>
    /// <param name="Milliseconds">How long to pause, zero for until resumed</param>
    public sealed record Pause(uint Milliseconds) : SessionCommand;

    /// <summary>
    /// Drops that much audio from the output
    /// </summary>
    /// <param name="Milliseconds">How much audio to drop</param>
    public sealed record Skip(uint Milliseconds) : SessionCommand;

    /// <summary>
    /// Zero resumes now; otherwise resumes at the given player clock value
    /// </summary>
    /// <param name="At">The player clock value, zero for now</param>
    public sealed record Resume(uint At) : SessionCommand;

    /// <summary>
    /// Asks for a status report carrying <paramref name="Echo"/>
    /// </summary>
    /// <param name="Echo">The four bytes to echo, as a big-endian word</param>
    public sealed record Status(uint Echo) : SessionCommand;

    /// <summary>
    /// Gains in Q16.16 and the volume of the source on its curve, the neutral volume of the players.
    /// <paramref name="Fixed"/> is a fixed output level of the source, which gives unity gains and volume 100.
    /// </summary>
    /// <param name="Left">The left gain</param>
    /// <param name="Right">The right gain</param>
    /// <param name="NeutralVolume">The volume of the source, 0 to 100</param>
    /// <param name="Fixed">Whether the source holds a fixed output level</param>
    public sealed record Volume(uint Left, uint Right, int NeutralVolume, bool Fixed) : SessionCommand
    {
        #region Constants

        /// <summary>
        /// The unity gain of the protocol in the unsigned Q16.16 of the source gains
        /// </summary>
        public const uint UnityGain = ProtocolLimits.UnityGainQ16_16;

        #endregion
    }

    /// <summary>
    /// The command behind <see cref="Stop"/>
    /// </summary>
    private sealed record StopCommand : SessionCommand;

    /// <summary>
    /// The command behind <see cref="Flush"/>
    /// </summary>
    private sealed record FlushCommand : SessionCommand;

    #endregion
}
