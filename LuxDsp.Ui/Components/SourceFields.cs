// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Ui.Services;
using LuxHPA.Api;
using Microsoft.AspNetCore.Components;

namespace LuxDsp.Ui.Components;

/// <summary>
/// The fields of a kind of source in <see cref="SourceSettings"/>, which passes the same parameters to every kind
/// </summary>
/// <typeparam name="TDraft">The draft of the kind</typeparam>
public abstract class SourceFields<TDraft> : ComponentBase
    where TDraft : SourceDraft
{
    #region Properties

    /// <summary>
    /// The draft the fields edit
    /// </summary>
    [Parameter]
    [EditorRequired]
    public TDraft Draft { get; set; } = default!;

    /// <summary>
    /// The source as the server offers it; <see langword="null"/> for one it does not
    /// </summary>
    [Parameter]
    public SourceInfo? Offered { get; set; }

    /// <summary>
    /// Raised after an edit of the draft
    /// </summary>
    [Parameter]
    public EventCallback OnEdited { get; set; }

    /// <summary>
    /// Asks for <see cref="SourceDraft.ReadAsync"/>
    /// </summary>
    [Parameter]
    public EventCallback OnRead { get; set; }

    /// <summary>
    /// Asks for a login that saves the source, once the draft has no <see cref="SourceDraft.LoginProblem"/>: it gives
    /// the settings saved, or <see langword="null"/> when the user cancelled
    /// </summary>
    [Parameter]
    public EventCallback<Func<Task<RuntimeSettings?>>> OnLogIn { get; set; }

    #endregion
}
