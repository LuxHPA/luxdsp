// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of a kind of source in the form of the music server: its fields, their defaults, their checks and their
/// save. It outlives the fields on the page, so that a kind chosen again shows what was typed
/// </summary>
public abstract class SourceDraft
{
    #region Public methods

    /// <summary>
    /// Fills the fields from <see cref="Saved"/>, or with their defaults when it is of another kind
    /// </summary>
    public abstract void Fill();

    /// <summary>
    /// Fills the fields a kind just chosen needs a value in
    /// </summary>
    public abstract void Choose();

    /// <summary>
    /// Why the draft cannot be saved
    /// </summary>
    /// <param name="control">The save carries the control of the source, when it is on</param>
    /// <returns>The key of the text of the problem, or <see langword="null"/> without one</returns>
    public abstract string? Problem(bool control);

    /// <summary>
    /// The save of a draft that has no <see cref="Problem"/>
    /// </summary>
    /// <param name="control">The save carries the control of the source, when it is on</param>
    /// <returns>The save, or <see langword="null"/> while no kind is chosen</returns>
    public abstract SourceUpdate? Update(bool control);

    /// <summary>
    /// Reads from the music server the values the fields choose among
    /// </summary>
    /// <param name="api">The API of the server, which asks the music server</param>
    public virtual Task ReadAsync(LuxDspApi api) => Task.CompletedTask;

    /// <summary>
    /// Forgets what <see cref="ReadAsync"/> read, which another user may not have access to
    /// </summary>
    public virtual void Forget()
    {
    }

    /// <summary>
    /// Accepts the certificate a request to the music server was refused for
    /// </summary>
    /// <param name="certificate">The fingerprint of the certificate</param>
    public virtual void Accept(string certificate)
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// The kind of the source, empty for the draft of no kind
    /// </summary>
    public abstract string Kind { get; }

    /// <summary>
    /// The component that shows the fields, a <see cref="Components.SourceFields{TDraft}"/> of this draft
    /// </summary>
    public abstract Type Fields { get; }

    /// <summary>
    /// The saved source, of any kind; <see langword="null"/> without one
    /// </summary>
    public SourceSettings? Saved { get; set; }

    /// <summary>
    /// The saved source is of this kind
    /// </summary>
    public abstract bool IsSaved { get; }

    /// <summary>
    /// The state of the control of the saved source shows: the draft has a control too, at the address of the saved one
    /// </summary>
    public bool ShowsControl => this.HasControl && this.AtSavedAddress;

    /// <summary>
    /// The fields differ from the saved source
    /// </summary>
    public abstract bool Dirty { get; }

    /// <summary>
    /// Where the music server of the draft answers; <see langword="null"/> while the fields do not tell
    /// </summary>
    public abstract SourceCheckRequest? Address { get; }

    /// <summary>
    /// The fields choose among values not read yet from the music server of the draft
    /// </summary>
    public virtual bool Unread => false;

    /// <summary>
    /// The music server has yet to accept the user and the certificate of the draft, which <see cref="ReadAsync"/>
    /// tries
    /// </summary>
    public virtual bool Unaccepted => false;

    /// <summary>
    /// The key of the text of a failed <see cref="ReadAsync"/>
    /// </summary>
    public virtual string ReadFailed => string.Empty;

    /// <summary>
    /// Why the fields cannot be logged in with, for a source saved by its login: the key of the text of the problem, or
    /// <see langword="null"/> without one
    /// </summary>
    public virtual string? LoginProblem => null;

    /// <summary>
    /// The values in the texts of <see cref="Problem"/> and of <see cref="LoginProblem"/>
    /// </summary>
    public virtual object[] ProblemValues => [];

    /// <summary>
    /// The draft has a control, as the saved source, which is of this kind
    /// </summary>
    protected virtual bool HasControl => this.IsSaved;

    /// <summary>
    /// The address of the fields is the one of the saved source
    /// </summary>
    protected abstract bool AtSavedAddress { get; }

    #endregion
}
