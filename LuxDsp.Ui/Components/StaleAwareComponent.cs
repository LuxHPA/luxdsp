using Microsoft.AspNetCore.Components;
using LuxDsp.Ui.Services;

namespace LuxDsp.Ui.Components;

/// <summary>
/// A component that reads only <see cref="LiveState.Stale"/> of the live state, as the disabling of the controls that
/// write to the server: it draws again when the state goes stale or comes back, and not on the other changes of the state
/// </summary>
public abstract class StaleAwareComponent : ComponentBase, IDisposable
{
    #region Fields

    /// <summary>
    /// The value of <see cref="LiveState.Stale"/> at the last change seen
    /// </summary>
    private bool _stale;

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
        this._stale = this.Live.Stale;
        this.Live.Changed += this.OnLiveChanged;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Draws the component again when the live state went stale or came back
    /// </summary>
    private void OnLiveChanged()
    {
        bool stale = this.Live.Stale;
        if (stale == this._stale)
            return;
        this._stale = stale;
        if (this.DrawsOnStaleChange)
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
    /// The component shows something that depends on <see cref="LiveState.Stale"/> now
    /// </summary>
    protected virtual bool DrawsOnStaleChange => true;

    #endregion
}
