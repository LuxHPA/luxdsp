// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// A command to a player
/// </summary>
public abstract record PlayerCommand
{
    /// <summary>
    /// Starts playing
    /// </summary>
    public sealed record Play : PlayerCommand;

    /// <summary>
    /// Pauses
    /// </summary>
    public sealed record Pause : PlayerCommand;

    /// <summary>
    /// Stops
    /// </summary>
    public sealed record Stop : PlayerCommand;

    /// <summary>
    /// Goes to the next track
    /// </summary>
    public sealed record Next : PlayerCommand;

    /// <summary>
    /// Goes to the start of the track or to the previous one
    /// </summary>
    public sealed record Previous : PlayerCommand;

    /// <summary>
    /// Moves within the current track
    /// </summary>
    /// <param name="Seconds">The position from the start of the track</param>
    public sealed record Seek(double Seconds) : PlayerCommand;

    /// <summary>
    /// Turns shuffle on or off
    /// </summary>
    /// <param name="On">Whether the queue plays shuffled</param>
    public sealed record SetShuffle(bool On) : PlayerCommand;

    /// <summary>
    /// Sets the repeat mode
    /// </summary>
    /// <param name="Mode">The mode</param>
    public sealed record SetRepeat(RepeatMode Mode) : PlayerCommand;

    /// <summary>
    /// Turns the radio at the end of the queue on or off
    /// </summary>
    /// <param name="On">Whether the radio continues the queue</param>
    public sealed record SetRadio(bool On) : PlayerCommand;

    /// <summary>
    /// Sets the volume, for <see cref="VolumeKind.Absolute"/>
    /// </summary>
    /// <param name="Value">The level in dB, one of <see cref="PlayerVolume.Scale"/>; <see langword="null"/> is silence</param>
    public sealed record SetVolume(double? Value) : PlayerCommand;

    /// <summary>
    /// Changes the volume by steps
    /// </summary>
    /// <param name="Steps">The steps, positive up and negative down</param>
    public sealed record StepVolume(int Steps) : PlayerCommand;

    /// <summary>
    /// Mutes or unmutes
    /// </summary>
    /// <param name="Muted">Whether the player is muted</param>
    public sealed record SetMute(bool Muted) : PlayerCommand;

    /// <summary>
    /// Plays the queue from an item
    /// </summary>
    /// <param name="ItemId">The <see cref="QueueItem.Id"/></param>
    public sealed record PlayFromQueue(string ItemId) : PlayerCommand;

    /// <summary>
    /// Moves an item of the queue, with <see cref="ControlCapabilities.EditableQueue"/>
    /// </summary>
    /// <param name="From">The index of the item</param>
    /// <param name="To">The index it moves to</param>
    public sealed record MoveInQueue(int From, int To) : PlayerCommand;

    /// <summary>
    /// Removes an item of the queue, with <see cref="ControlCapabilities.EditableQueue"/>
    /// </summary>
    /// <param name="Index">The index of the item</param>
    public sealed record RemoveFromQueue(int Index) : PlayerCommand;

    /// <summary>
    /// Removes every item of the queue but the current one, all of them when the queue has no current item, with
    /// <see cref="ControlCapabilities.EditableQueue"/>; the current item and the playback stay
    /// </summary>
    public sealed record ClearQueue : PlayerCommand;

    /// <summary>
    /// Saves the queue as a playlist
    /// </summary>
    /// <param name="Name">The name of the playlist</param>
    public sealed record SaveQueue(string Name) : PlayerCommand;

    /// <summary>
    /// Adds the current track to the favorites
    /// </summary>
    public sealed record AddFavorite : PlayerCommand;

    /// <summary>
    /// Removes the current track from the favorites
    /// </summary>
    public sealed record RemoveFavorite : PlayerCommand;
}

/// <summary>
/// A change of a saved playlist
/// </summary>
public abstract record PlaylistEdit
{
    /// <summary>
    /// The <see cref="Playlist.Ref"/> of the playlist
    /// </summary>
    public required string PlaylistRef { get; init; }

    /// <summary>
    /// Renames the playlist
    /// </summary>
    /// <param name="Name">The new name</param>
    public sealed record Rename(string Name) : PlaylistEdit;

    /// <summary>
    /// Deletes the playlist
    /// </summary>
    public sealed record Delete : PlaylistEdit;

    /// <summary>
    /// Moves a track of the playlist
    /// </summary>
    /// <param name="From">The index of the track</param>
    /// <param name="To">The index it moves to</param>
    public sealed record MoveTrack(int From, int To) : PlaylistEdit;

    /// <summary>
    /// Removes a track of the playlist
    /// </summary>
    /// <param name="Index">The index of the track</param>
    public sealed record RemoveTrack(int Index) : PlaylistEdit;

    /// <summary>
    /// Adds at the end of the playlist the tracks of an item of the library: a track, an album, an artist or a playlist
    /// </summary>
    /// <param name="Ref">The reference of the item</param>
    public sealed record AddTracks(string Ref) : PlaylistEdit;
}

/// <summary>
/// Why a control did not carry out a request
/// </summary>
public sealed class ControlException : Exception
{
    #region Constants

    /// <summary>
    /// The <see cref="Reason"/> of a server that does not answer, which may answer later
    /// </summary>
    public const string Unreachable = "unreachable";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the exception of a request the control did not carry out
    /// </summary>
    /// <param name="kind">What went wrong</param>
    /// <param name="message">The explanation</param>
    /// <param name="inner">The failure behind it</param>
    public ControlException(ControlErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        this.Kind = kind;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The failure of a request with settings not saved yet, which the client explains by its code
    /// </summary>
    /// <param name="server">What was asked, which begins the code</param>
    /// <param name="reason">Why it failed, which ends the code</param>
    /// <param name="inner">The failure behind it</param>
    /// <returns>The exception</returns>
    public static ControlException WithCode(string server, string reason, Exception? inner = null)
    {
        string code = $"{server}_{reason}";
        return new ControlException(
            ControlErrorKind.Unavailable, inner is null ? code : $"{code}: {inner.Message}", inner)
        {
            Code = code,
            Reason = reason,
        };
    }

    #endregion

    #region Properties

    /// <summary>
    /// What went wrong
    /// </summary>
    public ControlErrorKind Kind { get; }

    /// <summary>
    /// The code the client explains the failure by; <see langword="null"/> for a failure told by its message
    /// </summary>
    public string? Code { get; private init; }

    /// <summary>
    /// What the <see cref="Code"/> ends with, the same for every server
    /// </summary>
    public string? Reason { get; private init; }

    #endregion
}

/// <summary>
/// What kept a control from carrying out a request
/// </summary>
public enum ControlErrorKind
{
    /// <summary>
    /// The player, the item or the image is unknown
    /// </summary>
    NotFound,

    /// <summary>
    /// The control does not offer what was asked
    /// </summary>
    NotSupported,

    /// <summary>
    /// The music server cannot be reached or refused the credentials
    /// </summary>
    Unavailable,

    /// <summary>
    /// The music server refused or failed the request
    /// </summary>
    Failed,

    /// <summary>
    /// Another playlist has the name
    /// </summary>
    PlaylistExists,
}
