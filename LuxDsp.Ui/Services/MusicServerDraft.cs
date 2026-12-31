// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of a music server LuxDSP plays the files of: its address, the certificate accepted for it and the music
/// libraries to show, chosen among those read from it
/// </summary>
public abstract class MusicServerDraft : SourceDraft
{
    #region Fields

    /// <summary>
    /// The libraries of the server, by its address and its user
    /// </summary>
    private readonly ServerChoices<Account, MusicLibrary> _read = new ServerChoices<Account, MusicLibrary>();

    /// <summary>
    /// The libraries chosen; <see langword="null"/> for all of the server, also those it will have
    /// </summary>
    private IReadOnlyList<MusicLibrary>? _chosen;

    /// <summary>
    /// The fingerprint of the certificate accepted, with the server it was accepted for
    /// </summary>
    private (string Server, string Fingerprint)? _certificate;

    /// <summary>
    /// What the server accepted at the last read; <see langword="null"/> when it refused it
    /// </summary>
    private Access? _accepted;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        this.Url = this.Stored?.Address ?? string.Empty;
        this._chosen = this.StoredChoice;
        this._certificate = null;
        if (this.Stored?.AcceptedCertificate is string certificate)
            this.Accept(certificate);
    }

    /// <inheritdoc/>
    public override void Choose()
    {
    }

    /// <summary>
    /// Fills the fields for a server the user has yet to enter
    /// </summary>
    /// <param name="address">The address of the server</param>
    public void Propose(string address)
    {
        this.Url = address;
        this._chosen = null;
        this._certificate = null;
    }

    /// <inheritdoc/>
    public abstract override SourceUpdate.MusicServer Update(bool control);

    /// <inheritdoc/>
    public override string? Problem(bool control) => this.Problem(this.AccessProblem);

    /// <inheritdoc/>
    public override async Task ReadAsync(LuxDspApi api)
    {
        Access? written = this.Written;
        this._accepted = null;
        await this._read.ReadAsync(this.Asked!, () => api.GetMusicLibrariesAsync(this.Kind, this.Update(true)));
        this._accepted = written;
    }

    /// <inheritdoc/>
    public override void Forget() => this._read.Forget();

    /// <inheritdoc/>
    public override void Accept(string certificate)
    {
        if (this.Server is Uri server)
            this._certificate = (server.Authority, certificate);
    }

    /// <summary>
    /// Whether a library is among those to show
    /// </summary>
    /// <param name="library">The library</param>
    /// <returns>Whether it is</returns>
    public bool IsChosen(MusicLibrary library) =>
        this._chosen is null || this._chosen.Any(chosen => chosen.Id == library.Id);

    /// <summary>
    /// Shows a library or not; all those of the server are the choice of any it will have too
    /// </summary>
    /// <param name="library">The library</param>
    /// <param name="chosen">Whether to show it</param>
    public void Choose(MusicLibrary library, bool chosen)
    {
        List<MusicLibrary> libraries =
            [.. this.Libraries.Where(other => other.Id == library.Id ? chosen : this.IsChosen(other))];
        bool all = libraries.Count == this.Libraries.Count && this._read.IsRead(this.Asked) && this.Gone.Count == 0;
        this._chosen = all ? null : libraries;
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Why the fields cannot be sent
    /// </summary>
    /// <param name="access">The key of the text of what the user lacks to enter the server, if anything</param>
    /// <returns>The key of the text of the problem, or <see langword="null"/> without one</returns>
    protected string? Problem(string? access)
    {
        if (this.Server is null)
            return "source.invalidAddress";
        return access ?? (this._chosen?.Count == 0 ? "source.librariesRequired" : null);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The address of a server
    /// </summary>
    /// <param name="text">The text of the address</param>
    /// <returns>
    /// The address, which ends with a slash however it is typed, or <see langword="null"/> when the text is not one
    /// </returns>
    private static Uri? Parse(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
        && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
        && address.UserInfo.Length + address.Query.Length + address.Fragment.Length == 0
            ? new Uri(address.AbsoluteUri.TrimEnd('/') + "/")
            : null;

    /// <summary>
    /// The ids of libraries
    /// </summary>
    /// <param name="libraries">The libraries</param>
    /// <returns>The ids</returns>
    private static HashSet<string> Ids(IReadOnlyList<MusicLibrary>? libraries) =>
        [.. (libraries ?? []).Select(library => library.Id)];

    #endregion

    #region Properties

    /// <summary>
    /// The address of the server, as typed
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// The libraries to choose among: those read from the server, with the ones chosen that are not among them
    /// </summary>
    public IReadOnlyList<MusicLibrary> Libraries =>
        [.. this._read.Of(this.Asked).UnionBy(this._chosen ?? [], library => library.Id)];

    /// <summary>
    /// The libraries chosen that the server no longer has
    /// </summary>
    public IReadOnlyList<MusicLibrary> Gone => this._read.IsRead(this.Asked)
        ? [.. (this._chosen ?? []).ExceptBy(Ids(this._read.Of(this.Asked)), library => library.Id)]
        : [];

    /// <summary>
    /// The fields tell what a read of the libraries needs
    /// </summary>
    public bool CanRead => this.Server is not null && this.AccessProblem is null;

    /// <summary>
    /// A read of the libraries is in flight
    /// </summary>
    public bool Reading => this._read.Reading;

    /// <inheritdoc/>
    public override bool Unread => this.CanRead && !this.Reading && !this._read.IsRead(this.Asked);

    /// <inheritdoc/>
    public override bool Unaccepted => this.CanRead && this.Written != this._accepted;

    /// <inheritdoc/>
    public override string ReadFailed => "source.librariesFailed";

    /// <inheritdoc/>
    public override object[] ProblemValues => [this.DefaultPort];

    /// <inheritdoc/>
    public override bool IsSaved => this.Stored is not null;

    /// <inheritdoc/>
    public override bool Dirty =>
        this.Text != (this.Stored?.Address ?? string.Empty)
        || this.Certificate != this.Stored?.AcceptedCertificate
        || !Ids(this._chosen).SetEquals(Ids(this.StoredChoice))
        || (this._chosen is null) != (this.StoredChoice is null);

    /// <inheritdoc/>
    public override SourceCheckRequest? Address =>
        this.Server is Uri server ? new SourceCheckRequest(server.DnsSafeHost, (ushort)server.Port) : null;

    /// <inheritdoc/>
    protected override bool AtSavedAddress => this.Server == Parse(this.Stored?.Address);

    /// <summary>
    /// The port the server listens on unless it is told another one
    /// </summary>
    protected abstract int DefaultPort { get; }

    /// <summary>
    /// The saved source; <see langword="null"/> when it is of another kind
    /// </summary>
    protected abstract SourceSettings.MusicServer? Stored { get; }

    /// <summary>
    /// The user the libraries are read as; empty when only the login tells
    /// </summary>
    protected virtual string Username => string.Empty;

    /// <summary>
    /// The password written, empty for the stored access
    /// </summary>
    protected virtual string Password => string.Empty;

    /// <summary>
    /// The key of the text of what the user lacks to enter the server; <see langword="null"/> without a lack
    /// </summary>
    protected abstract string? AccessProblem { get; }

    /// <summary>
    /// The libraries of a save, none for all
    /// </summary>
    protected IReadOnlyList<MusicLibrary> Chosen => this._chosen ?? [];

    /// <summary>
    /// The address typed, trimmed
    /// </summary>
    protected string Text => this.Url.Trim();

    /// <summary>
    /// The address typed; <see langword="null"/> while it is not one of a server
    /// </summary>
    private Uri? Server => Parse(this.Text);

    /// <summary>
    /// The server and the user whose libraries the fields choose among; <see langword="null"/> while they do not tell
    /// </summary>
    private Account? Asked => this.Server is Uri server ? new Account(server, this.Username) : null;

    /// <summary>
    /// What the fields enter the server with; <see langword="null"/> while they do not tell the server
    /// </summary>
    private Access? Written =>
        this.Asked is Account account ? new Access(account, this.Password, this.Certificate) : null;

    /// <summary>
    /// The fingerprint of the certificate accepted for the server written; <see langword="null"/> for none
    /// </summary>
    protected string? Certificate =>
        this._certificate is (string server, string fingerprint) && server == this.Server?.Authority
            ? fingerprint
            : null;

    /// <summary>
    /// The libraries of the saved source; <see langword="null"/> for all
    /// </summary>
    private IReadOnlyList<MusicLibrary>? StoredChoice =>
        this.Stored?.Libraries.Count > 0 ? this.Stored.Libraries : null;

    #endregion

    #region Nested classes

    /// <summary>
    /// A user of a server, who may not see all of its libraries
    /// </summary>
    /// <param name="Server">The address of the server</param>
    /// <param name="Username">The user</param>
    private sealed record Account(Uri Server, string Username);

    /// <summary>
    /// What a user enters a server with
    /// </summary>
    /// <param name="Account">The user</param>
    /// <param name="Password">The password, empty for the stored one</param>
    /// <param name="Certificate">The fingerprint of the certificate accepted, if any</param>
    private sealed record Access(Account Account, string Password, string? Certificate);

    #endregion
}
