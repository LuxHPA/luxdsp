// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of a source on a host, with the transport of its stream and a control on or off. The kinds derive from it;
/// by itself it is the draft while no kind is chosen
/// </summary>
public class HostSourceDraft : SourceDraft
{
    #region Constants

    /// <summary>
    /// The kind of the SlimProto transport
    /// </summary>
    public const string SlimProtoValue = "slimproto";

    /// <summary>
    /// The kind of the RAAT transport
    /// </summary>
    private const string RaatValue = "raat";

    /// <summary>
    /// The SlimProto port a music server chosen without a port starts with
    /// </summary>
    private const int SlimProtoPort = 3483;

    /// <summary>
    /// The port the check of a Roon Core connects to over RAAT, where the Core is the one that connects to the players
    /// </summary>
    private const int RoonCorePort = 9332;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the draft on <paramref name="connection"/>
    /// </summary>
    /// <param name="connection">The fields the kinds on a host share</param>
    public HostSourceDraft(SourceConnection connection)
    {
        this.Connection = connection;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        this.Connection.Host = this.SavedHost;
        this.Connection.Transport = this.SavedTransportKind;
        this.Connection.Port = (this.Stored?.Transport as TransportSettings.SlimProto)?.Port;
        this.Connection.Control = this.SavedControl;
    }

    /// <summary>
    /// The saved source is back on its transport and another one starts on SlimProto; without a port it starts on the
    /// default one
    /// </summary>
    public override void Choose()
    {
        this.ChooseTransport(this.SavedTransportKind);
    }

    /// <summary>
    /// Takes a transport; without a port it starts on the default one
    /// </summary>
    /// <param name="kind">The kind of the transport</param>
    public void ChooseTransport(string kind)
    {
        this.Connection.Transport = kind;
        this.Connection.Port ??= SlimProtoPort;
    }

    /// <inheritdoc/>
    public override string? Problem(bool control)
    {
        UriHostNameType host = Uri.CheckHostName(this.Host);
        if (host == UriHostNameType.Unknown)
            return "source.invalidHost";
        if (this.Connection.Transport == RaatValue && host == UriHostNameType.IPv6)
            return "source.raatHost";
        if (this.Transport is null)
            return "source.portInvalid";
        return control && this.Connection.Control ? this.ControlProblem() : null;
    }

    /// <inheritdoc/>
    public override SourceUpdate? Update(bool control) => null;

    #endregion

    #region Protected methods

    /// <summary>
    /// Why the control, which is on, cannot be saved
    /// </summary>
    /// <returns>The key of the text of the problem, or <see langword="null"/> without one</returns>
    protected virtual string? ControlProblem() => null;

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => string.Empty;

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.HostSourceFields);

    /// <summary>
    /// The fields the kinds on a host share
    /// </summary>
    public SourceConnection Connection { get; }

    /// <inheritdoc/>
    public override bool IsSaved => this.Stored is not null;

    /// <inheritdoc/>
    public override bool Dirty =>
        !this.AtSavedAddress
        || this.Connection.Control != this.SavedControl
        || (this.Connection.Control && this.ControlDirty);

    /// <inheritdoc/>
    public override SourceCheckRequest? Address
    {
        get
        {
            if (string.IsNullOrEmpty(this.Host) || this.Transport is not TransportSettings transport)
                return null;
            ushort port = transport is TransportSettings.SlimProto slimProto ? slimProto.Port : (ushort)RoonCorePort;
            return new SourceCheckRequest(this.Host, port);
        }
    }

    /// <summary>
    /// The stream goes over SlimProto, on the port of the music server
    /// </summary>
    public bool OnSlimProto => this.Connection.Transport == SlimProtoValue;

    /// <inheritdoc/>
    protected override bool HasControl => this.Connection.Control && this.SavedControl;

    /// <inheritdoc/>
    protected override bool AtSavedAddress =>
        this.Host == this.SavedHost && this.Transport == this.Stored?.Transport;

    /// <summary>
    /// The host, trimmed
    /// </summary>
    protected string Host => this.Connection.Host.Trim();

    /// <summary>
    /// The transport of the draft; <see langword="null"/> while the port is not valid
    /// </summary>
    protected TransportSettings? Transport => this.Connection.Transport == RaatValue ? new TransportSettings.Raat()
        : this.Connection.Port is int port and >= 1 and <= 65535 ? new TransportSettings.SlimProto((ushort)port)
        : null;

    /// <summary>
    /// The host of the saved source, empty when it is of another kind
    /// </summary>
    protected string SavedHost => this.Stored?.Host ?? string.Empty;

    /// <summary>
    /// What the saved source has of the shared fields; <see langword="null"/> when it is of another kind
    /// </summary>
    protected virtual HostSource? Stored => null;

    /// <summary>
    /// The fields of the control, which is on, differ from the saved ones
    /// </summary>
    protected virtual bool ControlDirty => false;

    /// <summary>
    /// The saved source is of this kind and has its control on
    /// </summary>
    private bool SavedControl => this.Stored?.Control == true;

    /// <summary>
    /// The kind of transport of the saved source, SlimProto when it is of another kind
    /// </summary>
    private string SavedTransportKind => this.Stored?.Transport is TransportSettings.Raat ? RaatValue : SlimProtoValue;

    #endregion

    #region Nested classes

    /// <summary>
    /// The shared fields of a saved source
    /// </summary>
    /// <param name="Host">The host of the music server</param>
    /// <param name="Transport">The transport of the stream</param>
    /// <param name="Control">The control of the music server is on</param>
    protected sealed record HostSource(string Host, TransportSettings Transport, bool Control);

    #endregion
}
