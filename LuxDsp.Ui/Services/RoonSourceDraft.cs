// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of Roon, whose control uses a profile chosen among those read from the Core
/// </summary>
public sealed class RoonSourceDraft : HostSourceDraft
{
    #region Fields

    /// <summary>
    /// The profiles of the Core last read
    /// </summary>
    private IReadOnlyList<RoonProfile> _profiles = [];

    /// <summary>
    /// The host of the Core the profiles were read from
    /// </summary>
    private string _profilesHost = string.Empty;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the draft on <paramref name="connection"/>
    /// </summary>
    /// <param name="connection">The fields the kinds on a host share</param>
    public RoonSourceDraft(SourceConnection connection)
        : base(connection)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        base.Fill();
        this.ProfileId = this.StoredProfileId;
    }

    /// <inheritdoc/>
    public override SourceUpdate? Update(bool control) =>
        new SourceUpdate.Roon(
            this.Host,
            this.Transport!,
            control && this.Connection.Control ? new RoonControl(this.ProfileId) : null);

    /// <inheritdoc/>
    public override async Task ReadAsync(LuxDspApi api)
    {
        string host = this.Host;
        this.Reading = true;
        try
        {
            this._profiles = await api.GetRoonProfilesAsync(host);
            this._profilesHost = host;
        }
        finally
        {
            this.Reading = false;
        }
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// The profile must be one read from the Core of the draft, unless it is the stored one on the stored host: none is
    /// ever taken in its place
    /// </summary>
    /// <returns>The key of the text of the problem, or <see langword="null"/> without one</returns>
    protected override string? ControlProblem()
    {
        bool stored = !string.IsNullOrEmpty(this.ProfileId)
            && this.ProfileId == this.StoredProfileId
            && this.Host == this.SavedHost;
        if (stored || this.Profiles.Any(profile => profile.Id == this.ProfileId))
            return null;
        return "source.roonProfileRequired";
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => "roon";

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.RoonSourceFields);

    /// <summary>
    /// The id of the profile chosen, empty when none is
    /// </summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>
    /// The profiles read from the Core of the draft; none when they were read from another host or not at all
    /// </summary>
    public IReadOnlyList<RoonProfile> Profiles => this._profilesHost == this.Address?.Host ? this._profiles : [];

    /// <summary>
    /// A read of the profiles is in flight
    /// </summary>
    public bool Reading { get; private set; }

    /// <inheritdoc/>
    public override bool Unread =>
        this.Connection.Control
        && !this.Reading
        && this.Address is SourceCheckRequest address
        && address.Host != this._profilesHost;

    /// <inheritdoc/>
    public override string ReadFailed => "source.roonProfilesFailed";

    /// <inheritdoc/>
    protected override HostSource? Stored => this.Saved is SourceSettings.Roon saved
        ? new HostSource(saved.Host, saved.Transport, saved.Control is not null)
        : null;

    /// <inheritdoc/>
    protected override bool ControlDirty => this.ProfileId != this.StoredProfileId;

    /// <summary>
    /// The id of the stored profile, empty when the saved source has no control
    /// </summary>
    private string StoredProfileId => (this.Saved as SourceSettings.Roon)?.Control?.ProfileId ?? string.Empty;

    #endregion
}
