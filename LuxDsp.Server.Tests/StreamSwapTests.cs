// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Media;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Engine.Sources;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using System.Buffers;
using System.Globalization;
using System.Threading.Channels;
using Stream = LuxDsp.Engine.Pipeline.Stream;

namespace LuxDsp.Server.Tests;

/// <summary>
/// A stream of two gapless DSD64 tracks whose profile changes while it plays: what the player receives, where the new
/// epoch puts it and what the stream measures. The chains are a shell that copies its input in the place of SoX,
/// behind the delay the chain declares.
/// </summary>
public sealed class StreamSwapTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The bit rate of the tracks and of the output
    /// </summary>
    private const uint Rate = 2_822_400;

    /// <summary>
    /// The bytes of a second of both channels
    /// </summary>
    private const int SecondBytes = (int)(Rate / 4);

    /// <summary>
    /// The bytes of each track: three seconds
    /// </summary>
    private const int TrackBytes = SecondBytes * 3;

    /// <summary>
    /// The samples at the working rate the filter of <see cref="Filtered"/> delays the signal by
    /// </summary>
    private const int FilterDelay = 8820;

    /// <summary>
    /// The program of the chains: it copies the DFF stream, with the delay of a chain that filters after the header,
    /// and counts one more clipped sample at every progress line until it ends
    /// </summary>
    private const string Program = """
        (n=0; while kill -0 $$ 2>/dev/null; do n=$((n+1)); printf 'In:0 Clip:%s \r' $n >&2; sleep 0.02; done) &
        case "$*" in *impulse:*) dd bs=130 count=1 2>/dev/null; head -c "$0" /dev/zero;; esac
        exec cat
        """;

    #endregion

    #region Fields

    /// <summary>
    /// The audio of both tracks, in which every position is recognizable
    /// </summary>
    private readonly byte[] _audio = new byte[TrackBytes * 2];

    /// <summary>
    /// Stops the stream and the player
    /// </summary>
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();

    /// <summary>
    /// The player
    /// </summary>
    private readonly Player _player;

    /// <summary>
    /// The stream
    /// </summary>
    private readonly Stream _stream;

    /// <summary>
    /// The running stream
    /// </summary>
    private Task _running = Task.CompletedTask;

    #endregion

    #region Constructor

    /// <summary>
    /// Prepares the stream with the first track
    /// </summary>
    public StreamSwapTests()
    {
        new Random(1).NextBytes(this._audio);
        this._player = new Player(this._cancel);
        string delay = (Filtered().Latency / 4).ToString(CultureInfo.InvariantCulture);
        this._stream = new Stream(
            new Invocation("/bin/sh", ["-c", Program, delay]), Gain(-3), this.Track(1), this._player.Handle, new WireU64(1), true,
            this._player.Events, NullLogger.Instance, () => false, this._cancel.Token);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the stream and queues the second track
    /// </summary>
    public async Task InitializeAsync()
    {
        this._running = this._stream.RunAsync();
        await this._stream.Handle.EnqueueAsync(this.Track(2));
    }

    /// <summary>
    /// Stops the stream
    /// </summary>
    public async Task DisposeAsync()
    {
        this._cancel.Cancel();
        await this._running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        this._cancel.Dispose();
    }

    /// <summary>
    /// The new chain goes on from the byte the player stopped at, without its preroll and its delay, at the position the
    /// old epoch stopped at; the timeline goes on counting the same track
    /// </summary>
    /// <param name="filtered">The new chain delays the signal</param>
    /// <param name="second">The player stops in the second track, less than a preroll after its start</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ANewProfileGoesOnFromTheByteThePlayerStoppedAt(bool filtered, bool second)
    {
        int stopped = second ? TrackBytes + SecondBytes / 10 : SecondBytes * 2;
        await this.PlayToAsync(1, 0, stopped);

        this._stream.Handle.Swap(new WireU64(2), filtered ? Filtered() : Gain(-6), true);
        await this._player.ReceiveAsync(2, SecondBytes);

        Assert.Equal((ulong)stopped * 4, this._player.StartOf(2));
        Assert.Equal(this._audio.AsSpan(stopped, SecondBytes), this._player.Received(2).AsSpan(0, SecondBytes));
        ulong start = second ? (ulong)TrackBytes * 4 : 0;
        ElapsedUnits? elapsed = this._stream.Handle.Elapsed(new WireU64(2), (ulong)(stopped + 800) * 4);
        Assert.Equal(new ElapsedUnits((ulong)(stopped + 800) * 4 - start, Rate), elapsed);
    }

    /// <summary>
    /// A second change starts from the position the first one left, delay included
    /// </summary>
    [Fact]
    public async Task ASecondChangeGoesOnFromTheFirst()
    {
        await this.PlayToAsync(1, 0, SecondBytes);
        this._stream.Handle.Swap(new WireU64(2), Filtered(), true);
        await this.PlayToAsync(2, SecondBytes, SecondBytes * 2);
        this._stream.Handle.Swap(new WireU64(3), Gain(-6), true);
        await this._player.ReceiveAsync(3, SecondBytes);

        Assert.Equal((ulong)SecondBytes * 2 * 4, this._player.StartOf(3));
        Assert.Equal(this._audio.AsSpan(SecondBytes * 2, SecondBytes), this._player.Received(3).AsSpan(0, SecondBytes));
    }

    /// <summary>
    /// A chain changed just after a track started, whose preroll runs in the track before, already played past, is
    /// measured in the playing track
    /// </summary>
    [Fact]
    public async Task AChainThatStartsInAPlayedTrackIsMeasured()
    {
        await this.PlayToAsync(1, 0, TrackBytes + SecondBytes / 10);
        this._stream.Handle.Swap(new WireU64(2), Gain(-6), true);
        await this._player.ReceiveAsync(2, SecondBytes);

        ulong? clipped = this._stream.Handle.Meters.View().Chain?.ClippedLive;
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (this._stream.Handle.Meters.View().Chain?.ClippedLive == clipped)
            await Task.Delay(10, timeout.Token);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The player receives <paramref name="epoch"/>, which starts at <paramref name="from"/>, and plays it up to
    /// <paramref name="to"/>, where it stops when asked to
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="from">The byte of the stream the epoch starts at</param>
    /// <param name="to">The byte of the stream the player reaches</param>
    private async Task PlayToAsync(ulong epoch, int from, int to)
    {
        await this._player.ReceiveAsync(epoch, to - from);
        this._player.Position = (ulong)to * 4;
        foreach (TimelineEvent passed in this._stream.Handle.Observe(new WireU64(epoch), this._player.Position, false).Events)
        {
            if (passed is TimelineEvent.TrackStarted started)
                this._stream.Handle.Meters.SetPlaying(started.TrackId);
        }
    }

    /// <summary>
    /// The track <paramref name="trackId"/> of the stream
    /// </summary>
    /// <param name="trackId">The track, from 1</param>
    /// <returns>The track</returns>
    private PreparedTrack Track(int trackId)
    {
        MemoryStream audio = new MemoryStream(this._audio, (trackId - 1) * TrackBytes, TrackBytes);
        return new PreparedTrack((ulong)trackId, new TrackInput.Dsd(DsdReader.OfRaw(new PushedSource(audio, this._cancel.Token)), Rate), null);
    }

    /// <summary>
    /// The plan of a profile that is a gain
    /// </summary>
    /// <param name="gainDb">The gain</param>
    /// <returns>The plan, without delay</returns>
    private static StreamPlan Gain(double gainDb) => Plan(new GainElement("gain", "Gain", false, LuxDsp.Engine.Profiles.Channels.All, gainDb), new ImpulseResolver());

    /// <summary>
    /// The plan of a profile that is an impulse with its peak at <see cref="FilterDelay"/>
    /// </summary>
    /// <returns>The plan</returns>
    private static StreamPlan Filtered()
    {
        string id = Guid.NewGuid().ToString();
        ImpulseResolver resolver = new ImpulseResolver();
        resolver.Entries[id] = new ResolvedImpulse(id, "Impulse", [new ChannelRole.EveryChannel()], new SortedDictionary<uint, ResolvedVariant>
        {
            [Conversions.DsdWorkingRateHz] = new ResolvedVariant(string.Empty, FilterDelay, FilterDelay * 2 + 1, ["impulse"]),
        });
        return Plan(new FirElement("fir", "Fir", false, id), resolver);
    }

    /// <summary>
    /// The plan of a profile of one element
    /// </summary>
    /// <param name="element">The element</param>
    /// <param name="resolver">The impulses it refers to</param>
    /// <returns>The plan</returns>
    private static StreamPlan Plan(Element element, ImpulseResolver resolver)
    {
        ProfileDocument document = new ProfileDocument(ProfileDocument.FormatName, ProfileDocument.SchemaVersion, "Profile", false, 0, [element]);
        RuntimeChain chain = RuntimeChain.Resolve(
            new LoadedProfile(document, resolver), PlayerConversion.Default, new Source.Dsd(Rate), Player.Formats, new ChainBackend.Cpu(false));
        return new StreamPlan(chain, new Front.Dsd(Rate), 1);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A player of DSD64 that keeps what it receives of each epoch, grants only the credit the test asks for and stops
    /// at the position the test sets
    /// </summary>
    private sealed class Player
    {
        #region Static fields

        /// <summary>
        /// The formats of the player
        /// </summary>
        public static readonly Capabilities Formats = new Capabilities
        {
            Formats = ValueList.Create<AudioFormat>(
            [
                new AudioFormat.Dsd
                {
                    Packing = DsdPacking.Raw,
                    Layout = DsdLayout.Interleaved,
                    BitRateHz = Rate,
                    Channels = 2,
                    BitOrder = DsdBitOrder.MsbFirst,
                },
            ]),
            MaxAudioPayload = 16 * 1024,
        };

        #endregion

        #region Fields

        /// <summary>
        /// The commands of the stream
        /// </summary>
        private readonly Channel<ControlMessage> _control = Channel.CreateUnbounded<ControlMessage>();

        /// <summary>
        /// The blocks of the stream
        /// </summary>
        private readonly AudioQueue _audio = new AudioQueue();

        /// <summary>
        /// The messages of the player
        /// </summary>
        private readonly EventBroadcast _messages;

        /// <summary>
        /// The flow of the session
        /// </summary>
        private readonly SendFlow _flow = new SendFlow(default, Formats, new PlayerClock(0)) { VolumeCurve = null };

        /// <summary>
        /// The events of the stream
        /// </summary>
        private readonly Channel<StreamEvent> _events = Channel.CreateUnbounded<StreamEvent>();

        /// <summary>
        /// The audio received, by epoch, with the position of its first block
        /// </summary>
        private readonly Dictionary<ulong, (ulong Start, MemoryStream Audio)> _received = [];

        /// <summary>
        /// Stops the player
        /// </summary>
        private readonly CancellationToken _cancel;

        #endregion

        #region Constructor

        /// <summary>
        /// Starts the player
        /// </summary>
        /// <param name="cancel">Stops the player</param>
        public Player(CancellationTokenSource cancel)
        {
            this._cancel = cancel.Token;
            this._messages = new EventBroadcast(cancel.Token);
            this.Handle = new PlayerHandle(default, this._control.Writer, this._audio, this._messages, this._flow, cancel, NullLogger.Instance);
            _ = this.AnswerAsync();
            _ = this.TakeAsync();
            _ = this.AcknowledgeAsync();
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Grants <paramref name="epoch"/> the credit of <paramref name="bytes"/>, in whole blocks, and waits until it
        /// holds them
        /// </summary>
        /// <param name="epoch">The epoch</param>
        /// <param name="bytes">The bytes from its start</param>
        public async Task ReceiveAsync(ulong epoch, int bytes)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(this._cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            WireU64 granted = new WireU64((ulong)(bytes + Formats.MaxAudioPayload));
            while (this.Handle.ReportingState(new WireU64(epoch)) is null)
                await Task.Delay(5, timeout.Token);
            lock (this._flow.Gate)
                Assert.Null(this._flow.GrantCredit(new WireU64(epoch), granted));
            this._messages.Send(new ControlMessage.Credit { Session = default, Epoch = new WireU64(epoch), TotalGrantedBytes = granted });
            while (this.Received(epoch).Length < bytes)
                await Task.Delay(5, timeout.Token);
        }

        /// <summary>
        /// The audio received of <paramref name="epoch"/>
        /// </summary>
        /// <param name="epoch">The epoch</param>
        /// <returns>The bytes</returns>
        public byte[] Received(ulong epoch)
        {
            lock (this._received)
                return this._received.TryGetValue(epoch, out (ulong Start, MemoryStream Audio) received) ? received.Audio.ToArray() : [];
        }

        /// <summary>
        /// The output position of the first block of <paramref name="epoch"/>
        /// </summary>
        /// <param name="epoch">The epoch</param>
        /// <returns>The position</returns>
        public ulong StartOf(ulong epoch)
        {
            lock (this._received)
                return this._received[epoch].Start;
        }

        #endregion

        #region Private methods

        /// <summary>
        /// Prepares and stops the epochs as the stream asks
        /// </summary>
        private async Task AnswerAsync()
        {
            await foreach (ControlMessage message in this._control.Reader.ReadAllAsync(this._cancel))
            {
                switch (message)
                {
                    case ControlMessage.Prepare prepare:
                        lock (this._flow.Gate)
                            this._flow.AcceptPrepared(prepare.Epoch, prepare.Format, prepare.LatencyUnits);
                        this._messages.Send(new ControlMessage.Prepared
                        {
                            Session = prepare.Session,
                            Epoch = prepare.Epoch,
                            Format = prepare.Format,
                            LatencyUnits = prepare.LatencyUnits,
                            Output = new OutputDevice
                            {
                                Format = new DeviceFormat.Dsd { BitRateHz = Rate, Transport = DsdTransport.Native8 },
                                Volume = VolumeControl.Fixed,
                            },
                        });
                        break;
                    case ControlMessage.Stop stop:
                        lock (this._flow.Gate)
                            this._flow.CompleteTerminal(stop.Epoch.Value, TerminalKind.Stop);
                        this._messages.Send(new ControlMessage.Stopped { Session = stop.Session, Epoch = stop.Epoch, Position = new WireU64(this.Position) });
                        break;
                }
            }
        }

        /// <summary>
        /// Keeps the blocks
        /// </summary>
        private async Task TakeAsync()
        {
            while (await this._audio.ReadAsync(this._cancel) is AudioOutbound block)
            {
                if (block.Data is null)
                    continue;
                lock (this._received)
                {
                    if (!this._received.TryGetValue(block.Header.Epoch.Value, out (ulong Start, MemoryStream Audio) received))
                    {
                        received = (block.Header.Position.Value, new MemoryStream());
                        this._received.Add(block.Header.Epoch.Value, received);
                    }
                    received.Audio.Write(block.Data, 0, block.Length);
                }
                ArrayPool<byte>.Shared.Return(block.Data);
            }
        }

        /// <summary>
        /// Acknowledges the events of the stream, as the playback does
        /// </summary>
        private async Task AcknowledgeAsync()
        {
            await foreach (StreamEvent message in this._events.Reader.ReadAllAsync(this._cancel))
            {
                switch (message)
                {
                    case StreamEvent.Prepared prepared:
                        prepared.Acknowledged.TrySetResult();
                        break;
                    case StreamEvent.Swapping swapping:
                        swapping.Acknowledged.TrySetResult();
                        break;
                }
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// The commands and the audio towards the player
        /// </summary>
        public PlayerHandle Handle { get; }

        /// <summary>
        /// Where the stream reports
        /// </summary>
        public ChannelWriter<StreamEvent> Events => this._events.Writer;

        /// <summary>
        /// The output position the player has played
        /// </summary>
        public ulong Position { get; set; }

        #endregion
    }

    #endregion
}
