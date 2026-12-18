// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using LuxDsp.Ui.Services;

namespace LuxDsp.Ui.Components;

/// <summary>
/// A component that reads from the live state only whether the controls that write to the server are off, by default
/// while the state is stale: it draws again when they turn off or back on, and not on the other changes of the state
/// </summary>
public abstract class StaleAwareComponent : ComponentBase, IDisposable
{
    #region Fields

    /// <summary>
    /// The value of <see cref="Unavailable"/> at the last change seen
    /// </summary>
    private bool _unavailable;

    #endregion

    #region Public methods

    /// <inheritdoc />
    public void Dispose()
    {
        this.Live.Changed -= this.OnLiveChanged;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        this._unavailable = this.Unavailable;
        this.Live.Changed += this.OnLiveChanged;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Draws the component again when its controls turned off or back on
    /// </summary>
    private void OnLiveChanged()
    {
        bool unavailable = this.Unavailable;
        if (unavailable == this._unavailable)
            return;
        this._unavailable = unavailable;
        if (this.DrawsOnAvailabilityChange)
            _ = this.InvokeAsync(this.StateHasChanged);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The live state of the server
    /// </summary>
    [Inject]
    protected LiveState Live { get; set; } = default!;

    /// <summary>
    /// The controls that write to the server are off: the live state is stale
    /// </summary>
    protected virtual bool Unavailable => this.Live.Stale;

    /// <summary>
    /// The component shows something that depends on <see cref="Unavailable"/> now
    /// </summary>
    protected virtual bool DrawsOnAvailabilityChange => true;

    #endregion
}
