// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The drafts of the form of the music server, one per kind of source: a kind is added by registering its draft here
/// </summary>
public sealed class SourceDrafts
{
    #region Fields

    /// <summary>
    /// The draft while no kind is chosen
    /// </summary>
    private readonly HostSourceDraft _unchosen;

    /// <summary>
    /// The drafts of the kinds
    /// </summary>
    private readonly IReadOnlyList<SourceDraft> _kinds;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the drafts, without a saved source
    /// </summary>
    public SourceDrafts()
    {
        SourceConnection connection = new SourceConnection();
        this._unchosen = new HostSourceDraft(connection);
        this._kinds =
        [
            new LmsSourceDraft(connection),
            new RoonSourceDraft(connection),
            new OpenSubsonicSourceDraft(),
            new JellyfinSourceDraft(),
            new PlexSourceDraft(),
        ];
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The draft of a kind of source
    /// </summary>
    /// <param name="kind">The kind, empty while none is chosen</param>
    /// <returns>The draft</returns>
    public SourceDraft Of(string kind) => this._kinds.FirstOrDefault(draft => draft.Kind == kind) ?? this._unchosen;

    /// <summary>
    /// Takes the saved source
    /// </summary>
    /// <param name="saved">The saved source, or <see langword="null"/> without one</param>
    /// <param name="fill">The fields take it too, over what they hold</param>
    public void Follow(SourceSettings? saved, bool fill)
    {
        foreach (SourceDraft draft in this._kinds)
        {
            draft.Saved = saved;
            if (fill)
                draft.Fill();
        }

        // Last, over the defaults of the other kinds in the fields they share
        if (fill)
            this.Of(this.SavedKind).Fill();
    }

    /// <summary>
    /// Takes the music server proposed to the user, over the fields of its kind
    /// </summary>
    /// <param name="proposed">The music server</param>
    public void Propose(ProposedSource proposed) =>
        ((MusicServerDraft)this.Of(proposed.Kind)).Propose(proposed.Address);

    /// <summary>
    /// The source as a save that keeps it as it is: the stored secrets stay
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The save</returns>
    public static SourceUpdate Unchanged(SourceSettings source)
    {
        SourceDrafts drafts = new SourceDrafts();
        drafts.Follow(source, true);
        return drafts.Of(drafts.SavedKind).Update(true)
            ?? throw new InvalidOperationException($"no save for the source {source.GetType().Name}");
    }

    #endregion

    #region Properties

    /// <summary>
    /// The kind of the saved source, empty without one
    /// </summary>
    public string SavedKind => this._kinds.FirstOrDefault(draft => draft.IsSaved)?.Kind ?? string.Empty;

    #endregion
}
