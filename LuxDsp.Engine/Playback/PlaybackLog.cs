// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using OutputBackendKind = LuxHPA.Protocol.Messages.OutputBackendKind;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The log messages of the playback actors
/// </summary>
internal static partial class PlaybackLog
{
    #region Public methods

    /// <summary>
    /// A volume of the music server that did not reach a player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "music server volume not sent to the player player_id={PlayerId} error={Error}")]
    public static partial void MusicServerVolumeNotSent(ILogger logger, string playerId, string error);

    /// <summary>
    /// The end of the actor that serves a player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player source actor stopped error={Error}")]
    public static partial void ActorStopped(ILogger logger, string error);

    /// <summary>
    /// Logs a player that cannot play because no music server is configured
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player cannot play: no music server configured player_id={PlayerId}")]
    public static partial void NoSource(ILogger logger, string playerId);

    /// <summary>
    /// The end of a source session with an error
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "source session lost error={Error}")]
    public static partial void SessionLost(ILogger logger, string error);

    /// <summary>
    /// A source session that could not open
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "source connect failed error={Error}")]
    public static partial void ConnectFailed(ILogger logger, string error);

    /// <summary>
    /// A volume of the music server that echoes a volume sent to it before the latest one
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="gain">The Q16.16 gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume echoed by the music server gain={Gain}")]
    public static partial void VolumeEchoed(ILogger logger, int gain);

    /// <summary>
    /// A volume of the music server that echoes the latest volume sent to it
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="gain">The Q16.16 gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "latest volume echoed by the music server gain={Gain}")]
    public static partial void LatestVolumeEchoed(ILogger logger, int gain);

    /// <summary>
    /// The device level of the player told to the source, with the volume and the gain the source took
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="volume">The volume</param>
    /// <param name="gain">The Q16.16 gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "device volume sent to the source volume={Volume} gain={Gain}")]
    public static partial void DeviceVolumeSent(ILogger logger, int volume, int gain);

    /// <summary>
    /// A track end that waited for the output to run out, queued for the source
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="trackId">The track</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "queued eligible group terminal report track_id={TrackId}")]
    public static partial void TerminalQueued(ILogger logger, ulong trackId);

    /// <summary>
    /// Player settings that give no chain for the playing stream
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "the new settings give no chain for the playing stream error={Error}")]
    public static partial void NoChainForSettings(ILogger logger, string error);

    /// <summary>
    /// A track the source asks to play
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="server">The address the track is read from, <c>pushed</c> when the music server sends it on its own</param>
    /// <param name="path">The path of the track on <paramref name="server"/>, without its query</param>
    /// <param name="format">The format</param>
    /// <param name="autoplay">Whether the source asks to start as soon as the player is ready</param>
    /// <param name="awaitsRelease">Whether the source waits for its release</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "new track server={Server} path={Path} format={Format} autoplay={Autoplay} awaits_release={AwaitsRelease}")]
    public static partial void TrackRequested(ILogger logger, string server, string path, string format, bool autoplay, bool awaitsRelease);

    /// <summary>
    /// A stop or a flush of the current track asked by the source
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="command">The command, <c>stop</c> or <c>flush</c></param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Command} requested")]
    public static partial void TerminateRequested(ILogger logger, string command);

    /// <summary>
    /// The task of a track that takes the player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="epoch">The epoch the stream of the track starts in</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "track task started epoch={Epoch}")]
    public static partial void TrackTaskStarted(ILogger logger, ulong epoch);

    /// <summary>
    /// The release of the source of a track, with its ICY metadata interval
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="metaint">The ICY metadata interval</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "source release received metaint={Metaint}")]
    public static partial void ReleaseReceived(ILogger logger, uint metaint);

    /// <summary>
    /// A pause the source asks for
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="milliseconds">The milliseconds</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "pause requested milliseconds={Milliseconds}")]
    public static partial void PauseRequested(ILogger logger, uint milliseconds);

    /// <summary>
    /// A skip the source asks for
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="milliseconds">The milliseconds</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "skip requested milliseconds={Milliseconds}")]
    public static partial void SkipRequested(ILogger logger, uint milliseconds);

    /// <summary>
    /// A resume the source asks for
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="at">The player clock value</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "resume requested at={At}")]
    public static partial void ResumeRequested(ILogger logger, uint at);

    /// <summary>
    /// The reports dropped when the source stops or flushes the track
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="terminal">How the track ends</param>
    /// <param name="discarded">The reports dropped</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "cancelled unsent reports on session termination terminal={Terminal} discarded={Discarded}")]
    public static partial void ReportsCancelled(ILogger logger, TrackTerminal terminal, int discarded);

    /// <summary>
    /// A device volume that gives way to the fixed output level of the source
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="deviceLeft">The left gain of the device</param>
    /// <param name="deviceRight">The right gain of the device</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "device volume replaced by the fixed output level of the source device_left={DeviceLeft} device_right={DeviceRight}")]
    public static partial void DeviceVolumeReplaced(ILogger logger, int deviceLeft, int deviceRight);

    /// <summary>
    /// A volume of the source above the device volume, kept from the player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="left">The left gain</param>
    /// <param name="right">The right gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume above the device volume ignored left={Left} right={Right}")]
    public static partial void VolumeAboveDevice(ILogger logger, uint left, uint right);

    /// <summary>
    /// A volume applied to an epoch of the player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="left">The left gain</param>
    /// <param name="right">The right gain</param>
    /// <param name="volume">The volume</param>
    /// <param name="fixed">Whether the output level is fixed</param>
    /// <param name="reported">Whether the volume is the one the player reported</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume forwarded to the player epoch={Epoch} left={Left} right={Right} volume={Volume} fixed={Fixed} reported={Reported}")]
    public static partial void VolumeForwarded(ILogger logger, ulong epoch, int left, int right, int volume, bool @fixed, bool reported);

    /// <summary>
    /// A device volume the source confirmed it holds
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="left">The left gain</param>
    /// <param name="right">The right gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "device volume held by the source left={Left} right={Right}")]
    public static partial void DeviceVolumeHeld(ILogger logger, int left, int right);

    /// <summary>
    /// A format declared while no track waits for one
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="format">The format</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "format update without pending track format={Format}")]
    public static partial void FormatWithoutTrack(ILogger logger, string format);

    /// <summary>
    /// The chain of the playing stream replaced, from one epoch to the next
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="from">The epoch before</param>
    /// <param name="to">The epoch after</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "chain swap from={From} to={To}")]
    public static partial void ChainSwap(ILogger logger, ulong from, ulong to);

    /// <summary>
    /// A replacement of the chain the stream refused at its end
    /// </summary>
    /// <param name="logger">The log</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "chain swap refused at the end of the stream")]
    public static partial void ChainSwapRefused(ILogger logger);

    /// <summary>
    /// The source of a track of the stream read to its end
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="trackId">The track</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "group source production complete track_id={TrackId}")]
    public static partial void GroupSourceComplete(ILogger logger, ulong trackId);

    /// <summary>
    /// The stream produced to its end
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="nextSequence">The next sequence of the stream</param>
    /// <param name="outputBytes">The bytes sent to the player</param>
    /// <param name="sourceBytes">The bytes read from the sources</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "track production complete next_sequence={NextSequence} output_bytes={OutputBytes} source_bytes={SourceBytes}")]
    public static partial void ProductionComplete(ILogger logger, ulong nextSequence, ulong outputBytes, ulong sourceBytes);

    /// <summary>
    /// A failure of the pipeline of the track
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "track pipeline failed error={Error}")]
    public static partial void PipelineFailed(ILogger logger, string error);

    /// <summary>
    /// A button of the remote the player sent
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="code">The code of the button</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "remote button of the player code={Code:x8}")]
    public static partial void RemoteButton(ILogger logger, uint code);

    /// <summary>
    /// A level set on the device of the player, as its neutral volume and the gain of the source for it
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="neutralVolume">The neutral volume</param>
    /// <param name="gain">The Q16.16 gain</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume changed on the player's device neutral_volume={NeutralVolume} gain_q16_16={Gain}")]
    public static partial void DeviceVolumeChanged(ILogger logger, int neutralVolume, int gain);

    /// <summary>
    /// A player on an output where no level of the music server was set: its volume is 0
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="backend">The backend of the output</param>
    /// <param name="device">The device of the output</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "new output of the player: volume 0 backend={Backend} device={Device}")]
    public static partial void NewOutput(ILogger logger, OutputBackendKind backend, string? device);

    /// <summary>
    /// A player brought back to unity gain by the fixed output level of the source
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="epoch">The epoch</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "player brought back to the fixed output level of the source epoch={Epoch}")]
    public static partial void BackToFixedLevel(ILogger logger, ulong epoch);

    /// <summary>
    /// An output fault the player reported after the output had finished
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="epoch">The epoch</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "player failed after the end of the epoch epoch={Epoch}")]
    public static partial void FailedAfterEnd(ILogger logger, ulong epoch);

    /// <summary>
    /// An error the player reported
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="code">The error code</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "player error epoch={Epoch} code={Code} error={Error}")]
    public static partial void PlayerError(ILogger logger, ulong epoch, LuxHPA.Protocol.Messages.ErrorCode code, string error);

    /// <summary>
    /// A queued report of a stream that has ended
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="stream">The stream</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "discarded report for obsolete stream stream={Stream}")]
    public static partial void ObsoleteReport(ILogger logger, ulong stream);

    /// <summary>
    /// When the stream closes: what is left to play and what the chain takes to process what it holds, in seconds
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="left">What is left to play, in seconds</param>
    /// <param name="flush">What the chain takes to process what it holds, in seconds</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "stream close scheduled left={Left} flush={Flush}")]
    public static partial void CloseScheduled(ILogger logger, double left, double flush);

    /// <summary>
    /// A track of the stream the player started
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="trackId">The track</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "logical group track started track_id={TrackId}")]
    public static partial void GroupTrackStarted(ILogger logger, ulong trackId);

    /// <summary>
    /// The source of a track connected
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="contentType">The content type of the response</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "source connected content_type={ContentType}")]
    public static partial void SourceConnected(ILogger logger, string contentType);

    /// <summary>
    /// The chain a profile resolved to, with its impulses and its latency in samples
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="chain">The chain</param>
    /// <param name="impulses">The impulses of the chain</param>
    /// <param name="latency">The latency in samples</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "profile chain resolved chain={Chain} impulses={Impulses} latency={Latency}")]
    public static partial void ChainResolved(ILogger logger, string chain, int impulses, ulong latency);

    #endregion
}
