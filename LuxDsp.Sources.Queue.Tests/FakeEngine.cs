// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The engine side of a session: it takes the commands and sends the reports the test asks for
/// </summary>
/// <param name="session">The session</param>
internal sealed class FakeEngine(Session session)
{
    #region Public methods

    /// <summary>
    /// Carries out the commands sent so far
    /// </summary>
    /// <returns>
    /// The commands in order, with a space between them: a start as the letter of its track and the second it starts
    /// from unless it is 0, a volume as <c>v</c> and the volume, or <c>mute</c> when it is silenced
    /// </returns>
    public async Task<string> TakeAsync()
    {
        List<string> commands = new List<string>();
        using CancellationTokenSource empty = new CancellationTokenSource();
        while (true)
        {
            ValueTask<SessionCommand?> next = session.Commands.NextAsync(empty.Token);
            if (!next.IsCompleted)
            {
                await empty.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await next);
                return string.Join(' ', commands);
            }

            SessionCommand? command = await next;
            commands.Add(command switch
            {
                SessionCommand.Start { Track.Origin: FileOrigin { File: LetterFile file } origin } =>
                    $"{file.Letter}{(origin.Start > TimeSpan.Zero ? origin.Start.TotalSeconds : string.Empty)}",
                SessionCommand.Volume { Left: 0, NeutralVolume: > 0 } => "mute",
                SessionCommand.Volume volume => $"v{volume.NeutralVolume}",
                SessionCommand.Pause => "pause",
                SessionCommand.Status => "status",
                SessionCommand.Resume => "resume",
                _ => command == SessionCommand.Stop ? "stop" : command == SessionCommand.Flush ? "flush" : $"{command}",
            });
        }
    }

    /// <summary>
    /// Sends reports
    /// </summary>
    /// <param name="kinds">What happened</param>
    public void Report(params SessionEventKind[] kinds)
    {
        foreach (SessionEventKind kind in kinds)
            session.Reports.Send(new SessionEvent(kind), new PlaybackReport());
    }

    /// <summary>
    /// Reports a time of the track that plays, in seconds since the start the engine took
    /// </summary>
    /// <param name="told">The time the player last told</param>
    /// <param name="estimated">The time the engine estimates from it</param>
    public void Heard(uint told, uint estimated)
    {
        session.Reports.Send(
            new SessionEvent(SessionEventKind.Status),
            new PlaybackReport { HeardMs = told * 1000, ElapsedMs = estimated * 1000 });
    }

    /// <summary>
    /// Closes the session as the engine does when the player leaves
    /// </summary>
    public Task CloseAsync() => session.Reports.CloseAsync();

    #endregion
}
