// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// The RMS of each channel of a track over one step of <see cref="WaveformMeter.StepSeconds"/>, as a byte where 1 is
/// −40 dBFS or less and 255 is −3 dBFS or more, linear in dB in between
/// </summary>
/// <param name="TrackId">The track of the stream the step belongs to</param>
/// <param name="Unit">The front unit of the track the step starts at</param>
/// <param name="Left">The RMS of the left channel</param>
/// <param name="Right">The RMS of the right channel</param>
public readonly record struct WaveformPoint(ulong TrackId, ulong Unit, byte Left, byte Right);

/// <summary>
/// The track of the stream the player plays and how much of it it has played
/// </summary>
/// <param name="TrackId">The track of the stream</param>
/// <param name="Seconds">The seconds played of the track</param>
public readonly record struct HeardPosition(ulong TrackId, double Seconds);

/// <summary>
/// Measures the RMS of the tracks of a stream as the feeder reads them, before the chain and the volume: per block
/// only the sum of the squares of each channel, or the ones of each channel of DSD counted on windows of about half a
/// millisecond with the squares of their deviations summed, and once per step the root and the conversion to a byte. The points go to a ring the server reads at its own pace;
/// the feeder is the only writer. While <c>enabled</c> is off the meter counts the units of the steps and measures
/// nothing. DoP carried in PCM gives no points.
/// </summary>
public sealed class WaveformMeter
{
    #region Constants

    /// <summary>
    /// The seconds of a step
    /// </summary>
    public const double StepSeconds = 0.25;

    /// <summary>
    /// Slots of the ring: more points than the feeder and the player hold ahead of what is heard, and the one the
    /// feeder writes next
    /// </summary>
    private const int RingPoints = 1024;

    /// <summary>
    /// The seconds of a DSD window
    /// </summary>
    private const double DsdWindowSeconds = 0.0005;

    /// <summary>
    /// The RMS of the lowest byte above zero, in dBFS
    /// </summary>
    private const double FloorDb = -40;

    /// <summary>
    /// The RMS of the highest byte, in dBFS: a sine at full scale
    /// </summary>
    private const double TopDb = -3;

    /// <summary>
    /// The bytes of the left channel in a little-endian word of DSD
    /// </summary>
    private const ulong DsdLeft = 0x00FF00FF00FF00FF;

    /// <summary>
    /// The bytes of the right channel in a little-endian word of DSD
    /// </summary>
    private const ulong DsdRight = 0xFF00FF00FF00FF00;

    /// <summary>
    /// Frames at the start of a PCM step that are checked for the DoP markers
    /// </summary>
    private const int DopFrames = 4;

    #endregion

    #region Fields

    /// <summary>
    /// The last points written; the slot of the oldest one is the next the feeder writes
    /// </summary>
    private readonly WaveformPoint[] _ring = new WaveformPoint[RingPoints];

    /// <summary>
    /// Whether the meter measures, read at the start of each track and of each step
    /// </summary>
    private readonly Func<bool> _enabled;

    /// <summary>
    /// The front is DSD
    /// </summary>
    private readonly bool _dsd;

    /// <summary>
    /// Front units of a step
    /// </summary>
    private readonly ulong _stepUnits;

    /// <summary>
    /// Words of 64 bits of a DSD window
    /// </summary>
    private readonly int _windowWords;

    /// <summary>
    /// The amplitude of one bit of deviation in a DSD window: full scale is a window of all ones or all zeros
    /// </summary>
    private readonly double _dsdScale;

    /// <summary>
    /// Points written so far
    /// </summary>
    private long _written;

    /// <summary>
    /// The track measured
    /// </summary>
    private ulong _track;

    /// <summary>
    /// The front unit of the track the current step starts at
    /// </summary>
    private ulong _stepStart;

    /// <summary>
    /// Front units of the current step read so far
    /// </summary>
    private ulong _stepRead;

