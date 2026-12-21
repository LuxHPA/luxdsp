// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// What the server reads off a control message without handling it
/// </summary>
internal static class PlayerMessages
{
    #region Public methods

    /// <summary>
    /// The session a message belongs to; <see langword="null"/> for <c>Hello</c> and <c>Reject</c>, which come before
    /// the session exists
    /// </summary>
    /// <param name="message">The message</param>
    /// <returns>The session; <see langword="null"/> for <c>Hello</c> and <c>Reject</c></returns>
    public static SessionId? SessionOf(ControlMessage message) => message switch
    {
        ControlMessage.Welcome welcome => welcome.Session,
        ControlMessage.AttachAudio attach => attach.Session,
        ControlMessage.AudioAttached attached => attached.Session,
        ControlMessage.SessionReady ready => ready.Session,
        ControlMessage.MusicServerVolume volume => volume.Session,
        ControlMessage.CapabilitiesChanged changed => changed.Session,
        ControlMessage.PlayerInfoChanged changed => changed.Session,
        ControlMessage.Prepare prepare => prepare.Session,
        ControlMessage.Prepared prepared => prepared.Session,
        ControlMessage.PrepareFailed failed => failed.Session,
        ControlMessage.Start start => start.Session,
        ControlMessage.Pause pause => pause.Session,
        ControlMessage.Resume resume => resume.Session,
        ControlMessage.PauseFor pauseFor => pauseFor.Session,
        ControlMessage.Skip skip => skip.Session,
        ControlMessage.ResumeAt resumeAt => resumeAt.Session,
        ControlMessage.ControlResult result => result.Session,
        ControlMessage.Flush flush => flush.Session,
        ControlMessage.Flushed flushed => flushed.Session,
        ControlMessage.Stop stop => stop.Session,
        ControlMessage.Stopped stopped => stopped.Session,
        ControlMessage.EndOfStream end => end.Session,
        ControlMessage.Credit credit => credit.Session,
        ControlMessage.PlaybackStatus status => status.Session,
        ControlMessage.Volume volume => volume.Session,
        ControlMessage.VolumeApplied applied => applied.Session,
        ControlMessage.DeviceVolumeChanged changed => changed.Session,
        ControlMessage.Ir ir => ir.Session,
        ControlMessage.Heartbeat heartbeat => heartbeat.Session,
        ControlMessage.ClockStatus clock => clock.Session,
        ControlMessage.Error error => error.Session,
        ControlMessage.LogLines lines => lines.Session,
        ControlMessage.SetLogLevel level => level.Session,
        ControlMessage.LogLevelApplied applied => applied.Session,
        ControlMessage.ListDevices list => list.Session,
        ControlMessage.Devices devices => devices.Session,
        ControlMessage.QueryDevice query => query.Session,
        ControlMessage.DeviceQueried queried => queried.Session,
        ControlMessage.SetOutputConfig config => config.Session,
        ControlMessage.OutputConfigApplied applied => applied.Session,
        ControlMessage.DeviceAbsent absent => absent.Session,
        _ => null,
    };

    /// <summary>
    /// Whether a player may send <paramref name="message"/> once registered
    /// </summary>
    /// <param name="message">The message</param>
    /// <returns>Whether the player may send it</returns>
    public static bool IsExpectedFromPlayer(ControlMessage message) =>
        message is ControlMessage.CapabilitiesChanged
        || message is ControlMessage.PlayerInfoChanged
        || message is ControlMessage.Prepared
        || message is ControlMessage.PrepareFailed
        || message is ControlMessage.Flushed
        || message is ControlMessage.Stopped
        || message is ControlMessage.Credit
        || message is ControlMessage.PlaybackStatus
        || message is ControlMessage.VolumeApplied
        || message is ControlMessage.DeviceVolumeChanged
        || message is ControlMessage.Ir
        || message is ControlMessage.ControlResult
        || message is ControlMessage.ClockStatus
        || message is ControlMessage.Heartbeat
        || message is ControlMessage.Error
        || message is ControlMessage.LogLines
        || message is ControlMessage.LogLevelApplied
        || message is ControlMessage.Devices
        || message is ControlMessage.DeviceQueried
        || message is ControlMessage.OutputConfigApplied
        || message is ControlMessage.DeviceAbsent;

    /// <summary>
    /// The wire name of a message, for the logs
    /// </summary>
    /// <param name="message">The message</param>
    /// <returns>The wire name of the message</returns>
    public static string KindOf(ControlMessage message) => message switch
    {
        ControlMessage.Hello => "hello",
        ControlMessage.Welcome => "welcome",
        ControlMessage.Reject => "reject",
        ControlMessage.AttachAudio => "attach_audio",
        ControlMessage.AudioAttached => "audio_attached",
        ControlMessage.SessionReady => "session_ready",
        ControlMessage.MusicServerVolume => "server_volume",
        ControlMessage.CapabilitiesChanged => "capabilities_changed",
        ControlMessage.PlayerInfoChanged => "player_info_changed",
        ControlMessage.Prepare => "prepare",
        ControlMessage.Prepared => "prepared",
        ControlMessage.PrepareFailed => "prepare_failed",
        ControlMessage.Start => "start",
        ControlMessage.Pause => "pause",
        ControlMessage.Resume => "resume",
        ControlMessage.PauseFor => "pause_for",
        ControlMessage.Skip => "skip",
        ControlMessage.ResumeAt => "resume_at",
        ControlMessage.ControlResult => "control_result",
        ControlMessage.Flush => "flush",
        ControlMessage.Flushed => "flushed",
        ControlMessage.Stop => "stop",
        ControlMessage.Stopped => "stopped",
        ControlMessage.EndOfStream => "end_of_stream",
        ControlMessage.Credit => "credit",
        ControlMessage.PlaybackStatus => "playback_status",
        ControlMessage.Volume => "volume",
        ControlMessage.VolumeApplied => "volume_applied",
        ControlMessage.DeviceVolumeChanged => "device_volume_changed",
        ControlMessage.Ir => "ir",
        ControlMessage.Heartbeat => "heartbeat",
        ControlMessage.ClockStatus => "clock_status",
        ControlMessage.Error => "error",
        ControlMessage.LogLines => "log_lines",
        ControlMessage.SetLogLevel => "set_log_level",
        ControlMessage.ListDevices => "list_devices",
        ControlMessage.Devices => "devices",
        ControlMessage.QueryDevice => "query_device",
        ControlMessage.DeviceQueried => "device_queried",
        ControlMessage.SetOutputConfig => "set_output_config",
        ControlMessage.OutputConfigApplied => "output_config_applied",
        ControlMessage.DeviceAbsent => "device_absent",
        _ => "log_level_applied",
    };

    #endregion
}
