// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.SlimProto;
using LuxDsp.Sources;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Endianness = LuxHPA.Protocol.Messages.Endianness;

namespace LuxDsp.Transports.SlimProto;

/// <summary>
/// A player's session with the server: the commands decoded from the frames the server sends, and the reports encoded into the
/// frames of the player. The volumes of the server reach the engine with their volume on the curve of the server, the
/// neutral volume of the players.
/// </summary>
internal sealed partial class SlimProtoSession : ICommandSource, IReportSink
{
    #region Fields

    /// <summary>
    /// The connection to the server, disposed at close
    /// </summary>
    private readonly Socket _socket;

    /// <summary>
    /// The bytes the server sends; buffered bytes and the decoder state survive a cancelled read
    /// </summary>
    private readonly PipeReader _input;

    /// <summary>
    /// Reassembles the server frames
    /// </summary>
    private readonly ServerDecoder _decoder = new ServerDecoder(SlimProtoLimits.MaxServerFrame);

    /// <summary>
    /// The address of the server, the stream source of a <c>strm s</c> without an address of its own
    /// </summary>
    private readonly IPEndPoint _peer;

    /// <summary>
    /// The player name, in UTF-8, answered to the name queries of the server
    /// </summary>
    private readonly byte[] _name;

    /// <summary>
    /// Sends the frames of the player
    /// </summary>
    private readonly SlimProtoWriter _writer;

    /// <summary>
    /// The volume curve of the server, which gives the volume of each gain the server sets
    /// </summary>
    private readonly VolumeCurve _curve;