    /// <summary>
    /// The current step is measured
    /// </summary>
    private bool _measuring;

    /// <summary>
    /// The frames of the current step checked so far carry the DoP markers
    /// </summary>
    private bool _dop;

    /// <summary>
    /// The marker of the last frame checked in the current step; 0 before the first
    /// </summary>
    private int _marker;

    /// <summary>
    /// The sum of the squares of the left channel in the current step: of the samples for PCM, of the deviations in
    /// bits of the windows for DSD
    /// </summary>
    private double _left;

    /// <summary>
    /// The sum of the squares of the right channel in the current step
    /// </summary>
    private double _right;

    /// <summary>
    /// The squares summed in the current step: frames for PCM, windows for DSD
    /// </summary>
    private long _squares;

    /// <summary>
    /// Ones of the left channel in the current DSD window
    /// </summary>
    private int _onesLeft;

    /// <summary>
    /// Ones of the right channel in the current DSD window
    /// </summary>
    private int _onesRight;

    /// <summary>
    /// Words of the current DSD window read so far
    /// </summary>
    private int _windowRead;

    /// <summary>
    /// What the player has played, as the connection last observed it
    /// </summary>
    private Hearing? _hearing;

    #endregion

    #region Constructor

    /// <summary>
    /// A meter of a stream whose front is <paramref name="front"/>
    /// </summary>
    /// <param name="front">The front of the stream</param>
    /// <param name="enabled">Whether the meter measures</param>
    internal WaveformMeter(Front front, Func<bool> enabled)
    {
        this._enabled = enabled;
        this._dsd = front is Front.Dsd;
        this.Rate = front.Rate;
        this._stepUnits = (ulong)(front.Rate * StepSeconds);
        // One word holds 32 bits of each channel
        this._windowWords = Math.Max(1, (int)Math.Round(front.Rate * DsdWindowSeconds / 32));
        this._dsdScale = 2.0 / (this._windowWords * 32);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Adds the points written from <paramref name="from"/> on to <paramref name="into"/>; the ones the ring no longer
    /// holds are lost
    /// </summary>
    /// <param name="from">The count of points already read</param>
    /// <param name="into">Where the points go</param>
    /// <returns>The count of points read, for the next call</returns>
    public long Read(long from, List<WaveformPoint> into)
    {
        long written = Volatile.Read(ref this._written);
        long start = Math.Max(from, written - RingPoints + 1);
        int first = into.Count;
        for (long index = start; index < written; index++)
            into.Add(this._ring[index & (RingPoints - 1)]);
        // The points the feeder overwrote while they were copied, or may be overwriting now, are dropped
        long kept = Volatile.Read(ref this._written) - RingPoints + 1;
        if (kept > start)
            into.RemoveRange(first, (int)Math.Min(kept - start, written - start));
        return written;
    }

    /// <summary>
    /// The track the player plays and the seconds played of it now, from the last observation
    /// </summary>
    /// <returns>The position; <see langword="null"/> before the first observation</returns>
    public HeardPosition? Heard()
    {
        if (Volatile.Read(ref this._hearing) is not Hearing hearing)
            return null;
        double seconds = hearing.Milliseconds / 1000.0;
        if (hearing.Running)
            seconds += Stopwatch.GetElapsedTime(hearing.Timestamp).TotalSeconds;
        return new HeardPosition(hearing.TrackId, seconds);
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The feeder starts reading <paramref name="trackId"/>
    /// </summary>
    /// <param name="trackId">The track</param>
    internal void Start(ulong trackId)
    {
        this._track = trackId;
        this._stepStart = 0;
        this._windowRead = 0;
        this._onesLeft = 0;
        this._onesRight = 0;
        this.OpenStep();
    }

    /// <summary>
    /// Measures a block of the current track, as the feeder read it: whole frames of the front
    /// </summary>
    /// <param name="block">The block</param>
    internal void Measure(ReadOnlySpan<byte> block)
    {
        // A DSD byte holds four units of each channel, a PCM frame one
        int unitBytes = this._dsd ? 1 : Front.PcmFrameBytes;
        ulong units = this._dsd ? (ulong)block.Length * 4 : (ulong)(block.Length / Front.PcmFrameBytes);
        while (units > 0)
        {
            ulong take = Math.Min(units, this._stepUnits - this._stepRead);
            int bytes = (int)(this._dsd ? take / 4 : take * (ulong)unitBytes);
            ReadOnlySpan<byte> part = block[..bytes];
            if (this._measuring)
            {
                if (this._dsd)
                    this.MeasureDsd(part);
                else
                    this.MeasurePcm(part);
            }
            block = block[bytes..];
            units -= take;
            this._stepRead += take;
            if (this._stepRead == this._stepUnits)
                this.CloseStep();
        }
    }

    /// <summary>
    /// The current track ended: its last step, even when short, gives a point
    /// </summary>
    internal void Complete()
    {
        if (this._stepRead > 0)
            this.CloseStep();
    }

    /// <summary>
    /// The player has played <paramref name="milliseconds"/> of <paramref name="trackId"/>, and plays on when
    /// <paramref name="running"/>
    /// </summary>
    /// <param name="trackId">The track it plays</param>
    /// <param name="milliseconds">The milliseconds played</param>
    /// <param name="running">The output plays</param>
    internal void Hear(ulong trackId, uint milliseconds, bool running) =>
        Volatile.Write(ref this._hearing, new Hearing(trackId, milliseconds, running, Stopwatch.GetTimestamp()));

    /// <summary>
    /// The byte of an RMS of <paramref name="amplitude"/>, where 1 is full scale
    /// </summary>
    /// <param name="amplitude">The RMS</param>
    /// <returns>1 at −40 dBFS or less, 255 at −3 dBFS or more, linear in dB in between</returns>
    internal static byte Level(double amplitude)
    {
        double db = 20 * Math.Log10(amplitude);
        if (!(db > FloorDb))
            return 1;
        return db >= TopDb ? (byte)255 : (byte)(1 + Math.Round((db - FloorDb) / (TopDb - FloorDb) * 254));
    }

    #endregion

    #region Properties

    /// <summary>
    /// Front units per second
    /// </summary>
    public uint Rate { get; }

    #endregion

    #region Private methods

    /// <summary>
    /// Ends the current step with its point, unless it was not measured or carried DoP, and opens the next one
    /// </summary>
    private void CloseStep()
    {
        if (this._measuring && !this._dop && this._squares > 0)
        {
            double scale = this._dsd ? this._dsdScale : 1.0;
            this._ring[this._written & (RingPoints - 1)] = new WaveformPoint(this._track, this._stepStart,
                Level(Math.Sqrt(this._left / this._squares) * scale), Level(Math.Sqrt(this._right / this._squares) * scale));
            Volatile.Write(ref this._written, this._written + 1);
        }
        this._stepStart += this._stepRead;
        this.OpenStep();
    }

    /// <summary>
    /// Opens a step at <see cref="_stepStart"/>, measured when the switch is on
    /// </summary>
    private void OpenStep()
    {
        this._stepRead = 0;
        this._left = 0;
        this._right = 0;
        this._squares = 0;
        this._dop = !this._dsd;
        this._marker = 0;
        this._measuring = this._enabled();
    }

    /// <summary>
    /// Sums the squares of each channel of interleaved stereo float 64: the lanes of a vector alternate left and
    /// right. The first frames of a step, in one block or more, tell whether it carries DoP, which is then not
    /// measured.
    /// </summary>
    /// <param name="part">Whole frames</param>
    private void MeasurePcm(ReadOnlySpan<byte> part)
    {
        ReadOnlySpan<double> samples = MemoryMarshal.Cast<byte, double>(part);
        int frames = samples.Length / 2;
        int checkedFrames = (int)Math.Min(this._stepRead, DopFrames);
        for (int frame = 0; this._dop && frame < frames && checkedFrames < DopFrames; frame++, checkedFrames++)
            this._dop = this.TakeMarker(samples[frame * 2], samples[frame * 2 + 1]);
        if (this._dop && checkedFrames == DopFrames)
            return;

        int width = Vector<double>.Count;
        Vector<double> squares = Vector<double>.Zero;
        int index = 0;
        for (; index <= samples.Length - width; index += width)
        {
            Vector<double> vector = new Vector<double>(samples[index..]);
            squares += vector * vector;
        }
        double left = this._left;
        double right = this._right;
        for (int lane = 0; lane < width; lane += 2)
        {
            left += squares[lane];
            right += squares[lane + 1];
        }
        for (; index < samples.Length; index += 2)
        {
            left += samples[index] * samples[index];
            right += samples[index + 1] * samples[index + 1];
        }
        this._left = left;
        this._right = right;
        this._squares += frames;
    }

    /// <summary>
    /// Counts the ones of each channel of DSD in 64-bit words, two population counts a word, and sums the squares of
    /// how far each window strays from half; a tail shorter than a word is skipped
    /// </summary>
    /// <param name="part">Whole frames</param>
    private void MeasureDsd(ReadOnlySpan<byte> part)
    {
        ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(part);
        int onesLeft = this._onesLeft;
        int onesRight = this._onesRight;
        int windowRead = this._windowRead;
        int half = this._windowWords * 16;
        double left = this._left;
        double right = this._right;
        long squares = this._squares;
        while (!words.IsEmpty)
        {
            int take = Math.Min(this._windowWords - windowRead, words.Length);
            foreach (ulong word in words[..take])
            {
                onesLeft += BitOperations.PopCount(word & DsdLeft);
                onesRight += BitOperations.PopCount(word & DsdRight);
            }
            words = words[take..];
            windowRead += take;
            if (windowRead < this._windowWords)
                break;
            left += (double)(onesLeft - half) * (onesLeft - half);
            right += (double)(onesRight - half) * (onesRight - half);
            squares++;
            onesLeft = 0;
            onesRight = 0;
            windowRead = 0;
        }
        this._onesLeft = onesLeft;
        this._onesRight = onesRight;
        this._windowRead = windowRead;
        this._left = left;
        this._right = right;
        this._squares = squares;
    }

    /// <summary>
    /// Whether a frame carries the DoP marker that follows the one of the frame before: 0x05 and 0xFA alternate in the
    /// high byte of a 24-bit sample, the same in both channels
    /// </summary>
    /// <param name="left">The left sample</param>
    /// <param name="right">The right sample</param>
    /// <returns>Whether the frame carries it</returns>
    private bool TakeMarker(double left, double right)
    {
        int marker = Marker(left);
        bool follows = marker is 0x05 or 0xFA && marker != this._marker && Marker(right) == marker;
        this._marker = marker;
        return follows;
    }

    /// <summary>
    /// The high byte of <paramref name="sample"/> as a 24-bit integer
    /// </summary>
    /// <param name="sample">The sample, full scale at 1</param>
    /// <returns>The high byte</returns>
    private static int Marker(double sample) => ((int)Math.Round(sample * (1 << 23)) >> 16) & 0xFF;

    #endregion

    #region Nested classes

    /// <summary>
    /// What the player has played at <paramref name="Timestamp"/>
    /// </summary>
    /// <param name="TrackId">The track it plays</param>
    /// <param name="Milliseconds">The milliseconds played</param>
    /// <param name="Running">The output plays</param>
    /// <param name="Timestamp">When the connection observed it</param>
    private sealed record Hearing(ulong TrackId, uint Milliseconds, bool Running, long Timestamp);

    #endregion
}
