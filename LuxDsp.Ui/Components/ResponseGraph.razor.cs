// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using LuxHPA.Api;
using LuxHPA.Design.Geometry;
using LuxHPA.Design.Tokens;
using System.Globalization;
using System.Text;

namespace LuxDsp.Ui.Components;

/// <summary>
/// Magnitude and phase on a logarithmic frequency axis, with zoom, a readout cursor, and draggable EQ bands and curve knots
/// </summary>
public sealed partial class ResponseGraph : IAsyncDisposable
{
    #region Constants

    /// <summary>
    /// The dashes of a phase, dotted against the dashes of the magnitudes
    /// </summary>
    private const string PhaseDash = "2 4";

    /// <summary>
    /// The side of the marks of the reading cursor on the curves
    /// </summary>
    private const double ProbeMark = 7;

    /// <summary>
    /// The top of the plot, in pixels from the top of the graph: the band above it holds the toolbar
    /// </summary>
    private const double PlotTop = 52;

    /// <summary>
    /// The room right of the plot for the phase labels
    /// </summary>
    private const double PhaseRoom = 48;

    /// <summary>
    /// The room right of a plot without phase, for half the label of the highest frequency
    /// </summary>
    private const double EdgeRoom = 16;

    /// <summary>
    /// The room under the plot for the frequency labels
    /// </summary>
    private const double AxisRoom = 40;

    /// <summary>
    /// The most zoom steps of each axis
    /// </summary>
    private const int MaxZoom = 5;

    /// <summary>
    /// How much one zoom step narrows the range of an axis
    /// </summary>
    private const double ZoomRatio = 1.5;

    /// <summary>
    /// How much one wheel step scales the Q of a band
    /// </summary>
    private const double WheelQRatio = 1.1;

    /// <summary>
    /// The zoom, in steps, under which a pinch or a wheel shows the whole axis
    /// </summary>
    private const double ZoomSnap = 0.05;

    #endregion

    #region Static fields

    /// <summary>
    /// The magnitude scale of a graph with points, in dB
    /// </summary>
    private static readonly double[] s_peqMagnitudeTicks = [-36, -24, -12, 0, 12, 24];

    /// <summary>
    /// The phase scale, in degrees
    /// </summary>
    private static readonly int[] s_phaseTicks = [-180, -90, 0, 90, 180];

    /// <summary>
    /// The shape of the chip of the chosen band
    /// </summary>
    private static readonly ChipGeometry s_bandChip = ChipGeometry.For(LuxChips.Band);

    /// <summary>
    /// The colours of the curves after the first, which alone takes the accent
    /// </summary>
    private static readonly string[] s_colors = ["var(--lux-text-1)", "var(--lux-text-2)", "var(--lux-line)"];

    /// <summary>
    /// The dashes of the curves after the first, which is solid; they turn with the colours
    /// </summary>
    private static readonly string[] s_dashes = ["6 3", "2 3", "8 3 2 3"];

    /// <summary>
    /// The keys the reading cursor takes
    /// </summary>
    private static readonly string[] s_probeKeys = ["ArrowLeft", "ArrowRight", "ArrowDown", "ArrowUp", "Home", "End", "Escape"];

    /// <summary>
    /// The keys of the reading cursor that move it, which change nothing else on the page
    /// </summary>
    private static readonly string[] s_probeMoveKeys = ["ArrowLeft", "ArrowRight", "ArrowDown", "ArrowUp", "Home", "End"];

    /// <summary>
    /// The keys a point with a gain takes, which change nothing else on the page
    /// </summary>
    private static readonly string[] s_gainPointKeys = ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"];

    /// <summary>
    /// The keys a point without a gain takes, which change nothing else on the page
    /// </summary>
    private static readonly string[] s_frequencyPointKeys = ["ArrowLeft", "ArrowRight"];

    /// <summary>
    /// The steps a magnitude scale picks from, in units of a power of ten
    /// </summary>
    private static readonly double[] s_niceMagnitudeSteps = [1, 2, 2.5, 5, 10];

    /// <summary>
    /// The number of graphs created, which makes their element ids unique
    /// </summary>
    private static int s_nextPlotId;

    /// <summary>
    /// The viewport of a phone
    /// </summary>
    private static readonly string s_phoneMedia = string.Create(CultureInfo.InvariantCulture, $"(width < {WindowClasses.TabletMinWidth}px)");

    #endregion

    #region Fields

    /// <summary>
    /// The prefix of the ids of the elements of the graph
    /// </summary>
    private readonly string _plotClipId = "lux-response-plot-" + Interlocked.Increment(ref s_nextPlotId);

    /// <summary>
    /// Whether each path is drawn, by the key of its curve
    /// </summary>
    private readonly Dictionary<string, bool> _visibility = [];

    /// <summary>
    /// The element of the hit area of each point, by the key of the point
    /// </summary>
    private readonly Dictionary<string, ElementReference> _pointHits = [];

    /// <summary>
    /// The response the curves were last computed for
    /// </summary>
    private ResponseGraphData? _plottedResponse;

    /// <summary>
    /// The curves were computed with <see cref="ByPath"/> set
    /// </summary>
    private bool _plottedByPath;

    /// <summary>
    /// The curves were computed with points on the graph
    /// </summary>
    private bool _plottedWithPoints;

    /// <summary>
    /// The width of the graph on the page, in CSS pixels
    /// </summary>
    private double _graphWidth = 800;

    /// <summary>
    /// The height of the graph on the page, in CSS pixels
    /// </summary>
    private double _graphHeight = 300;

    /// <summary>
    /// The window is a phone's
    /// </summary>
    private bool _onPhone;

    /// <summary>
    /// The left of the plot: the room of the magnitude labels
    /// </summary>
    private double _plotLeft = 44;

    /// <summary>
    /// The band selected on the graph
    /// </summary>
    private string? _selectedBandId;

    /// <summary>
    /// The magnitude labels of the scale in use
    /// </summary>
    private double[] _magnitudeTicks = s_peqMagnitudeTicks;

    /// <summary>
    /// The magnitude labels without zoom
    /// </summary>
    private double[] _baseMagnitudeTicks = s_peqMagnitudeTicks;

    /// <summary>
    /// The zoom steps of the magnitude axis, fractional after a pinch or a wheel
    /// </summary>
    private double _magnitudeZoom;

    /// <summary>
    /// The zoom steps of the frequency axis, fractional after a pinch or a wheel
    /// </summary>
    private double _frequencyZoom;

    /// <summary>
    /// The curves of the view shown
    /// </summary>
    private List<GraphSeries> _series = [];

    /// <summary>
    /// The view shown when the graph is not drawn by path
    /// </summary>
    private ResponseView _view = ResponseView.Outputs;

    /// <summary>
    /// The magnitude range shown, in dB
    /// </summary>
    private PlotRange _magnitudeRange = new PlotRange(-36, 24);

    /// <summary>
    /// The frequency range shown, as natural logarithms of Hz
    /// </summary>
    private PlotRange _frequencyRange = new PlotRange(Math.Log(20), Math.Log(20000));

    /// <summary>
    /// The centre of the frequency range, from 0 at the lowest frequency to 1 at the highest
    /// </summary>
    private double _frequencyCenter = .5;

    /// <summary>
    /// The centre of the magnitude range, in dB
    /// </summary>
    private double _magnitudeCenter;

    /// <summary>
    /// The paths of the curves; null when they have to be built again
    /// </summary>
    private List<CurveGroup>? _cachedCurveGroups;

    /// <summary>
    /// The point being dragged
    /// </summary>
    private PointDrag? _dragging;

    /// <summary>
    /// The key of the point the user tapped or dragged, which a pinch or the wheel over it acts on; independent of the
    /// band the parent selects
    /// </summary>
    private string? _gesturePointKey;

    /// <summary>
    /// The pinch under way
    /// </summary>
    private PinchGesture? _pinch;

    /// <summary>
    /// The band whose Q the wheel is changing, and its Q when the wheel started
    /// </summary>
    private BandQ? _wheelQ;

    /// <summary>
    /// The knot the last move raised, until the parent keeps the knots in order
    /// </summary>
    private KnotMove? _movedKnot;

    /// <summary>
    /// The point that takes the focus after the next render
    /// </summary>
    private string? _focusPointKey;

    /// <summary>
    /// The frequency the reading cursor is at
    /// </summary>
    private double? _probeFrequency;

    /// <summary>
    /// The reading cursor has the keyboard focus
    /// </summary>
    private bool _probeFocused;

    /// <summary>
    /// The reading cursor stays where the user clicked
    /// </summary>
    private bool _probePinned;

    /// <summary>
    /// The pointer is over the plot
    /// </summary>
    private bool _pointerInPlot;

    /// <summary>
    /// The graph element
    /// </summary>
    private ElementReference _graph;

    /// <summary>
    /// The element that takes the keys of the reading cursor
    /// </summary>
    private ElementReference _probeTarget;

    /// <summary>
    /// The graph element the size observer was started on
    /// </summary>
    private string? _observedGraphId;

    /// <summary>
    /// The script of the graph, once its import started
    /// </summary>
    private Task<IJSObjectReference>? _module;

    /// <summary>
    /// The observer of the size and the gestures of the graph
    /// </summary>
    private IJSObjectReference? _graphWatcher;

    /// <summary>
    /// The reference the script calls back
    /// </summary>
    private DotNetObjectReference<ResponseGraph>? _receiver;

