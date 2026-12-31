// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Players;
using LuxHPA.Protocol.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using System.Threading.Channels;

namespace LuxDsp.Server.Tests;

/// <summary>
/// A player of DSD64 without connections: the test reads what the server queues for it and applies its answers to the
/// flow, as the registry does
/// </summary>
internal sealed class FlowPlayer
{
    #region Constants

    /// <summary>
    /// The bit rate of the player
    /// </summary>
    public const uint BitRate = 2_822_400;

    #endregion

    #region Static fields

    /// <summary>
    /// The format of the player
    /// </summary>
    public static readonly AudioFormat Format = new AudioFormat.Dsd
    {
        Packing = DsdPacking.Raw,
        Layout = DsdLayout.Interleaved,
        BitRateHz = BitRate,
        Channels = 2,
        BitOrder = DsdBitOrder.MsbFirst,
    };

    #endregion

    #region Fields

    /// <summary>
    /// The session
    /// </summary>
    private readonly SessionId _session = new SessionId("0123456789abcdef"u8);

    /// <summary>
    /// The flow of the session
    /// </summary>
    private readonly SendFlow _flow;

    /// <summary>
    /// The messages of the player towards the subscribers
    /// </summary>
    private readonly EventBroadcast _events = new EventBroadcast(CancellationToken.None);

    #endregion

    #region Constructor

    /// <summary>
    /// A player whose control queue holds <paramref name="controls"/> messages
    /// </summary>
    /// <param name="controls">The messages the control queue holds</param>
    public FlowPlayer(int controls)
    {
        this.Control = Channel.CreateBounded<ControlMessage>(controls);
        Capabilities capabilities = new Capabilities
        {
            Formats = ValueList.Create<AudioFormat>([Format]), MaxAudioPayload = 16 * 1024,
        };
        this._flow = new SendFlow(this._session, capabilities, new PlayerClock(0))
        {
            VolumeCurve = null,
        };
        this.Handle = new PlayerHandle(
            this._session,
            this.Control.Writer,
            this.Audio,
            this._events,
            this._flow,
            new CancellationTokenSource(),
            NullLogger.Instance);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Takes the <c>Prepare</c> of the next epoch from the control queue and answers it with <c>Prepared</c> and a
    /// credit of <paramref name="granted"/> bytes
    /// </summary>
    /// <param name="granted">The bytes granted</param>
    /// <returns>The epoch</returns>
    public async Task<WireU64> PrepareAsync(ulong granted)
    {
        ControlMessage.Prepare prepare = Assert.IsType<ControlMessage.Prepare>(await this.ReadAsync());
        lock (this._flow.Gate)
        {
            Assert.Null(this._flow.AcceptPrepared(prepare.Epoch, prepare.Format, prepare.LatencyUnits));
            Assert.Null(this._flow.GrantCredit(prepare.Epoch, new WireU64(granted)));
        }
        this._events.Send(new ControlMessage.Prepared
        {
            Session = this._session,
            Epoch = prepare.Epoch,
            Format = prepare.Format,
            LatencyUnits = prepare.LatencyUnits,
            Output = new OutputDevice
            {
                Format = new DeviceFormat.Pcm { SampleRateHz = 48_000, Sample = DeviceSample.S32Le },
                Volume = VolumeControl.Fixed,
            },
        });
        return prepare.Epoch;
    }

    /// <summary>
    /// Takes the <c>Stop</c> of an epoch from the control queue and answers it: the player stopped before it played
    /// </summary>
    public async Task StopAsync()
    {
        ControlMessage.Stop stop = Assert.IsType<ControlMessage.Stop>(await this.ReadAsync());
        lock (this._flow.Gate)
        {
            Assert.True(this._flow.CompleteTerminal(stop.Epoch.Value, TerminalKind.Stop));
        }
        this._events.Send(new ControlMessage.Stopped
        {
            Session = this._session, Epoch = stop.Epoch, Position = new WireU64(0),
        });
    }

    /// <summary>
    /// The next message of the control queue, within 5 s
    /// </summary>
    /// <returns>The message</returns>
    public async Task<ControlMessage> ReadAsync() =>
        await this.Control.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    #endregion

    #region Properties

    /// <summary>
    /// The queue towards the control connection
    /// </summary>
    public Channel<ControlMessage> Control { get; }

    /// <summary>
    /// The queue towards the audio connection
    /// </summary>
    public AudioQueue Audio { get; } = new AudioQueue();

    /// <summary>
    /// The handle the playback sends with
    /// </summary>
    public PlayerHandle Handle { get; }

    #endregion
}