    /// <summary>
    /// The log of the session
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Opens the session over the connected <paramref name="socket"/>
    /// </summary>
    /// <param name="socket">The connection to the server</param>
    /// <param name="input">The bytes the server sends on <paramref name="socket"/></param>
    /// <param name="peer">The address of the server</param>
    /// <param name="name">The player name, in UTF-8</param>
    /// <param name="writer">The writer of the connection</param>
    /// <param name="curve">The volume curve of the server</param>
    /// <param name="logger">The log of the session</param>
    public SlimProtoSession(
        Socket socket,
        PipeReader input,
        IPEndPoint peer,
        byte[] name,
        SlimProtoWriter writer,
        VolumeCurve curve,
        ILogger logger)
    {
        this._socket = socket;
        this._input = input;
        this._peer = peer;
        this._name = name;
        this._writer = writer;
        this._curve = curve;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask<SessionCommand?> NextAsync(CancellationToken cancellation)
    {
        while (true)
        {
            ReadResult result = await this._input.ReadAsync(cancellation);
            ReadOnlySequence<byte> buffer = result.Buffer;
            SessionCommand? command;

            try
            {
                command = this.Decode(ref buffer);
            }
            finally
            {
                // The bytes after a command stay for the next call
                this._input.AdvanceTo(buffer.Start);
            }

            if (command is not null)
                return command;

            if (result.IsCompleted)
            {
                this._decoder.Finish();
                return null;
            }
        }
    }

    /// <inheritdoc/>
    public ValueTask ReserveAsync(CancellationToken cancellation) => this._writer.ReserveAsync(cancellation);

    /// <inheritdoc/>
    public void Send(SessionEvent sessionEvent, in PlaybackReport report)
    {
        ReadOnlySpan<byte> code = sessionEvent.Kind switch
        {
            SessionEventKind.SourceConnected => "STMc"u8,
            SessionEventKind.BufferReady => "STMl"u8,
            SessionEventKind.Started => "STMs"u8,
            SessionEventKind.Resumed => "STMr"u8,
            SessionEventKind.SourceComplete => "STMd"u8,
            SessionEventKind.TrackEnded => "STMu"u8,
            SessionEventKind.Failed => "STMn"u8,
            _ => "STMt"u8,
        };

        this._writer.SendReserved(ClientMessage.Stat(new Stat
        {
            Event = code,
            NumCrlf = 0,
            MasInitialized = 1,
            MasMode = 0,
            StreamBufferSize = report.StreamBufferSize,
            StreamBufferFullness = report.StreamBufferFullness,
            BytesReceived = report.SourceBytes,
            SignalStrength = 0xffff,
            Jiffies = report.PlayerJiffies,
            OutputBufferSize = report.OutputBufferSize,
            OutputBufferFullness = report.OutputBufferFullness,
            ElapsedSeconds = report.ElapsedMs / 1000,
            Voltage = 0,
            ElapsedMilliseconds = report.ElapsedMs,
            // Only a status report echoes the word of its request
            ServerTimestamp = new WireWord(sessionEvent.Kind == SessionEventKind.Status ? sessionEvent.Echo : 0),
            ErrorCode = 0,
        }));
    }

    /// <inheritdoc/>
    public void SourceResponse(ReadOnlySpan<byte> head) => this._writer.Send(ClientMessage.Resp(head));

    /// <inheritdoc/>
    public void Metadata(ReadOnlySpan<byte> bytes) => this._writer.Send(ClientMessage.Meta(bytes));

    /// <inheritdoc/>
    public void RefuseTrack() => this._writer.Send(ClientMessage.Dsco(2));

    /// <summary>
    /// Passes a button of the remote the player sent, at the player clock <paramref name="playerJiffies"/>, as a
    /// 32-bit code of the remote of LMS
    /// </summary>
    /// <param name="code">The button code</param>
    /// <param name="playerJiffies">The player clock when it was pressed</param>
    public void Ir(uint code, uint playerJiffies) => this._writer.Send(ClientMessage.Ir(new global::LuxHPA.SlimProto.Ir(playerJiffies, 0, 32, code)));

    /// <summary>
    /// Sends the frames still queued within two seconds, then closes the connection. The engine stops reading
    /// commands first.
    /// </summary>
    /// <returns>A task that completes once the session is closed</returns>
    public async Task CloseAsync()
    {
        await this._writer.ShutdownAsync();
        await this._input.CompleteAsync();
        this._socket.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Decodes frames from <paramref name="buffer"/> up to the first that gives a command, slicing off what it
    /// consumed. The frames answered here give no command.
    /// </summary>
    /// <param name="buffer">Bytes read from the server; on return, the bytes not consumed</param>
    /// <returns>The command, or <see langword="null"/> once every byte is consumed without one</returns>
    private SessionCommand? Decode(ref ReadOnlySequence<byte> buffer)
    {
        while (this._decoder.Feed(ref buffer, out ServerMessage message))
        {
            SessionCommand? command = this.Translate(message);

            if (command is not null)
                return command;
        }

        return null;
    }

    /// <summary>
    /// Turns a server message into a session command, answering the ones that need no command
    /// </summary>
    /// <param name="message">The message</param>
    /// <returns>The command, or <see langword="null"/> for a message that gives none</returns>
    /// <exception cref="InvalidDataException">A <c>strm s</c> asks for a stream the player cannot open</exception>
    private SessionCommand? Translate(ServerMessage message)
    {
        switch (message.Kind)
        {
            case ServerMessageKind.Strm:
                return this.TranslateStrm(message.Strm);
            case ServerMessageKind.Cont:
                return new SessionCommand.Release(message.Cont.Metaint);
            case ServerMessageKind.Codc:
                return new SessionCommand.Format(Declared(message.Codc.Codec));
            case ServerMessageKind.Aude:
                return message.Aude.EnableDac == 0 ? new SessionCommand.Pause(0) : null;
            case ServerMessageKind.Audg:
                Audg audg = message.Audg;
                // As in squeezelite-R2: with adjust 0, a fixed output level in LMS, the gain is unity
                if (audg.Adjust == 0)
                    return new SessionCommand.Volume(SessionCommand.Volume.UnityGain, SessionCommand.Volume.UnityGain, VolumeCurve.MaxVolume, true);

                return new SessionCommand.Volume(
                    audg.GainLeft,
                    audg.GainRight,
                    this._curve.VolumeForGain(unchecked((int)Math.Max(audg.GainLeft, audg.GainRight))),
                    false);
            case ServerMessageKind.Setd:
                this.AnswerSetd(message.Setd);
                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Turns a <c>strm</c> into a session command
    /// </summary>
    /// <param name="strm">The message</param>
    /// <returns>The command, or <see langword="null"/> for a command the player ignores</returns>
    /// <exception cref="InvalidDataException">A <c>strm s</c> asks for a stream the player cannot open</exception>
    private SessionCommand? TranslateStrm(Strm strm)
    {
        switch (strm.Command)
        {
            case StrmCommand.Start:
                return this.Start(strm.Start);
            case StrmCommand.Quit:
                return SessionCommand.Stop;
            case StrmCommand.Flush:
                return SessionCommand.Flush;
            case StrmCommand.Pause:
                return new SessionCommand.Pause(strm.Control.Value.Value);
            case StrmCommand.Skip:
                return new SessionCommand.Skip(strm.Control.Value.Value);
            case StrmCommand.Resume:
                return new SessionCommand.Resume(strm.Control.Value.Value);
            case StrmCommand.Time:
                return new SessionCommand.Status(strm.Control.Value.Value);
            default:
                return null;
        }
    }

    /// <summary>
    /// Answers a <c>setd</c> on the name of the player: a query with the player name, a name the server sets with
    /// that name
    /// </summary>
    /// <param name="setd">The message</param>
    private void AnswerSetd(Setd setd)
    {
        switch (setd.Kind)
        {
            case SetdKind.NameQuery:
                this._writer.Send(ClientMessage.SetdName(this._name));
                break;
            case SetdKind.Name:
                if (this._logger.IsEnabled(LogLevel.Debug))
                    LogNameSet(this._logger, Encoding.UTF8.GetString(setd.Name));

                this._writer.Send(ClientMessage.SetdName(setd.Name));
                break;
        }
    }

    /// <summary>
    /// Turns a <c>strm s</c> into the start of a track
    /// </summary>
    /// <param name="start">The stream to start</param>
    /// <returns>The command</returns>
    /// <exception cref="InvalidDataException">The stream cannot be opened</exception>
    private SessionCommand.Start Start(StrmStart start)
    {
        IPAddress ip;

        LogStreamStart(
            this._logger,
            start.Codec.Format,
            start.Autostart,
            start.Threshold,
            start.OutputThreshold,
            start.ReplayGain.Value,
            start.TransitionPeriod,
            start.TransitionType,
            start.Flags,
            start.SpdifEnable,
            start.Slaves);
        if (start.Autostart < (byte)'0' || start.Autostart > (byte)'3')
            throw new InvalidDataException("STRM autostart must be 0 through 3");

        // An address of zeros means the stream comes from the server itself
        if (BinaryPrimitives.ReadUInt32BigEndian(start.ServerIp) != 0)
        {
            ip = new IPAddress(start.ServerIp);
        }
        else if (this._peer.AddressFamily == AddressFamily.InterNetwork)
        {
            ip = this._peer.Address;
        }
        else
        {
            throw new InvalidDataException("SlimProto STRM fallback requires an IPv4 server peer");
        }

        if (start.ServerPort == 0 || start.Request.IsEmpty)
            throw new InvalidDataException("STRM source endpoint and request are required");

        if ((start.Flags & 0x20) != 0)
            throw new InvalidDataException("STRM requested TLS but the source transport is plain TCP");

        return new SessionCommand.Start(new TrackRequest(
            new HttpOrigin(new IPEndPoint(ip, start.ServerPort), start.Request.ToArray()),
            Declared(start.Codec),
            Autoplay: start.Autostart % 2 == 1,
            AwaitsRelease: start.Autostart >= (byte)'2'));
    }

    /// <summary>
    /// The format the server declares in a <c>strm s</c> or <c>codc</c>
    /// </summary>
    /// <param name="hint">The codec selection</param>
    /// <returns>The declared format</returns>
    private static SourceFormat Declared(CodecHint hint) => hint.Format switch
    {
        (byte)'p' => Pcm(hint),
        (byte)'d' => SourceFormat.Dsd,
        (byte)'?' => SourceFormat.Pending,
        // LMS sends 'm' for every format without a code of its own, so the content decides
        _ => SourceFormat.Encoded,
    };

    /// <summary>
    /// Decodes the ASCII PCM fields of a codec hint
    /// </summary>
    /// <param name="hint">The codec selection</param>
    /// <returns>The PCM layout, or why the fields hold none</returns>
    private static SourceFormat Pcm(CodecHint hint)
    {
        // The sample rates in the order of their codes
        ReadOnlySpan<uint> rates = new uint[] { 11025, 22050, 32000, 44100, 48000, 8000, 12000, 16000, 24000, 96000, 88200, 176400, 192000, 352800, 384000, 705600, 768000 };
        ushort bits;
        uint rate;
        ushort channels;

        if (hint.PcmSampleSize < '0')
            return new SourceFormat.Unsupported("invalid PCM sample-size hint");

        bits = (ushort)((hint.PcmSampleSize - '0' + 1) * 8);
        if (hint.PcmSampleRate < '0' || hint.PcmSampleRate - '0' >= rates.Length)
            return new SourceFormat.Unsupported("invalid PCM rate hint");

        rate = rates[hint.PcmSampleRate - '0'];
        if (hint.PcmChannels < '0')
            return new SourceFormat.Unsupported("invalid PCM channel hint");

        channels = (ushort)(hint.PcmChannels - '0');
        if ((bits != 8 && bits != 16 && bits != 24 && bits != 32) || (channels != 1 && channels != 2) || (hint.PcmEndianness != (byte)'0' && hint.PcmEndianness != (byte)'1'))
            return new SourceFormat.Unsupported("invalid PCM codec tuple");

        return new SourceFormat.Pcm(new PcmLayout(bits, rate, channels, hint.PcmEndianness == '0' ? Endianness.Big : Endianness.Little));
    }

    /// <summary>
    /// Logs the fields of a <c>strm s</c>
    /// </summary>
    /// <param name="logger">The log of the session</param>
    /// <param name="codec">The codec identifier</param>
    /// <param name="autostart">The autostart mode</param>
    /// <param name="thresholdKib">The stream buffer threshold, in KiB</param>
    /// <param name="outputThreshold">The output buffer threshold</param>
    /// <param name="replayGainQ16_16">The replay gain in Q16.16</param>
    /// <param name="transitionPeriod">The transition duration, in seconds</param>
    /// <param name="transitionType">The transition type</param>
    /// <param name="flags">The stream flags</param>
    /// <param name="spdifEnable">The S/PDIF output mode</param>
    /// <param name="slaves">The sync slaves field</param>
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "server stream start received codec={Codec} autostart={Autostart} threshold_kib={ThresholdKib} " +
            "output_threshold={OutputThreshold} replay_gain_q16_16={ReplayGainQ16_16} " +
            "transition_period={TransitionPeriod} transition_type={TransitionType} flags={Flags} " +
            "spdif_enable={SpdifEnable} slaves={Slaves}")]
    private static partial void LogStreamStart(
        ILogger logger,
        byte codec,
        byte autostart,
        byte thresholdKib,
        byte outputThreshold,
        uint replayGainQ16_16,
        byte transitionPeriod,
        byte transitionType,
        byte flags,
        byte spdifEnable,
        byte slaves);

    /// <summary>
    /// Logs a player name the music server set
    /// </summary>
    /// <param name="logger">The log of the session</param>
    /// <param name="name">The name the music server set</param>
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "music server set the player name; acknowledged, while name queries keep the LuxDSP player name name={Name}")]
    private static partial void LogNameSet(ILogger logger, string name);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure => this._writer.Failure;

    #endregion
}
