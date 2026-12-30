// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using System.Text.Json;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A LuxDSP player known to the control of LMS, which sends the volumes the player takes on its device to LMS with
/// <c>mixer volume</c>. LMS answers each with the <c>audg</c> of that volume.
/// </summary>
internal sealed class LmsPlayerLink : PlayerLink
{
    #region Fields

    /// <summary>
    /// The JSON-RPC interface of LMS
    /// </summary>
    private readonly LmsRpcClient _rpc;

    /// <summary>
    /// The id LMS knows the player by
    /// </summary>
    private readonly string _musicServerPlayerId;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts sending the volumes of <paramref name="player"/> through <paramref name="rpc"/>
    /// </summary>
    /// <param name="rpc">The JSON-RPC interface of LMS</param>
    /// <param name="player">The player</param>
    /// <param name="closed">Called once when the link is disposed</param>
    /// <param name="logger">The log of the volumes sent</param>
    public LmsPlayerLink(LmsRpcClient rpc, PlayerIdentity player, Action closed, ILogger logger)
        : base("LMS", player, closed, logger)
    {
        this._rpc = rpc;
        this._musicServerPlayerId = player.Mac.ToString();
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override int? Send(int volume)
    {
        this.Queue(volume);
        return volume;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task SendVolumeAsync(int volume)
    {
        try
        {
            await this._rpc.SetVolumeAsync(this._musicServerPlayerId, volume);
        }
        catch (Exception error)
        {
            if (!(error is HttpRequestException || error is IOException || error is TaskCanceledException
                || error is JsonException || error is ObjectDisposedException))
                throw;
            throw new ControlException(ControlErrorKind.Failed, error.Message, error);
        }
    }

    /// <inheritdoc/>
    protected override string? FailureOf(ControlException error) => "lms_volume_not_sent";

    #endregion
}
