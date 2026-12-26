// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Design.Web.Services;
using System.Text.Json;

namespace LuxDsp.Ui.Services;

/// <summary>
/// Hands a new or imported profile to the editor and keeps the editor's draft while the user visits the FIR library.
/// While the kept draft has unsaved changes, leaving the page asks for a confirmation
/// </summary>
public sealed class ProfileDraft
{
    #region Fields

    /// <summary>
    /// The page, for the confirmation on leaving
    /// </summary>
    private readonly PageScript _page;

    /// <summary>
    /// The kept draft, or <see langword="null"/> when none is kept
    /// </summary>
    private Kept? _kept;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the draft keeper of a circuit
    /// </summary>
    /// <param name="page">The page, for the confirmation on leaving</param>
    public ProfileDraft(PageScript page)
    {
        this._page = page;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Whether the open editor may be left, after its confirmation; with no editor open, it may
    /// </summary>
    /// <returns>Whether the editor may be left</returns>
    public Task<bool> LeaveEditorAsync() => this.EditorLeave?.Invoke() ?? Task.FromResult(true);

    /// <summary>
    /// The draft kept for <paramref name="key"/>, as a copy the caller may change
    /// </summary>
    /// <param name="key">The id of the profile, or <c>new</c> for an unsaved one</param>
    /// <returns>The draft, or <see langword="null"/> when the kept draft is of another profile or none is kept</returns>
    public ProfileEditorDraft? Read(string key)
    {
        if (this._kept is null || this._kept.Key != key)
            return null;

        ProfileDocument document = JsonSerializer.Deserialize(this._kept.Document, ApiJsonContext.Default.ProfileDocument)!;
        AudioProfile? profile = this._kept.Profile is null ? null : JsonSerializer.Deserialize(this._kept.Profile, ApiJsonContext.Default.AudioProfile);
        return new ProfileEditorDraft(this._kept.Key, document, profile, this._kept.Baseline, this._kept.Dirty);
    }

    /// <summary>
    /// Keeps a copy of <paramref name="draft"/> in place of the kept one and tells the page whether leaving needs a confirmation
    /// </summary>
    /// <param name="draft">The draft</param>
    /// <returns>A task that completes when the page knows whether leaving needs a confirmation</returns>
    public async Task StoreAsync(ProfileEditorDraft draft)
    {
        this.Keep(draft);
        await this._page.GuardUnloadAsync(draft.Dirty);
    }

    /// <summary>
    /// Keeps a copy of <paramref name="draft"/> in place of the kept one and leaves the confirmation on leaving as it is:
    /// an editor being disposed keeps its draft this way, as the page it ran in may already be gone
    /// </summary>
    /// <param name="draft">The draft</param>
    public void Keep(ProfileEditorDraft draft)
    {
        string document = JsonSerializer.Serialize(draft.Document, ApiJsonContext.Default.ProfileDocument);
        string? profile = draft.Profile is null ? null : JsonSerializer.Serialize(draft.Profile, ApiJsonContext.Default.AudioProfile);
        this._kept = new Kept(draft.Key, document, profile, draft.Baseline, draft.Dirty);
    }

    /// <summary>
    /// Drops the kept draft
    /// </summary>
    /// <returns>A task that completes when the page stops asking for a confirmation on leaving</returns>
    public async Task ClearAsync()
    {
        this._kept = null;
        await this._page.GuardUnloadAsync(false);
    }

    #endregion

    #region Properties

    /// <summary>
    /// Set by the open editor: whether it may be left, asking to discard its unsaved changes; once it allows, its draft
    /// is dropped. An action that leaves the pages without a navigation, as signing out, asks it through
    /// <see cref="LeaveEditorAsync"/>
    /// </summary>
    public Func<Task<bool>>? EditorLeave { get; set; }

    #endregion

    #region Nested classes

    /// <summary>
    /// A draft as JSON, so that no caller shares its objects
    /// </summary>
    /// <param name="Key">The id of the profile, or <c>new</c> for an unsaved one</param>
    /// <param name="Document">The document being edited, as JSON</param>
    /// <param name="Profile">The saved profile the document was edited from, as JSON</param>
    /// <param name="Baseline">The saved document as JSON</param>
    /// <param name="Dirty">The document has changes that are not saved</param>
    private sealed record Kept(string Key, string Document, string? Profile, string Baseline, bool Dirty);

    #endregion
}

/// <summary>
/// A draft of the profile editor
/// </summary>
/// <param name="Key">The id of the profile, or <c>new</c> for an unsaved one</param>
/// <param name="Document">The document being edited</param>
/// <param name="Profile">The saved profile the document was edited from</param>
/// <param name="Baseline">The saved document as JSON</param>
/// <param name="Dirty">The document has changes that are not saved</param>
public sealed record ProfileEditorDraft(string Key, ProfileDocument Document, AudioProfile? Profile, string Baseline, bool Dirty);
