// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of LMS, whose control has the port of its web interface and, with its password protection on, a user
/// </summary>
public sealed class LmsSourceDraft : HostSourceDraft
{
    #region Constants

    /// <summary>
    /// The port of the web interface a new control starts with
    /// </summary>
    private const int DefaultWebPort = 9000;

    /// <summary>
    /// The host an LMS chosen on an empty address starts with
    /// </summary>
    private const string DefaultHost = "127.0.0.1";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the draft on <paramref name="connection"/>
    /// </summary>
    /// <param name="connection">The fields the kinds on a host share</param>
    public LmsSourceDraft(SourceConnection connection)
        : base(connection)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        base.Fill();
        this.WebPort = this.StoredControl.Port;
        this.Username = this.StoredControl.Credentials?.Username ?? string.Empty;
        this.Password = string.Empty;
    }

    /// <summary>
    /// The transport of every kind on a host, and this host on an empty address
    /// </summary>
    public override void Choose()
    {
        base.Choose();
        if (string.IsNullOrEmpty(this.Host))
            this.Connection.Host = DefaultHost;
    }

    /// <inheritdoc/>
    public override SourceUpdate? Update(bool control)
    {
        LmsControlUpdate? update = null;
        if (control && this.Connection.Control)
        {
            // An empty password keeps the stored one
            string? password = string.IsNullOrEmpty(this.Password) ? null : this.Password;
            CredentialsUpdate? credentials = null;
            if (!string.IsNullOrEmpty(this.Username))
                credentials = new CredentialsUpdate(this.Username, password);
            update = new LmsControlUpdate((ushort)this.WebPort!.Value, credentials);
        }
        return new SourceUpdate.Lms(this.Host, this.Transport!, update);
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override string? ControlProblem()
    {
        if (this.WebPort is null || this.WebPort < 1 || this.WebPort > 65535)
            return "source.portInvalid";
        if (string.IsNullOrEmpty(this.Username) != (string.IsNullOrEmpty(this.Password) && !this.KeepsPassword))
            return "source.credentialsIncomplete";
        return null;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => "lms";

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.LmsSourceFields);

    /// <summary>
    /// The port of the web interface
    /// </summary>
    public int? WebPort { get; set; } = DefaultWebPort;

    /// <summary>
    /// The user of the web interface
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// The password of the web interface, empty to keep the saved one
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// The server keeps the stored password: it belongs to the user written
    /// </summary>
    public bool KeepsPassword =>
        !string.IsNullOrEmpty(this.Username) && this.Username == this.StoredControl.Credentials?.Username;

    /// <inheritdoc/>
    protected override HostSource? Stored => this.Saved is SourceSettings.Lms saved
        ? new HostSource(saved.Host, saved.Transport, saved.Control is not null)
        : null;

    /// <inheritdoc/>
    protected override bool ControlDirty =>
        this.WebPort != this.StoredControl.Port
        || this.Username != (this.StoredControl.Credentials?.Username ?? string.Empty)
        || !string.IsNullOrEmpty(this.Password);

    /// <summary>
    /// The stored control, or the defaults of one when the saved source has none
    /// </summary>
    private LmsControl StoredControl =>
        (this.Saved as SourceSettings.Lms)?.Control ?? new LmsControl(DefaultWebPort, null);

    #endregion
}