    /// <summary>
    /// The graph was disposed
    /// </summary>
    private bool _disposed;

    #endregion

    #region Public methods

    /// <summary>
    /// Takes the size the graph has on the page, so labels and touch targets keep their size
    /// </summary>
    /// <param name="width">The width in CSS pixels</param>
    /// <param name="height">The height in CSS pixels</param>
    /// <param name="onPhone">The window is a phone's</param>
    [JSInvokable]
    public void Resize(double width, double height, bool onPhone)
    {
        if (this._graphWidth == width && this._graphHeight == height && this._onPhone == onPhone)
            return;

        this._graphWidth = width;
        this._graphHeight = height;
        this._onPhone = onPhone;
        this._cachedCurveGroups = null;
        this.StateHasChanged();
    }

    /// <summary>
    /// Moves the reading cursor to a mouse or a pen hovering over the graph
    /// </summary>
    /// <param name="x">The x of the pointer in the graph</param>
    /// <param name="y">The y of the pointer in the graph</param>
    [JSInvokable]
    public void Probe(double x, double y)
    {
        this.InspectPointer(x, y);
        this.StateHasChanged();
    }

    /// <summary>
    /// Starts dragging a point, which becomes the one selected for gestures
    /// </summary>
    /// <param name="pointKey">The key of the point</param>
    /// <param name="clientX">The x of the pointer on the page</param>
    /// <param name="clientY">The y of the pointer on the page</param>
    [JSInvokable("StartDrag")]
    public async Task StartDragAsync(string pointKey, double clientX, double clientY)
    {
        GraphPoint? point = this.Points().Find(item => item.Key == pointKey);
        if (point is null || this._dragging is not null)
            return;

        this._dragging = new PointDrag(point.Key, clientX, clientY, this.X(point.FrequencyHz), this.Y(point.GainDb ?? 0));
        await this.TapPointAsync(point);
        this.StateHasChanged();
    }

    /// <summary>
    /// Moves the point being dragged to the pointer
    /// </summary>
    /// <param name="clientX">The x of the pointer on the page</param>
    /// <param name="clientY">The y of the pointer on the page</param>
    [JSInvokable("Drag")]
    public async Task DragAsync(double clientX, double clientY)
    {
        // The point dragged is found by its key: a knot keeps being dragged when the parent moves it to a new position
        PointDrag? drag = this._dragging;
        if (drag is null)
            return;
        GraphPoint? point = this.Points().Find(item => item.Key == drag.PointKey);
        if (point is null)
            return;

        if (!drag.Moved && Math.Sqrt(Math.Pow(clientX - drag.ClientX, 2) + Math.Pow(clientY - drag.ClientY, 2)) < 3)
            return;

        drag.Moved = true;

        // The viewBox has the size of the graph on the page, so a pointer offset in CSS pixels is an offset in the plot
        double y = Math.Clamp((drag.PointY + clientY - drag.ClientY - PlotTop) / this.PlotHeight, 0, 1);
        double frequency = this.FrequencyAt(drag.PointX + clientX - drag.ClientX);
        double frequencyHz = clientX == drag.ClientX ? point.FrequencyHz : Math.Clamp(Math.Floor(frequency + .5), this.ProbeMinimum(), this.ProbeMaximum());
        double gainDb = point.GainDb is null ? 0 : Math.Floor((this._magnitudeRange.Max - y * (this._magnitudeRange.Max - this._magnitudeRange.Min)) * 10 + .5) / 10;
        if (frequencyHz == point.FrequencyHz && gainDb == (point.GainDb ?? 0))
            return;

        await this.MovePointAsync(point, frequencyHz, gainDb);
    }

    /// <summary>
    /// Ends the drag of a point
    /// </summary>
    /// <param name="clientX">The last x of the pointer on the page</param>
    /// <param name="clientY">The last y of the pointer on the page</param>
    /// <param name="released">The pointer was released, so its last position counts</param>
    [JSInvokable("EndDrag")]
    public async Task EndDragAsync(double clientX, double clientY, bool released)
    {
        PointDrag? drag = this._dragging;
        if (drag is null)
            return;

        if (released)
            await this.DragAsync(clientX, clientY);

        // The focus goes with a knot dragged to a new position, so the arrow keys move it on
        if (drag.PointKey != drag.HitKey)
            this._focusPointKey = drag.PointKey;
        this._dragging = null;
        this.StateHasChanged();
    }

    /// <summary>
    /// Starts a pinch: on the Q of the band selected for gestures, otherwise on the view
    /// </summary>
    [JSInvokable]
    public void StartPinch()
    {
        EqElement? band = this.GestureBand();
        this._pinch = new PinchGesture(band?.Id, band?.Q ?? 0, this._frequencyRange, this._magnitudeRange);
    }

    /// <summary>
    /// Follows a pinch: fingers closing raise the Q of the band, or zoom the view in along the axes they close on, and
    /// fingers moving together pan the view
    /// </summary>
    /// <param name="distanceRatio">The distance of the fingers at the start over their distance now</param>
    /// <param name="scaleX">The horizontal span of the fingers now over the one at the start; 1 when it started too small</param>
    /// <param name="scaleY">The vertical span of the fingers now over the one at the start; 1 when it started too small</param>
    /// <param name="panX">How far the middle of the fingers moved right, in pixels</param>
    /// <param name="panY">How far the middle of the fingers moved down, in pixels</param>
    /// <param name="focusX">The x of the middle of the fingers in the graph at the start</param>
    /// <param name="focusY">The y of the middle of the fingers in the graph at the start</param>
    [JSInvokable("Pinch")]
    public async Task PinchAsync(double distanceRatio, double scaleX, double scaleY, double panX, double panY, double focusX, double focusY)
    {
        PinchGesture? pinch = this._pinch;
        if (pinch is null)
            return;

        if (pinch.BandId is not null)
        {
            await this.ChangeQAsync(pinch.BandId, pinch.Q * distanceRatio);
            return;
        }
        this.ZoomView(pinch.Frequency, pinch.Magnitude, scaleX, scaleY, focusX, focusY, panX, panY);
        this.StateHasChanged();
    }

    /// <summary>
    /// Ends a pinch with the last position of the fingers
    /// </summary>
    /// <param name="distanceRatio">The distance of the fingers at the start over their distance now</param>
    /// <param name="scaleX">The horizontal span of the fingers now over the one at the start; 1 when it started too small</param>
    /// <param name="scaleY">The vertical span of the fingers now over the one at the start; 1 when it started too small</param>
    /// <param name="panX">How far the middle of the fingers moved right, in pixels</param>
    /// <param name="panY">How far the middle of the fingers moved down, in pixels</param>
    /// <param name="focusX">The x of the middle of the fingers in the graph at the start</param>
    /// <param name="focusY">The y of the middle of the fingers in the graph at the start</param>
    [JSInvokable("EndPinch")]
    public async Task EndPinchAsync(double distanceRatio, double scaleX, double scaleY, double panX, double panY, double focusX, double focusY)
    {
        await this.PinchAsync(distanceRatio, scaleX, scaleY, panX, panY, focusX, focusY);
        this._pinch = null;
    }

    /// <summary>
    /// Changes the Q of the band selected for gestures with the wheel over it: up raises it
    /// </summary>
    /// <param name="steps">The wheel steps since the gesture started, up positive</param>
    /// <param name="first">The first update of the gesture, which takes the Q it starts from</param>
    [JSInvokable("WheelQ")]
    public async Task WheelQAsync(double steps, bool first)
    {
        if (first)
        {
            EqElement? band = this.GestureBand();
            this._wheelQ = band is null ? null : new BandQ(band.Id, band.Q);
        }
        if (this._wheelQ is not null)
            await this.ChangeQAsync(this._wheelQ.Id, this._wheelQ.Q * Math.Pow(WheelQRatio, steps));
    }

    /// <summary>
    /// Zooms one axis with the wheel around the pointer: up zooms in
    /// </summary>
    /// <param name="magnitude"><see langword="true"/> for the magnitude axis, <see langword="false"/> for the frequency axis</param>
    /// <param name="steps">The zoom steps since the previous update, up positive</param>
    /// <param name="x">The x of the pointer in the graph</param>
    /// <param name="y">The y of the pointer in the graph</param>
    [JSInvokable]
    public void WheelZoom(bool magnitude, double steps, double x, double y)
    {
        double scale = Math.Pow(ZoomRatio, steps);
        this.ZoomView(this._frequencyRange, this._magnitudeRange, magnitude ? 1 : scale, magnitude ? scale : 1, x, y, 0, 0);
        this.StateHasChanged();
    }

    /// <summary>
    /// Shows the whole range of both axes, on a double tap or a double click on the plot
    /// </summary>
    [JSInvokable]
    public void ResetView()
    {
        this.ResetZoom();
        this.StateHasChanged();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        this._disposed = true;
        this._receiver?.Dispose();

        // The observer goes with the graph's element; only the references are released. An import still under way or
        // failed has no reference to release, and a page that is gone took them with it
        try
        {
            if (this._graphWatcher is not null)
                await this._graphWatcher.DisposeAsync();
            if (this._module is not null && this._module.IsCompletedSuccessfully)
                await this._module.Result.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }
    }

    #endregion

    #region Protected methods

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        bool responseChanged = this.Response is null ? this._plottedResponse is not null : !this.Response.HasSameCurves(this._plottedResponse);
        if (responseChanged)
        {
            this._plottedResponse = this.Response;
            this.UpdateFrequencyRange();
        }
        if (responseChanged || this.ByPath != this._plottedByPath || this.HasPoints != this._plottedWithPoints)
        {
            this._plottedByPath = this.ByPath;
            this._plottedWithPoints = this.HasPoints;
            this.PlotSeries();
        }

        // The parent keeps the knots in frequency order, so a knot moved past another one comes back at a new position
        if (this._movedKnot is not null && !ReferenceEquals(this.Knots, this._movedKnot.Before))
        {
            KnotMove move = this._movedKnot;
            this._movedKnot = null;
            int index = -1;
            for (int position = 0; position < this.Knots.Count && index < 0; position++)
            {
                if (this.Knots[position] == move.Value)
                    index = position;
            }
            if (index >= 0 && "knot-" + index != move.Key)
            {
                if (this._gesturePointKey == move.Key)
                    this._gesturePointKey = "knot-" + index;
                if (this._dragging is not null)
                {
                    this._dragging.PointKey = "knot-" + index;
                }
                else
                {
                    this._focusPointKey = "knot-" + index;
                }
            }
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (this._focusPointKey is not null && this._pointHits.TryGetValue(this._focusPointKey, out ElementReference hit))
        {
            this._focusPointKey = null;
            await hit.FocusAsync();
        }

        // The graph is marked before the first await, so a render during the import does not observe it twice; a render
        // that removes or replaces the element meanwhile marks another one, and this attempt gives way to it
        if (this.Response is not null && this._observedGraphId != this._graph.Id)
        {
            ElementReference graph = this._graph;
            this._observedGraphId = graph.Id;
            await this.StopObservingAsync();
            IJSObjectReference script = await this.Module;
            if (this._disposed || this._observedGraphId != graph.Id)
                return;

            this._receiver ??= DotNetObjectReference.Create(this);
            IJSObjectReference? watcher = await script.InvokeAsync<IJSObjectReference?>("attachGraph", graph, this._receiver, s_phoneMedia);
            if (this._disposed || this._observedGraphId != graph.Id)
            {
                if (watcher is not null)
                {
                    await watcher.InvokeVoidAsync("disconnect");
                    await watcher.DisposeAsync();
                }
                return;
            }

            // An element no longer on the page is not observed; the render that brings the graph back observes it
            if (watcher is null)
                this._observedGraphId = null;
            this._graphWatcher = watcher;
        }
        else if (this.Response is null && this._observedGraphId is not null)
        {
            this._observedGraphId = null;
            await this.StopObservingAsync();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Stops the observer of the size and the gestures of the graph and releases it
    /// </summary>
    private async Task StopObservingAsync()
    {
        IJSObjectReference? observer = this._graphWatcher;
        this._graphWatcher = null;
        if (observer is not null)
        {
            await observer.InvokeVoidAsync("disconnect");
            await observer.DisposeAsync();
        }
    }

    /// <summary>
    /// Shows the view the user chose in the tabs
    /// </summary>
    /// <param name="tabId">The id of the tab</param>
    private void ViewChanged(string? tabId)
    {
        ResponseView next = this._view;
        if (tabId == this._plotClipId + "-overall")
        {
            next = ResponseView.Overall;
        }
        else if (tabId == this._plotClipId + "-outputs")
        {
            next = ResponseView.Outputs;
        }
        if (next == this._view)
            return;

        this._view = next;
        this.PlotSeries();
    }

    /// <summary>
    /// The name of a channel
    /// </summary>
    /// <param name="channel">The channel, from 1</param>
    /// <returns>Left, right, or the number</returns>
    private string ChannelName(int channel)
    {
        switch (channel)
        {
            case 1:
                return this.L["graph.left"];
            case 2:
                return this.L["graph.right"];
            default:
                return this.L["graph.channel", channel];
        }
    }

    /// <summary>
    /// The curves of the response in the view shown, and the magnitude scale that fits them
    /// </summary>
    private void PlotSeries()
    {
        this._series = this.BuildSeries();
        this._baseMagnitudeTicks = this.HasPoints ? s_peqMagnitudeTicks : FittedMagnitudeTicks(this._series);
        this.UpdateMagnitudeRange();
        this._cachedCurveGroups = null;
    }

    /// <summary>
    /// The curves of the view shown: each transfer when drawn by path, else each output, else the outputs together
    /// </summary>
    /// <returns>The curves</returns>
    private List<GraphSeries> BuildSeries()
    {
        IReadOnlyList<double> frequencies = this.Response?.FrequencyHz ?? [];
        int bins = frequencies.Count;
        IReadOnlyList<ResponseGraphTransfer> transfers = this.Response?.Transfers ?? [];
        List<int> outputs = transfers.Select(transfer => (int)transfer.OutputChannel).Distinct().Order().ToList();
        List<GraphSeries> series = new List<GraphSeries>();
        if (this.ByPath)
        {
            foreach (ResponseGraphTransfer transfer in transfers)
            {
                double?[] phase = new double?[transfer.PhaseRad.Count];
                for (int bin = 0; bin < phase.Length; bin++)
                    phase[bin] = transfer.PhaseRad[bin];
                series.Add(new GraphSeries(
                    transfer.InputChannel + ":" + transfer.OutputChannel,
                    () => transfer.Label ?? this.ChannelName(transfer.InputChannel) + " → " + this.ChannelName(transfer.OutputChannel),
                    series.Count,
                    transfer.MagnitudeDb,
                    phase,
                    frequencies));
            }
        }
        else if (this._view == ResponseView.Outputs)
        {
            foreach (int output in outputs)
            {
                SummedCurve sum = SumTransfers(transfers.Where(transfer => transfer.OutputChannel == output).ToList(), bins, 1);
                series.Add(new GraphSeries("output-" + output, () => this.ChannelName(output), series.Count, sum.Magnitude, sum.Phase, frequencies));
            }
        }
        else if (outputs.Count > 0)
        {
            // The mean of the outputs: a chain that changes nothing stays at 0 dB
            SummedCurve sum = SumTransfers(transfers, bins, 1.0 / outputs.Count);
            series.Add(new GraphSeries("overall", () => this.L["graph.overall"], 0, sum.Magnitude, sum.Phase, frequencies));
        }
        return series;
    }

    /// <summary>
    /// A magnitude scale that fits every curve, at least from -12 to 12 dB
    /// </summary>
    /// <param name="series">The curves</param>
    /// <returns>The labels of the scale</returns>
    private static double[] FittedMagnitudeTicks(List<GraphSeries> series)
    {
        double minimum = -12;
        double maximum = 12;
        foreach (GraphSeries curve in series)
        {
            foreach (double? value in curve.Magnitude)
            {
                if (value is not null && double.IsFinite(value.Value))
                {
                    minimum = Math.Min(minimum, value.Value);
                    maximum = Math.Max(maximum, value.Value);
                }
            }
        }
        double padding = (maximum - minimum) * 0.04;
        double step = NiceMagnitudeStep((maximum - minimum + 2 * padding) / 6);
        int first = (int)Math.Floor((minimum - padding) / step);
        int last = (int)Math.Ceiling((maximum + padding) / step);
        return [.. Enumerable.Range(first, last - first + 1).Select(index => index * step)];
    }

    /// <summary>
    /// The complex sum of <paramref name="transfers"/> scaled by <paramref name="scale"/>, as magnitude in dB and phase in
    /// radians: the response to the same signal on every input they come from. A missing transfer adds nothing
    /// </summary>
    /// <param name="transfers">The transfers to sum</param>
    /// <param name="bins">The number of analysed frequencies</param>
    /// <param name="scale">The factor of the sum</param>
    /// <returns>The magnitude and the phase at each frequency, null where there is no signal</returns>
    private static SummedCurve SumTransfers(IReadOnlyList<ResponseGraphTransfer> transfers, int bins, double scale)
    {
        double?[] magnitude = new double?[bins];
        double?[] phase = new double?[bins];
        for (int bin = 0; bin < bins; bin++)
        {
            double real = 0;
            double imaginary = 0;
            bool present = false;
            foreach (ResponseGraphTransfer transfer in transfers)
            {
                if (bin >= transfer.MagnitudeDb.Count || bin >= transfer.PhaseRad.Count)
                    continue;
                double? db = transfer.MagnitudeDb[bin];
                if (db is null || !double.IsFinite(db.Value) || !double.IsFinite(transfer.PhaseRad[bin]))
                    continue;

                double rad = transfer.PhaseRad[bin];
                double transferAmplitude = Math.Pow(10, db.Value / 20);
                real += transferAmplitude * Math.Cos(rad);
                imaginary += transferAmplitude * Math.Sin(rad);
                present = true;
            }
            double amplitude = Math.Sqrt(real * real + imaginary * imaginary) * scale;
            if (present && amplitude > 0)
            {
                magnitude[bin] = 20 * Math.Log10(amplitude);
                phase[bin] = Math.Atan2(imaginary, real);
            }
        }
        return new SummedCurve(magnitude, phase);
    }

    /// <summary>
    /// Whether a curve is drawn
    /// </summary>
    /// <param name="curve">The curve</param>
    /// <returns><see langword="true"/> for a curve with signal that the user did not hide</returns>
    private bool IsVisible(GraphSeries curve)
    {
        return curve.HasSignal && (!this.ByPath || this._visibility.GetValueOrDefault(curve.Key, true));
    }

    /// <summary>
    /// Shows or hides the curve of a path
    /// </summary>
    /// <param name="curve">The curve</param>
    /// <param name="visible">The curve is shown</param>
    private void Toggle(GraphSeries curve, bool visible)
    {
        if (!curve.HasSignal)
            return;
        this._visibility[curve.Key] = visible;
        this._cachedCurveGroups = null;
    }

    /// <summary>
    /// The lowest analysed frequency above 0 Hz
    /// </summary>
    /// <returns>The frequency; 20 Hz without a response</returns>
    private double MinimumFrequency()
    {
        foreach (double frequency in this.Response?.FrequencyHz ?? [])
        {
            if (frequency > 0)
                return frequency;
        }
        return 20;
    }

    /// <summary>
    /// The highest analysed frequency
    /// </summary>
    /// <returns>The frequency; 20 kHz without a response</returns>
    private double MaximumFrequency()
    {
        IReadOnlyList<double>? frequencies = this.Response?.FrequencyHz;
        return frequencies is null || frequencies.Count == 0 ? 20000 : frequencies[frequencies.Count - 1];
    }

    /// <summary>
    /// The whole frequency axis, as natural logarithms of Hz
    /// </summary>
    /// <returns>The range</returns>
    private PlotRange FullLogRange()
    {
        double minimum = this.MinimumFrequency();
        return new PlotRange(Math.Log(minimum), Math.Log(Math.Max(minimum, this.MaximumFrequency())));
    }

    /// <summary>
    /// A part of a range, around a centre, kept inside the range
    /// </summary>
    /// <param name="full">The whole range</param>
    /// <param name="center">The centre of the part</param>
    /// <param name="fraction">The width of the part, as a fraction of the whole</param>
    /// <returns>The part</returns>
    private static PlotRange CenteredRange(PlotRange full, double center, double fraction)
    {
        double width = (full.Max - full.Min) * fraction;
        double min = Math.Max(full.Min, Math.Min(full.Max - width, center - width / 2));
        return new PlotRange(min, min + width);
    }

    /// <summary>
    /// Takes the frequency range of the zoom and the centre in use
    /// </summary>
    private void UpdateFrequencyRange()
    {
        PlotRange full = this.FullLogRange();
        this._frequencyRange = CenteredRange(full, full.Min + this._frequencyCenter * (full.Max - full.Min), Math.Pow(ZoomRatio, -this._frequencyZoom));
        this._cachedCurveGroups = null;
    }

    /// <summary>
    /// Takes the magnitude range, its labels and the room of the labels from the zoom and the centre in use
    /// </summary>
    private void UpdateMagnitudeRange()
    {
        PlotRange previous = this._magnitudeRange;
        this._magnitudeRange = CenteredRange(new PlotRange(this._baseMagnitudeTicks[0], this._baseMagnitudeTicks[this._baseMagnitudeTicks.Length - 1]), this._magnitudeCenter, Math.Pow(ZoomRatio, -this._magnitudeZoom));
        if (this._magnitudeZoom == 0)
        {
            this._magnitudeTicks = this._baseMagnitudeTicks;
        }
        else
        {
            double step = NiceMagnitudeStep((this._magnitudeRange.Max - this._magnitudeRange.Min) / 6);
            int first = (int)Math.Ceiling(this._magnitudeRange.Min / step);
            int last = (int)Math.Floor(this._magnitudeRange.Max / step);
            this._magnitudeTicks = [.. Enumerable.Range(first, Math.Max(0, last - first + 1)).Select(index => index * step)];
        }
        double plotLeft = 44;
        foreach (double value in this._magnitudeTicks)
            plotLeft = Math.Max(plotLeft, this.Formats.NumberLabel(value, 1).Length * 7 + 12);
        if (previous != this._magnitudeRange || plotLeft != this._plotLeft)
            this._cachedCurveGroups = null;
        this._plotLeft = plotLeft;
    }

    /// <summary>
    /// Zooms the magnitude axis in or out
    /// </summary>
    /// <param name="direction">Positive to zoom in, negative to zoom out</param>
    private void ZoomMagnitude(int direction)
    {
        if (direction > 0 && this._magnitudeZoom == 0)
        {
            // The selected band, the reading, or the first curve shown at the frequency closest to 1 kHz
            double? center;
            EqElement? band = this.SelectedBand();
            if (band is not null)
            {
                center = band.GainDb ?? 0;
            }
            else
            {
                center = this.ProbeReading()?.Values.FirstOrDefault(value => value.Magnitude is not null)?.Magnitude;
            }
            if (center is null)
            {
                GraphSeries? curve = this._series.FirstOrDefault(this.IsVisible);
                center = curve is null ? 0 : MagnitudeNearest1kHz(curve, this.Response?.FrequencyHz ?? []);
            }
            this._magnitudeCenter = center.Value;
        }
        this._magnitudeZoom = Math.Clamp(this._magnitudeZoom + direction, 0, MaxZoom);
        this.UpdateMagnitudeRange();
    }

    /// <summary>
    /// The magnitude of a curve at the frequency closest to 1 kHz, on the logarithmic axis
    /// </summary>
    /// <param name="curve">The curve</param>
    /// <param name="frequencies">The analysed frequencies</param>
    /// <returns>The magnitude in dB; 0 when the curve has none</returns>
    private static double MagnitudeNearest1kHz(GraphSeries curve, IReadOnlyList<double> frequencies)
    {
        double magnitude = 0;
        double closest = double.PositiveInfinity;
        for (int bin = 0; bin < curve.Magnitude.Count && bin < frequencies.Count; bin++)
        {
            double? value = curve.Magnitude[bin];
            if (value is null || !double.IsFinite(value.Value) || frequencies[bin] <= 0)
                continue;

            double distance = Math.Abs(Math.Log(frequencies[bin] / 1000));
            if (distance < closest)
            {
                closest = distance;
                magnitude = value.Value;
            }
        }
        return magnitude;
    }

    /// <summary>
    /// Zooms the frequency axis in or out
    /// </summary>
    /// <param name="direction">Positive to zoom in, negative to zoom out</param>
    private void ZoomFrequency(int direction)
    {
        double previous = this._frequencyZoom;
        this._frequencyZoom = Math.Clamp(previous + direction, 0, MaxZoom);
        PlotRange full = this.FullLogRange();
        if (this._frequencyZoom == 0 || full.Max <= full.Min)
        {
            this._frequencyCenter = .5;
        }
        else
        {
            double? anchor = this._probeFrequency ?? this.SelectedBand()?.FrequencyHz;
            double center = previous == 0 && anchor > 0 ? Math.Log(anchor.Value) : (this._frequencyRange.Min + this._frequencyRange.Max) / 2;
            this._frequencyCenter = (center - full.Min) / (full.Max - full.Min);
        }
        this.UpdateFrequencyRange();
    }

    /// <summary>
    /// Whether the frequency range can move toward lower or higher frequencies
    /// </summary>
    /// <param name="direction">Negative for lower frequencies, positive for higher</param>
    /// <returns><see langword="true"/> when the range is zoomed and not at that end</returns>
    private bool CanPanFrequency(int direction)
    {
        PlotRange full = this.FullLogRange();
        return this._frequencyZoom > 0 && (direction < 0 ? this._frequencyRange.Min > full.Min + 1e-9 : this._frequencyRange.Max < full.Max - 1e-9);
    }

    /// <summary>
    /// Moves the frequency range by half its width
    /// </summary>
    /// <param name="direction">Negative for lower frequencies, positive for higher</param>
    private void PanFrequency(int direction)
    {
        if (!this.CanPanFrequency(direction))
            return;

        PlotRange full = this.FullLogRange();
        double width = this._frequencyRange.Max - this._frequencyRange.Min;
        double center = Math.Max(full.Min + width / 2, Math.Min(full.Max - width / 2, (this._frequencyRange.Min + this._frequencyRange.Max) / 2 + direction * width / 2));
        this._frequencyCenter = (center - full.Min) / (full.Max - full.Min);
        this.UpdateFrequencyRange();
    }

    /// <summary>
    /// Shows the whole range of both axes
    /// </summary>
    private void ResetZoom()
    {
        this._magnitudeZoom = 0;
        this._frequencyZoom = 0;
        this._frequencyCenter = .5;
        this._magnitudeCenter = 0;
        this.UpdateMagnitudeRange();
        this.UpdateFrequencyRange();
    }

    /// <summary>
    /// The position of a frequency on the plot
    /// </summary>
    /// <param name="frequency">The frequency in Hz</param>
    /// <returns>The x coordinate</returns>
    private double X(double frequency)
    {
        double span = this._frequencyRange.Max - this._frequencyRange.Min;
        return this._plotLeft + this.PlotWidth * (Math.Log(frequency) - this._frequencyRange.Min) / (span == 0 ? 1 : span);
    }

    /// <summary>
    /// The frequency at a position of the plot
    /// </summary>
    /// <param name="x">The x coordinate</param>
    /// <returns>The frequency in Hz, within the range shown</returns>
    private double FrequencyAt(double x)
    {
        double ratio = Math.Clamp((x - this._plotLeft) / this.PlotWidth, 0, 1);
        return Math.Exp(this._frequencyRange.Min + ratio * (this._frequencyRange.Max - this._frequencyRange.Min));
    }

    /// <summary>
    /// The position of a magnitude on the plot
    /// </summary>
    /// <param name="value">The magnitude in dB</param>
    /// <returns>The y coordinate</returns>
    private double Y(double value)
    {
        return this.PlotBottom - this.PlotHeight * (value - this._magnitudeRange.Min) / (this._magnitudeRange.Max - this._magnitudeRange.Min);
    }

    /// <summary>
    /// The position of a phase on the plot: 0° stands on 0 dB, and ±180° on the nearer edge of the plot, so every phase
    /// is in it; a 0 dB at an edge or out of the plot leaves 180° a quarter of the plot
    /// </summary>
    /// <param name="degrees">The phase in degrees</param>
    /// <returns>The y coordinate</returns>
    private double PhaseY(double degrees)
    {
        double zero = this.Y(0);
        double halfTurn = Math.Max(Math.Min(zero - PlotTop, this.PlotBottom - zero), this.PlotHeight / 4);
        return zero - halfTurn * degrees / 180;
    }

    /// <summary>
    /// The frequencies of the grid lines, spaced so their labels do not touch; a plot whose decades are too narrow for
    /// 1, 2 and 5 at even distances marks the decades alone
    /// </summary>
    /// <returns>The frequencies in Hz, from the lowest to the highest shown</returns>
    private List<double> FrequencyTicks()
    {
        double minimum = this.ProbeMinimum();
        double maximum = this.ProbeMaximum();
        if (maximum <= minimum || this.PlotWidth < 90)
            return [maximum];

        double decadeWidth = this.PlotWidth / Math.Log10(maximum / minimum);
        double[] multipliers = this._frequencyZoom != 0 ? [1, 1.25, 1.6, 2, 2.5, 3.15, 4, 5, 6.3, 8] : decadeWidth * Math.Log10(2) >= 57 ? [1, 2, 5] : [1];
        List<double> ticks = [minimum];
        for (int decade = (int)Math.Floor(Math.Log10(minimum)); decade <= (int)Math.Floor(Math.Log10(maximum)); decade++)
        {
            foreach (double multiplier in multipliers)
            {
                double value = multiplier * Math.Pow(10, decade);
                if (this.X(value) - this.X(ticks[ticks.Count - 1]) >= 57 && this.X(maximum) - this.X(value) >= 57)
                    ticks.Add(value);
            }
        }
        ticks.Add(maximum);
        return ticks;
    }

    /// <summary>
    /// Moves the reading cursor to the pointer
    /// </summary>
    /// <param name="x">The x of the pointer in the graph</param>
    /// <param name="y">The y of the pointer in the graph</param>
    private void InspectPointer(double x, double y)
    {
        this._pointerInPlot = x >= this._plotLeft && x <= this.PlotRight && y >= PlotTop && y <= this.PlotBottom;
        if (this._dragging is not null)
            return;

        if (this._pointerInPlot)
        {
            this._probeFrequency = this.FrequencyAt(x);
        }
        else
        {
            this.LeaveProbe();
        }
    }

    /// <summary>
    /// Pins the reading cursor where the user clicked, and gives it the focus; the point selected for gestures is left
    /// </summary>
    /// <param name="args">The mouse event</param>
    private async Task ClickProbeAsync(MouseEventArgs args)
    {
        if (args.OffsetX < this._plotLeft || args.OffsetX > this.PlotRight || args.OffsetY < PlotTop || args.OffsetY > this.PlotBottom)
            return;

        this._gesturePointKey = null;
        this.InspectPointer(args.OffsetX, args.OffsetY);
        this._probePinned = this._probeFrequency is not null;
        await this._probeTarget.FocusAsync();
    }

    /// <summary>
    /// Stops following the pointer when it leaves the graph
    /// </summary>
    private void LeavePointer()
    {
        this._pointerInPlot = false;
        this.LeaveProbe();
    }

    /// <summary>
    /// Hides the reading cursor unless it is focused or pinned
    /// </summary>
    private void LeaveProbe()
    {
        if (!this._probeFocused && !this._probePinned)
            this._probeFrequency = null;
    }

    /// <summary>
    /// Starts the reading cursor at the middle of the plot when it gets the focus
    /// </summary>
    private void FocusProbe()
    {
        this._probeFocused = true;
        this._probeFrequency ??= this.FrequencyAt(this._plotLeft + this.PlotWidth / 2);
    }

    /// <summary>
    /// Hides the reading cursor when it loses the focus, unless it is pinned
    /// </summary>
    private void BlurProbe()
    {
        this._probeFocused = false;
        this.LeaveProbe();
    }

    /// <summary>
    /// The first and last analysed frequencies inside the range shown
    /// </summary>
    /// <returns>The bin numbers, or <see langword="null"/> when none is inside</returns>
    private BinRange? FrequencyBinBounds()
    {
        IReadOnlyList<double>? frequencies = this.Response?.FrequencyHz;
        if (frequencies is null || frequencies.Count == 0)
            return null;

        int first = LowerBin(frequencies, Math.Exp(this._frequencyRange.Min) * (1 - 1e-10));
        int last = LowerBin(frequencies, Math.Exp(this._frequencyRange.Max) * (1 + 1e-10)) - 1;
        return first <= last ? new BinRange(first, last) : null;
    }

    /// <summary>
    /// The first bin whose frequency is not below a target
    /// </summary>
    /// <param name="frequencies">The analysed frequencies, ascending</param>
    /// <param name="target">The frequency in Hz</param>
    /// <returns>The bin number; the count when every frequency is below the target</returns>
    private static int LowerBin(IReadOnlyList<double> frequencies, double target)
    {
        int low = 0;
        int high = frequencies.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (frequencies[middle] < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    /// <summary>
    /// The bin closest to a frequency, on the logarithmic axis, within the bounds
    /// </summary>
    /// <param name="frequencies">The analysed frequencies, ascending</param>
    /// <param name="bounds">The first and last bin allowed</param>
    /// <param name="target">The frequency in Hz</param>
    /// <returns>The bin number</returns>
    private static int NearestBin(IReadOnlyList<double> frequencies, BinRange bounds, double target)
    {
        int index = Math.Max(bounds.First, Math.Min(bounds.Last, LowerBin(frequencies, target)));
        return index > bounds.First && Math.Abs(Math.Log(target / frequencies[index - 1])) < Math.Abs(Math.Log(frequencies[index] / target))
            ? index - 1
            : index;
    }

    /// <summary>
    /// The lowest frequency of the axis shown
    /// </summary>
    /// <returns>The frequency in Hz</returns>
    private double ProbeMinimum()
    {
        return this._frequencyZoom == 0 ? this.MinimumFrequency() : Math.Exp(this._frequencyRange.Min);
    }

    /// <summary>
    /// The highest frequency of the axis shown
    /// </summary>
    /// <returns>The frequency in Hz</returns>
    private double ProbeMaximum()
    {
        return this._frequencyZoom == 0 ? this.MaximumFrequency() : Math.Exp(this._frequencyRange.Max);
    }

    /// <summary>
    /// Moves the reading cursor with the keys
    /// </summary>
    /// <param name="args">The key event</param>
    private void KeyProbe(KeyboardEventArgs args)
    {
        if (!s_probeKeys.Contains(args.Key))
            return;

        if (args.Key == "Escape")
        {
            this._probePinned = false;
            this._probeFrequency = null;
            return;
        }

        IReadOnlyList<double>? frequencies = this.Response?.FrequencyHz;
        BinRange? bounds = this.FrequencyBinBounds();
        if (frequencies is null || bounds is null)
            return;

        if (args.Key == "Home" || args.Key == "End")
        {
            this._probeFrequency = frequencies[args.Key == "Home" ? bounds.First : bounds.Last];
            return;
        }

        int direction = args.Key == "ArrowLeft" || args.Key == "ArrowDown" ? -1 : 1;
        int current = NearestBin(frequencies, bounds, this._probeFrequency ?? this.ProbeMinimum());
        double target = this.FrequencyAt(this.X(frequencies[current]) + direction * this.PlotWidth / 30);
        int index = NearestBin(frequencies, bounds, target);
        this._probeFrequency = frequencies[Math.Clamp(index == current ? current + direction : index, bounds.First, bounds.Last)];
    }

    /// <summary>
    /// The values of the visible curves at the reading cursor
    /// </summary>
    /// <returns>The reading, or <see langword="null"/> without a cursor or while a point is dragged</returns>
    private Reading? ProbeReading()
    {
        IReadOnlyList<double>? frequencies = this.Response?.FrequencyHz;
        if (frequencies is null || this._probeFrequency is null || this._dragging is not null)
            return null;
        BinRange? bounds = this.FrequencyBinBounds();
        if (bounds is null)
            return null;

        int sample = NearestBin(frequencies, bounds, this._probeFrequency.Value);
        List<ProbeValue> values = [];
        foreach (GraphSeries curve in this._series)
        {
            if (!this.IsVisible(curve))
                continue;

            double? magnitude = sample < curve.Magnitude.Count ? curve.Magnitude[sample] : null;
            if (magnitude is not null && !double.IsFinite(magnitude.Value))
                magnitude = null;
            double? phase = null;
            double? radians = sample < curve.Phase.Count ? curve.Phase[sample] : null;
            if (magnitude is not null && radians is not null && double.IsFinite(radians.Value))
                phase = radians.Value * 180 / Math.PI;
            values.Add(new ProbeValue(curve, magnitude, phase));
        }
        return new Reading(frequencies[sample], values);
    }

    /// <summary>
    /// The reading as one text for assistive technology
    /// </summary>
    /// <param name="reading">The reading, or <see langword="null"/></param>
    /// <returns>The frequency and the value of each curve, or the hint to start a reading</returns>
    private string ProbeValueText(Reading? reading)
    {
        if (reading is null)
            return this.L["graph.readHint"];

        List<string> parts = [this.Formats.NumberLabel(reading.Frequency, 1) + " Hz"];
        foreach (ProbeValue value in reading.Values)
        {
            string text;
            if (value.Magnitude is null)
            {
                text = this.L["graph.noSignalValue"];
            }
            else
            {
                text = this.Formats.DbLabel(value.Magnitude.Value) + (value.Phase is null ? string.Empty : ", " + this.Formats.NumberLabel(value.Phase.Value, 1) + " " + this.L["graph.degrees"]);
            }
            parts.Add(value.Series.Label() + ": " + text);
        }
        return string.Join("; ", parts);
    }

    /// <summary>
    /// The visible curves as paths, phases first; coincident curves share one path, drawn as nested strokes so each
    /// colour stays visible
    /// </summary>
    /// <returns>The paths, built again only after a change of the curves, the range or the size</returns>
    private List<CurveGroup> CurveGroups()
    {
        if (this._cachedCurveGroups is not null)
            return this._cachedCurveGroups;

        List<CurveGroup> phases = this.GroupsFor(true);
        List<CurveGroup> magnitudes = this.GroupsFor(false);
        foreach (CurveGroup phase in phases)
        {
            CurveGroup? magnitude = magnitudes.Find(group => group.Path == phase.Path);
            if (magnitude is not null)
                phase.InnerWidth = magnitude.InnerWidth + magnitude.Indices.Count * 2.5;
        }
        return this._cachedCurveGroups = [.. phases, .. magnitudes];
    }

    /// <summary>
    /// The paths of the visible curves, one kind of curve at a time
    /// </summary>
    /// <param name="phase"><see langword="true"/> for the phase, <see langword="false"/> for the magnitude</param>
    /// <returns>The paths, curves with the same path in one</returns>
    private List<CurveGroup> GroupsFor(bool phase)
    {
        List<CurveGroup> groups = [];
        IReadOnlyList<double> frequencies = this.Response?.FrequencyHz ?? [];
        StringBuilder builder = new StringBuilder();
        StringBuilder fill = new StringBuilder();
        string zero = this.Y(0).ToString("F2", CultureInfo.InvariantCulture);
        for (int index = 0; index < this._series.Count; index++)
        {
            if (!this.IsVisible(this._series[index]))
                continue;

            // Breaks where there is no signal and where the phase wraps
            GraphSeries curve = this._series[index];
            double? previous = null;
            string? start = null;
            string? end = null;
            builder.Clear();
            fill.Clear();
            for (int bin = 0; bin < frequencies.Count; bin++)
            {
                double frequency = frequencies[bin];
                double? magnitude = bin < curve.Magnitude.Count ? curve.Magnitude[bin] : null;
                double? value = magnitude;
                if (phase)
                    value = bin < curve.Phase.Count ? curve.Phase[bin] : null;
                if (magnitude is null || !double.IsFinite(magnitude.Value) || value is null || !double.IsFinite(value.Value)
                    || !double.IsFinite(frequency) || frequency <= 0)
                {
                    previous = null;
                    continue;
                }

                bool wrapped = phase && previous is not null && Math.Abs(value.Value - previous.Value) > Math.PI;
                string x = this.X(frequency).ToString("F2", CultureInfo.InvariantCulture);
                string point = x + "," + (phase ? this.PhaseY(value.Value * 180 / Math.PI) : this.Y(value.Value)).ToString("F2", CultureInfo.InvariantCulture);
                if (builder.Length > 0)
                    builder.Append(' ');
                builder.Append(previous is null || wrapped ? 'M' : 'L').Append(point);
                // The area under a stretch of magnitude closes on the line of 0 dB
                if (!phase && previous is null)
                {
                    if (start is not null)
                        fill.Append(" L").Append(end).Append(',').Append(zero).Append(" L").Append(start).Append(',').Append(zero).Append(" Z ");
                    start = x;
                }
                if (!phase)
                {
                    fill.Append(previous is null ? 'M' : 'L').Append(point).Append(' ');
                    end = x;
                }
                previous = value;
            }
            if (start is not null)
                fill.Append('L').Append(end).Append(',').Append(zero).Append(" L").Append(start).Append(',').Append(zero).Append(" Z");

            string path = builder.ToString();
            if (path.Length == 0)
                continue;

            CurveGroup? coincident = groups.Find(group => group.Path == path);
            if (coincident is not null)
            {
                coincident.Indices.Add(index);
            }
            else
            {
                groups.Add(new CurveGroup((phase ? "phase-" : "magnitude-") + index, phase, path, fill.ToString(), [index], phase ? 1.5 : 2));
            }
        }
        return groups;
    }

    /// <summary>
    /// The smallest step of a magnitude scale, from 1, 2, 2.5 and 5 times a power of ten, that is not below the ideal one
    /// </summary>
    /// <param name="idealStep">The step the scale would have with any value allowed</param>
    /// <returns>The step</returns>
    private static double NiceMagnitudeStep(double idealStep)
    {
        double decade = Math.Pow(10, Math.Floor(Math.Log10(idealStep)));
        foreach (double candidate in s_niceMagnitudeSteps)
        {
            if (candidate * decade >= idealStep)
                return candidate * decade;
        }
        return 10 * decade;
    }

    /// <summary>
    /// The band selected by the parent or on the graph, the first one when none is selected
    /// </summary>
    /// <returns>The band, or <see langword="null"/> without bands</returns>
    private EqElement? SelectedBand()
    {
        string? selectedId = this.ActiveBandId ?? this._selectedBandId;
        foreach (EqElement band in this.Bands)
        {
            if (band.Id == selectedId)
                return band;
        }
        return this.Bands.Count > 0 ? this.Bands[0] : null;
    }

    /// <summary>
    /// The points the user can move: the bands, then the knots
    /// </summary>
    /// <returns>The points</returns>
    private List<GraphPoint> Points()
    {
        List<GraphPoint> points = new List<GraphPoint>(this.Bands.Count + this.Knots.Count);
        foreach (EqElement band in this.Bands)
            points.Add(new GraphPoint("band-" + band.Id, band, -1, band.FrequencyHz, band.GainDb));
        for (int index = 0; index < this.Knots.Count; index++)
            points.Add(new GraphPoint("knot-" + index, null, index, this.Knots[index].FrequencyHz, this.Knots[index].GainDb));
        return points;
    }

    /// <summary>
    /// Selects the band of a point
    /// </summary>
    /// <param name="point">The point</param>
    private async Task SelectPointAsync(GraphPoint point)
    {
        if (point.Band is not null && (this.ActiveBandId ?? this._selectedBandId) != point.Band.Id)
        {
            this._selectedBandId = point.Band.Id;
            await this.BandSelected.InvokeAsync(point.Band.Id);
        }
    }

    /// <summary>
    /// Selects a point tapped or clicked, for the gestures and as the band of the parent
    /// </summary>
    /// <param name="point">The point</param>
    private async Task TapPointAsync(GraphPoint point)
    {
        this._gesturePointKey = point.Key;
        await this.SelectPointAsync(point);
    }

    /// <summary>
    /// The band selected for gestures
    /// </summary>
    /// <returns>The band, or <see langword="null"/> when no point or a knot is selected for gestures</returns>
    private EqElement? GestureBand()
    {
        foreach (EqElement band in this.Bands)
        {
            if ("band-" + band.Id == this._gesturePointKey)
                return band;
        }
        return null;
    }

    /// <summary>
    /// Raises the new Q of a band, rounded as the editor shows it
    /// </summary>
    /// <param name="id">The id of the band</param>
    /// <param name="q">The new Q</param>
    private async Task ChangeQAsync(string id, double q)
    {
        EqElement? band = this.Bands.FirstOrDefault(item => item.Id == id);
        double rounded = Math.Floor(q * 100 + .5) / 100;
        if (band is null || rounded == band.Q)
            return;

        await this.BandQChange.InvokeAsync(new ResponseGraphBandQChange(id, rounded));
    }

    /// <summary>
    /// A zoom level from a pinch or the wheel, within the steps allowed: close to no zoom it shows the whole axis
    /// </summary>
    /// <param name="zoom">The zoom in steps</param>
    /// <returns>The zoom to keep</returns>
    private static double SnapZoom(double zoom)
    {
        if (zoom < ZoomSnap)
            return 0;
        return zoom > MaxZoom - 1e-6 ? MaxZoom : zoom;
    }

    /// <summary>
    /// Scales and moves the view from a range shown before: the value that was under the focus goes where the focus
    /// moved, and each axis stays within its whole range and its zoom steps
    /// </summary>
    /// <param name="frequency">The frequency range the change starts from, as natural logarithms of Hz</param>
    /// <param name="magnitude">The magnitude range the change starts from, in dB</param>
    /// <param name="scaleX">How much the frequency range narrows; 1 leaves its width</param>
    /// <param name="scaleY">How much the magnitude range narrows; 1 leaves its height</param>
    /// <param name="focusX">The x of the focus in the graph when the change started</param>
    /// <param name="focusY">The y of the focus in the graph when the change started</param>
    /// <param name="panX">How far the focus moved right since then, in pixels</param>
    /// <param name="panY">How far the focus moved down since then, in pixels</param>
    private void ZoomView(PlotRange frequency, PlotRange magnitude, double scaleX, double scaleY, double focusX, double focusY, double panX, double panY)
    {
        PlotRange full = this.FullLogRange();
        double fullWidth = full.Max - full.Min;
        if (fullWidth > 0 && scaleX > 0)
        {
            double width = Math.Clamp((frequency.Max - frequency.Min) / scaleX, fullWidth * Math.Pow(ZoomRatio, -MaxZoom), fullWidth);
            double anchor = frequency.Min + (focusX - this._plotLeft) / this.PlotWidth * (frequency.Max - frequency.Min);
            double min = Math.Clamp(anchor - (focusX + panX - this._plotLeft) / this.PlotWidth * width, full.Min, full.Max - width);
            this._frequencyZoom = SnapZoom(Math.Log(fullWidth / width) / Math.Log(ZoomRatio));
            this._frequencyCenter = this._frequencyZoom == 0 ? .5 : (min + width / 2 - full.Min) / fullWidth;
            this.UpdateFrequencyRange();
        }

        PlotRange whole = new PlotRange(this._baseMagnitudeTicks[0], this._baseMagnitudeTicks[this._baseMagnitudeTicks.Length - 1]);
        double fullHeight = whole.Max - whole.Min;
        if (fullHeight > 0 && scaleY > 0)
        {
            double height = Math.Clamp((magnitude.Max - magnitude.Min) / scaleY, fullHeight * Math.Pow(ZoomRatio, -MaxZoom), fullHeight);
            double anchor = magnitude.Max - (focusY - PlotTop) / this.PlotHeight * (magnitude.Max - magnitude.Min);
            double min = Math.Clamp(anchor + (focusY + panY - PlotTop) / this.PlotHeight * height - height, whole.Min, whole.Max - height);
            this._magnitudeZoom = SnapZoom(Math.Log(fullHeight / height) / Math.Log(ZoomRatio));
            this._magnitudeCenter = this._magnitudeZoom == 0 ? 0 : min + height / 2;
            this.UpdateMagnitudeRange();
        }
    }

    /// <summary>
    /// Raises the change of a point
    /// </summary>
    /// <param name="point">The point</param>
    /// <param name="frequencyHz">The new frequency</param>
    /// <param name="gainDb">The new gain</param>
    private async Task MovePointAsync(GraphPoint point, double frequencyHz, double gainDb)
    {
        if (point.Band is not null)
        {
            await this.BandChange.InvokeAsync(new ResponseGraphBandChange(point.Band.Id, frequencyHz, gainDb));
            return;
        }
        this._movedKnot = new KnotMove(point.Key, new FirfitKnot(frequencyHz, gainDb), this.Knots);
        await this.KnotChange.InvokeAsync(new ResponseGraphKnotChange(point.Knot, frequencyHz, gainDb));
    }

    /// <summary>
    /// Moves a point with the arrow keys
    /// </summary>
    /// <param name="args">The key event</param>
    /// <param name="point">The point</param>
    private async Task KeyPointAsync(KeyboardEventArgs args, GraphPoint point)
    {
        double? gain = point.GainDb;
        if (!(gain is null ? s_frequencyPointKeys : s_gainPointKeys).Contains(args.Key))
            return;

        double frequency = point.FrequencyHz;
        if (args.Key == "ArrowLeft")
        {
            frequency = Math.Floor(point.FrequencyHz / 1.02 + .5);
        }
        else if (args.Key == "ArrowRight")
        {
            frequency = Math.Floor(point.FrequencyHz * 1.02 + .5);
        }

        double step = 0;
        if (args.Key == "ArrowUp")
        {
            step = 0.1;
        }
        else if (args.Key == "ArrowDown")
        {
            step = -0.1;
        }
        double nextGain = (gain ?? 0) + step;
        await this.MovePointAsync(
            point,
            Math.Max(this.ProbeMinimum(), Math.Min(this.ProbeMaximum(), frequency)),
            this._magnitudeZoom == 0 || gain is null ? nextGain : Math.Max(this._magnitudeRange.Min, Math.Min(this._magnitudeRange.Max, nextGain)));
    }

    /// <summary>
    /// A number as an SVG attribute
    /// </summary>
    /// <param name="value">The number</param>
    /// <returns>The number with at most three decimals, in the invariant culture</returns>
    private static string Svg(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The response drawn; without it only the heading is shown
    /// </summary>
    [Parameter]
    public ResponseGraphData? Response { get; set; }

    /// <summary>
    /// The first curve has a veil down to 0 dB, as the response of a filter
    /// </summary>
    [Parameter]
    public bool Veiled { get; set; }

    /// <summary>
    /// EQ bands drawn as points; dragging one or moving it with the arrow keys raises <see cref="BandChange"/>
    /// </summary>
    [Parameter]
    public IReadOnlyList<EqElement> Bands { get; set; } = [];

    /// <summary>
    /// The knots of a fitted curve drawn as points; dragging one or moving it with the arrow keys raises <see cref="KnotChange"/>
    /// </summary>
    [Parameter]
    public IReadOnlyList<FirfitKnot> Knots { get; set; } = [];

    /// <summary>
    /// Dims the curves while a newer response is being computed
    /// </summary>
    [Parameter]
    public bool Pending { get; set; }

    /// <summary>
    /// Draws each transfer on its own, with a choice of the ones shown, for paths that are not the channels of a chain,
    /// as the channels of an impulse file; otherwise the graph shows the outputs of the chain, or the outputs together
    /// </summary>
    [Parameter]
    public bool ByPath { get; set; }

    /// <summary>
    /// On a phone the graph draws the magnitudes alone, without phase and legend, so the plot takes the whole width
    /// </summary>
    [Parameter]
    public bool MagnitudeOnPhone { get; set; }

    /// <summary>
    /// The band selected by the parent; without it the graph keeps its own selection
    /// </summary>
    [Parameter]
    public string? ActiveBandId { get; set; }

    /// <summary>
    /// Raised with the id of the band the user selects on the graph
    /// </summary>
    [Parameter]
    public EventCallback<string> BandSelected { get; set; }

    /// <summary>
    /// Raised with the new frequency and gain of a band dragged or moved with the arrow keys
    /// </summary>
    [Parameter]
    public EventCallback<ResponseGraphBandChange> BandChange { get; set; }

    /// <summary>
    /// Raised with the new Q of a band pinched or turned with the wheel; the parent keeps it within the accepted range
    /// </summary>
    [Parameter]
    public EventCallback<ResponseGraphBandQChange> BandQChange { get; set; }

    /// <summary>
    /// Raised with the new frequency and gain of a knot dragged or moved with the arrow keys
    /// </summary>
    [Parameter]
    public EventCallback<ResponseGraphKnotChange> KnotChange { get; set; }

    /// <summary>
    /// The heading of the graph and its fields, at the start of the toolbar
    /// </summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    /// <summary>
    /// Attributes of the root element, as <c>class</c>
    /// </summary>
    [Parameter(CaptureUnmatchedValues = true)]
    public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    /// <summary>
    /// The JavaScript runtime
    /// </summary>
    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    /// <summary>
    /// The right of the plot, in pixels
    /// </summary>
    private double PlotRight => Math.Max(this._plotLeft + 1, this._graphWidth - this.RightRoom);

    /// <summary>
    /// The graph draws the magnitudes alone
    /// </summary>
    private bool MagnitudeOnly => this.MagnitudeOnPhone && this._onPhone;

    /// <summary>
    /// The room right of the plot, in pixels
    /// </summary>
    private double RightRoom => this.MagnitudeOnly ? EdgeRoom : PhaseRoom;

    /// <summary>
    /// The width of the plot, in pixels
    /// </summary>
    private double PlotWidth => this.PlotRight - this._plotLeft;

    /// <summary>
    /// The bottom of the plot, in pixels
    /// </summary>
    private double PlotBottom => Math.Max(PlotTop + 1, this._graphHeight - AxisRoom);

    /// <summary>
    /// The height of the plot, in pixels
    /// </summary>
    private double PlotHeight => this.PlotBottom - PlotTop;

    /// <summary>
    /// The graph has points the user can move
    /// </summary>
    private bool HasPoints => this.Bands.Count > 0 || this.Knots.Count > 0;

    /// <summary>
    /// The margins of the plot within the graph, for the toolbar and the legend laid over it
    /// </summary>
    private string PlotFrameStyle => FormattableString.Invariant($"--plot-left: {this._plotLeft}px; --plot-right: {this.RightRoom}px; --plot-top: {PlotTop}px; --axis-room: {AxisRoom}px");

    /// <summary>
    /// The class of the root element: the graph's own, then the one the parent gave
    /// </summary>
    private string RootClass => (this.ByPath ? "response-graph by-path" : "response-graph") + (this.AdditionalAttributes?.TryGetValue("class", out object? extra) == true ? " " + extra : string.Empty);

    /// <summary>
    /// The attributes of the root element but its class
    /// </summary>
    private IEnumerable<KeyValuePair<string, object>>? OtherAttributes => this.AdditionalAttributes?.Where(attribute => attribute.Key != "class");

    /// <summary>
    /// The script of the graph, imported on first use
    /// </summary>
    private Task<IJSObjectReference> Module => this._module ??= this.JS.InvokeAsync<IJSObjectReference>("import", "./_content/LuxDsp.Ui/Components/ResponseGraph.razor.js").AsTask();

    #endregion

    #region Nested classes

    /// <summary>
    /// The response at each output of the chain, or the outputs together
    /// </summary>
    private enum ResponseView
    {
        /// <summary>
        /// One curve per output
        /// </summary>
        Outputs,

        /// <summary>
        /// The mean of the outputs
        /// </summary>
        Overall,
    }

    /// <summary>
    /// A range of an axis
    /// </summary>
    /// <param name="Min">The lowest value</param>
    /// <param name="Max">The highest value</param>
    private readonly record struct PlotRange(double Min, double Max);

    /// <summary>
    /// The first and last analysed frequencies inside the range shown
    /// </summary>
    /// <param name="First">The first bin</param>
    /// <param name="Last">The last bin</param>
    private sealed record BinRange(int First, int Last);

    /// <summary>
    /// The complex sum of transfers
    /// </summary>
    /// <param name="Magnitude">The magnitude in dB at each frequency, null where there is no signal</param>
    /// <param name="Phase">The phase in radians at each frequency, null where there is no signal</param>
    private sealed record SummedCurve(double?[] Magnitude, double?[] Phase);

    /// <summary>
    /// A band and its Q when a gesture on it started
    /// </summary>
    /// <param name="Id">The id of the band</param>
    /// <param name="Q">The Q at the start</param>
    private sealed record BandQ(string Id, double Q);

    /// <summary>
    /// A curve: magnitude in dB and phase in radians per analysed frequency, null where there is no signal
    /// </summary>
    private sealed class GraphSeries
    {
        #region Constructor

        /// <summary>
        /// Builds a curve and finds out whether it has any signal
        /// </summary>
        /// <param name="key">What identifies the curve</param>
        /// <param name="label">The name of the curve, in the language in use</param>
        /// <param name="position">The place of the curve among the curves: the first one is in the accent and solid, the
        /// others in the neutral tones with their dashes</param>
        /// <param name="magnitude">The magnitude at each frequency</param>
        /// <param name="phase">The phase at each frequency</param>
        /// <param name="frequencies">The analysed frequencies</param>
        public GraphSeries(string key, Func<string> label, int position, IReadOnlyList<double?> magnitude, IReadOnlyList<double?> phase, IReadOnlyList<double> frequencies)
        {
            this.Key = key;
            this.Label = label;
            this.First = position == 0;
            this.Color = this.First ? "var(--lux-accent)" : s_colors[(position - 1) % s_colors.Length];
            this.Dash = this.First ? null : s_dashes[(position - 1) % s_dashes.Length];
            this.Magnitude = magnitude;
            this.Phase = phase;
            for (int index = 0; index < magnitude.Count && index < frequencies.Count && !this.HasSignal; index++)
                this.HasSignal = magnitude[index] is double db && double.IsFinite(db) && frequencies[index] > 0;
        }

        #endregion

        #region Properties

        /// <summary>
        /// What identifies the curve
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// The name of the curve, in the language in use
        /// </summary>
        public Func<string> Label { get; }

        /// <summary>
        /// The curve is the first one, in the accent and with its glow
        /// </summary>
        public bool First { get; }

        /// <summary>
        /// The colour of the curve
        /// </summary>
        public string Color { get; }

        /// <summary>
        /// The dashes of the magnitude of the curve; <see langword="null"/> for a solid one
        /// </summary>
        public string? Dash { get; }

        /// <summary>
        /// The magnitude at each frequency
        /// </summary>
        public IReadOnlyList<double?> Magnitude { get; }

        /// <summary>
        /// The phase at each frequency
        /// </summary>
        public IReadOnlyList<double?> Phase { get; }

        /// <summary>
        /// The curve has a finite magnitude at a frequency above 0 Hz
        /// </summary>
        public bool HasSignal { get; }

        #endregion
    }

    /// <summary>
    /// The value of a curve at the reading cursor
    /// </summary>
    /// <param name="Series">The curve</param>
    /// <param name="Magnitude">The magnitude in dB</param>
    /// <param name="Phase">The phase in degrees</param>
    private sealed record ProbeValue(GraphSeries Series, double? Magnitude, double? Phase);

    /// <summary>
    /// What the reading cursor shows
    /// </summary>
    /// <param name="Frequency">The frequency of the nearest analysed bin</param>
    /// <param name="Values">The values of the visible curves</param>
    private sealed record Reading(double Frequency, IReadOnlyList<ProbeValue> Values);

    /// <summary>
    /// The curves drawn with one path
    /// </summary>
    private sealed class CurveGroup
    {
        #region Constructor

        /// <summary>
        /// Builds a group of curves
        /// </summary>
        /// <param name="key">What identifies the group</param>
        /// <param name="phase">The path is a phase</param>
        /// <param name="path">The path as an SVG attribute</param>
        /// <param name="fill">The area between a magnitude and the line of 0 dB, as an SVG attribute; empty for a phase</param>
        /// <param name="indices">The curves that share the path</param>
        /// <param name="innerWidth">The stroke width of the innermost curve</param>
        public CurveGroup(string key, bool phase, string path, string fill, List<int> indices, double innerWidth)
        {
            this.Key = key;
            this.Phase = phase;
            this.Path = path;
            this.Fill = fill;
            this.Indices = indices;
            this.InnerWidth = innerWidth;
        }

        #endregion

        #region Properties

        /// <summary>
        /// What identifies the group
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// The path is a phase
        /// </summary>
        public bool Phase { get; }

        /// <summary>
        /// The path as an SVG attribute
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// The area between a magnitude and the line of 0 dB, as an SVG attribute; empty for a phase
        /// </summary>
        public string Fill { get; }

        /// <summary>
        /// The curves that share the path
        /// </summary>
        public List<int> Indices { get; }

        /// <summary>
        /// The stroke width of the innermost curve
        /// </summary>
        public double InnerWidth { get; set; }

        #endregion
    }

    /// <summary>
    /// A point the user moves on the graph: an EQ band, or the knot at a position of <see cref="Knots"/>
    /// </summary>
    /// <param name="Key">What identifies the point</param>
    /// <param name="Band">The band, or <see langword="null"/> for a knot</param>
    /// <param name="Knot">The position of the knot; -1 for a band</param>
    /// <param name="FrequencyHz">The frequency</param>
    /// <param name="GainDb">The gain; <see langword="null"/> for a band shape without one</param>
    private sealed record GraphPoint(string Key, EqElement? Band, int Knot, double FrequencyHz, double? GainDb);

    /// <summary>
    /// A knot value raised for the knot drawn with <paramref name="Key"/>, while the knots were <paramref name="Before"/>
    /// </summary>
    /// <param name="Key">The key of the knot</param>
    /// <param name="Value">The value raised</param>
    /// <param name="Before">The knots when the value was raised</param>
    private sealed record KnotMove(string Key, FirfitKnot Value, IReadOnlyList<FirfitKnot> Before);

    /// <summary>
    /// A pinch and what it started from
    /// </summary>
    /// <param name="BandId">The band whose Q it changes; <see langword="null"/> when it zooms the view</param>
    /// <param name="Q">The Q of the band at the start</param>
    /// <param name="Frequency">The frequency range shown at the start</param>
    /// <param name="Magnitude">The magnitude range shown at the start</param>
    private sealed record PinchGesture(string? BandId, double Q, PlotRange Frequency, PlotRange Magnitude);

    /// <summary>
    /// A point being dragged
    /// </summary>
    private sealed class PointDrag
    {
        #region Constructor

        /// <summary>
        /// Starts a drag
        /// </summary>
        /// <param name="pointKey">The key of the point</param>
        /// <param name="clientX">The x of the pointer when the drag started</param>
        /// <param name="clientY">The y of the pointer when the drag started</param>
        /// <param name="pointX">The x of the point when the drag started</param>
        /// <param name="pointY">The y of the point when the drag started</param>
        public PointDrag(string pointKey, double clientX, double clientY, double pointX, double pointY)
        {
            this.HitKey = pointKey;
            this.PointKey = pointKey;
            this.ClientX = clientX;
            this.ClientY = clientY;
            this.PointX = pointX;
            this.PointY = pointY;
        }

        #endregion

        #region Properties

        /// <summary>
        /// The key of the hit area that captured the pointer
        /// </summary>
        public string HitKey { get; }

        /// <summary>
        /// The key of the point dragged, which changes when the parent moves a knot to a new position
        /// </summary>
        public string PointKey { get; set; }

        /// <summary>
        /// The x of the pointer when the drag started
        /// </summary>
        public double ClientX { get; }

        /// <summary>
        /// The y of the pointer when the drag started
        /// </summary>
        public double ClientY { get; }

        /// <summary>
        /// The x of the point when the drag started
        /// </summary>
        public double PointX { get; }

        /// <summary>
        /// The y of the point when the drag started
        /// </summary>
        public double PointY { get; }

        /// <summary>
        /// The pointer moved far enough to count as a drag
        /// </summary>
        public bool Moved { get; set; }

        #endregion
    }

    #endregion
}
