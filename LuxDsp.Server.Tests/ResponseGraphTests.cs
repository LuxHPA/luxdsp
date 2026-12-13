using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using LuxDsp.Ui.Components;
using LuxDsp.Ui.Services;
using LuxHPA.Api;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The drawing of the response graph: its curves, scales, reading and points, and the gestures the script reports
/// </summary>
public sealed class ResponseGraphTests
{
    #region Static fields

    /// <summary>
    /// The elements of the drawing the tests compare, and the texts of the legend, the reading and the paths
    /// </summary>
    private static readonly Regex s_drawn = new Regex(
        @"<text [^>]*>[^<]*</text>|<path [^>]*class=""graph-(curve|probe-line)[^>]*>|<rect [^>]*>|<circle [^>]*>|<g [^>]*(class|visibility)=[^>]*>|<svg aria-busy[^>]*>"
        + @"|<div class=""(graph-key|graph-reading|graph-path-list)""[^>]*>.*?</div>(?=\s*<(div|/div|/fieldset)[ >])",
        RegexOptions.Singleline);

    #endregion

    #region Public methods

    /// <summary>
    /// The outputs of a stereo chain: one curve per output, a scale that fits them, the reading at the pointer, then the
    /// view zoomed with the wheel and the graph resized
    /// </summary>
    [Fact]
    public async Task DrawsTheOutputsAndFollowsTheReadingAndTheZoom()
    {
        double[] frequencies = [0, 20, 100, 1000, 5000, 20000];
        ResponseGraphData response = new ResponseGraphData(
            frequencies,
            [
                new ResponseGraphTransfer(1, 1, [0, 0, -1, -3, -30, null], [0, 0.5, 1.5, 3, -3, 0]),
                new ResponseGraphTransfer(2, 1, [null, -6, -6, -12, -40, -60], [0, 0, 0.2, 0.4, 0.6, 0.8]),
                new ResponseGraphTransfer(1, 2, [0, 3, 2, 1, 0, -1], [0, -0.1, -0.2, -0.3, -0.4, -0.5]),
                new ResponseGraphTransfer(2, 2, [0, 3, 2, 1, 0, -1], [0, -0.1, -0.2, -0.3, -0.4, -0.5]),
            ]);
        Dictionary<string, object?> parameters = new Dictionary<string, object?> { ["Response"] = response };

        List<string> drawings = await DrawAsync(
            parameters,
            graph =>
            {
                graph.Probe(400, 150);
                return Task.CompletedTask;
            },
            graph =>
            {
                graph.WheelZoom(false, 2, 300, 150);
                graph.WheelZoom(true, 1, 400, 150);
                return Task.CompletedTask;
            },
            graph =>
            {
                graph.Resize(600, 260);
                graph.ResetView();
                return Task.CompletedTask;
            });

        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">20</text>
<text x=""137.914"" y=""282"" text-anchor=""middle"">50</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">100</text>
<text x=""280"" y=""282"" text-anchor=""middle"">200</text>
<text x=""373.914"" y=""282"" text-anchor=""middle"">500</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""516"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""609.914"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-80</text>
<text x=""36"" y=""222.4"" text-anchor=""end"">-60</text>
<text x=""36"" y=""180.8"" text-anchor=""end"">-40</text>
<text x=""36"" y=""139.2"" text-anchor=""end"">-20</text>
<text x=""36"" y=""97.6"" text-anchor=""end"">0</text>
<text x=""36"" y=""56"" text-anchor=""end"">20</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""20"" aria-valuetext=""Use the arrows to read the values"">
<path class=""graph-curve graph-phase"" d=""M44.00,144.92 L208.96,120.92 L444.96,65.20 L609.91,53.70 L752.00,129.52"" stroke=""var(--colorBrandForeground1)"" stroke-width=""1.5"">
<path class=""graph-curve graph-phase"" d=""M44.00,159.31 L208.96,162.62 L444.96,165.93 L609.91,169.24 L752.00,172.55"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,86.77 L208.96,91.34 L444.96,105.79 L609.91,161.69 L752.00,218.40"" stroke=""var(--colorBrandForeground1)"" stroke-width=""2"">
<path class=""graph-curve"" d=""M44.00,74.84 L208.96,76.92 L444.96,79.00 L609.91,81.08 L752.00,83.16"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""></div>
",
            drawings[0]);
        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph graph-probing"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">20</text>
<text x=""137.914"" y=""282"" text-anchor=""middle"">50</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">100</text>
<text x=""280"" y=""282"" text-anchor=""middle"">200</text>
<text x=""373.914"" y=""282"" text-anchor=""middle"">500</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""516"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""609.914"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-80</text>
<text x=""36"" y=""222.4"" text-anchor=""end"">-60</text>
<text x=""36"" y=""180.8"" text-anchor=""end"">-40</text>
<text x=""36"" y=""139.2"" text-anchor=""end"">-20</text>
<text x=""36"" y=""97.6"" text-anchor=""end"">0</text>
<text x=""36"" y=""56"" text-anchor=""end"">20</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""1000"" aria-valuetext=""1,000 Hz; Left: &#x2212;5.9 dB, 157.2 degrees; Right: 7 dB, -17.2 degrees"">
<path class=""graph-curve graph-phase"" d=""M44.00,144.92 L208.96,120.92 L444.96,65.20 L609.91,53.70 L752.00,129.52"" stroke=""var(--colorBrandForeground1)"" stroke-width=""1.5"">
<path class=""graph-curve graph-phase"" d=""M44.00,159.31 L208.96,162.62 L444.96,165.93 L609.91,169.24 L752.00,172.55"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,86.77 L208.96,91.34 L444.96,105.79 L609.91,161.69 L752.00,218.40"" stroke=""var(--colorBrandForeground1)"" stroke-width=""2"">
<path class=""graph-curve"" d=""M44.00,74.84 L208.96,76.92 L444.96,79.00 L609.91,81.08 L752.00,83.16"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<g class=""graph-probe"" clip-path=""url(#plot)"" aria-hidden=""true"">
<path class=""graph-probe-line"" d=""M444.957 52 V260"">
<circle cx=""444.957"" cy=""105.785"" r=""3"" fill=""var(--colorBrandForeground1)"">
<circle class=""graph-probe-phase"" cx=""444.957"" cy=""65.195"" r=""3"" stroke=""var(--colorBrandForeground1)"">
<circle cx=""444.957"" cy=""78.997"" r=""3"" fill=""var(--colorPaletteBerryForeground3)"">
<circle class=""graph-probe-phase"" cx=""444.957"" cy=""165.931"" r=""3"" stroke=""var(--colorPaletteBerryForeground3)"">
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""><strong>1,000 Hz</strong><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left: <b>-5.9 dB</b> &#xB7; <b>157.2&#xB0;</b></span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right: <b>7.0 dB</b> &#xB7; <b>-17.2&#xB0;</b></span></div>
",
            drawings[1]);
        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph graph-probing"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">80.1</text>
<text x=""146.612"" y=""282"" text-anchor=""middle"">125</text>
<text x=""255"" y=""282"" text-anchor=""middle"">200</text>
<text x=""359.756"" y=""282"" text-anchor=""middle"">315</text>
<text x=""466.306"" y=""282"" text-anchor=""middle"">500</text>
<text x=""574.694"" y=""282"" text-anchor=""middle"">800</text>
<text x=""677.612"" y=""282"" text-anchor=""middle"">1.3k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">1.7k</text>
<text x=""36"" y=""256.6"" text-anchor=""end"">-60</text>
<text x=""36"" y=""194.2"" text-anchor=""end"">-40</text>
<text x=""36"" y=""131.8"" text-anchor=""end"">-20</text>
<text x=""36"" y=""69.4"" text-anchor=""end"">0</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""80.106"" aria-valuemax=""1725.837"" aria-valuenow=""1000"" aria-valuetext=""1,000 Hz; Left: &#x2212;5.9 dB, 157.2 degrees; Right: 7 dB, -17.2 degrees"">
<path class=""graph-curve graph-phase"" d=""M-276.00,144.92 L95.15,120.92 L626.15,65.20 L997.31,53.70 L1317.00,129.52"" stroke=""var(--colorBrandForeground1)"" stroke-width=""1.5"">
<path class=""graph-curve graph-phase"" d=""M-276.00,159.31 L95.15,162.62 L626.15,165.93 L997.31,169.24 L1317.00,172.55"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M-276.00,55.15 L95.15,62.01 L626.15,83.68 L997.31,167.53 L1317.00,252.60"" stroke=""var(--colorBrandForeground1)"" stroke-width=""2"">
<path class=""graph-curve"" d=""M-276.00,37.26 L95.15,40.38 L626.15,43.50 L997.31,46.62 L1317.00,49.74"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<g class=""graph-probe"" clip-path=""url(#plot)"" aria-hidden=""true"">
<path class=""graph-probe-line"" d=""M626.153 52 V260"">
<circle cx=""626.153"" cy=""83.678"" r=""3"" fill=""var(--colorBrandForeground1)"">
<circle class=""graph-probe-phase"" cx=""626.153"" cy=""65.195"" r=""3"" stroke=""var(--colorBrandForeground1)"">
<circle cx=""626.153"" cy=""43.496"" r=""3"" fill=""var(--colorPaletteBerryForeground3)"">
<circle class=""graph-probe-phase"" cx=""626.153"" cy=""165.931"" r=""3"" stroke=""var(--colorPaletteBerryForeground3)"">
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""><strong>1,000 Hz</strong><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left: <b>-5.9 dB</b> &#xB7; <b>157.2&#xB0;</b></span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right: <b>7.0 dB</b> &#xB7; <b>-17.2&#xB0;</b></span></div>
",
            drawings[2]);
        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph graph-probing"" viewBox=""0 0 600 260"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""508"" height=""168"">
<text x=""44"" y=""242"" text-anchor=""middle"">20</text>
<text x=""111.385"" y=""242"" text-anchor=""middle"">50</text>
<text x=""213.333"" y=""242"" text-anchor=""middle"">200</text>
<text x=""280.718"" y=""242"" text-anchor=""middle"">500</text>
<text x=""382.667"" y=""242"" text-anchor=""middle"">2k</text>
<text x=""450.051"" y=""242"" text-anchor=""middle"">5k</text>
<text x=""552"" y=""242"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""224"" text-anchor=""end"">-80</text>
<text x=""36"" y=""190.4"" text-anchor=""end"">-60</text>
<text x=""36"" y=""156.8"" text-anchor=""end"">-40</text>
<text x=""36"" y=""123.2"" text-anchor=""end"">-20</text>
<text x=""36"" y=""89.6"" text-anchor=""end"">0</text>
<text x=""36"" y=""56"" text-anchor=""end"">20</text>
<text x=""560"" y=""224"">-180°</text>
<text x=""560"" y=""182"">-90°</text>
<text x=""560"" y=""140"">0°</text>
<text x=""560"" y=""98"">90°</text>
<text x=""560"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""508"" height=""168"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""1000"" aria-valuetext=""1,000 Hz; Left: &#x2212;5.9 dB, 157.2 degrees; Right: 7 dB, -17.2 degrees"">
<path class=""graph-curve graph-phase"" d=""M44.00,127.05 L162.36,107.66 L331.69,62.66 L450.05,53.37 L552.00,114.61"" stroke=""var(--colorBrandForeground1)"" stroke-width=""1.5"">
<path class=""graph-curve graph-phase"" d=""M44.00,138.67 L162.36,141.35 L331.69,144.02 L450.05,146.70 L552.00,149.37"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,80.08 L162.36,83.77 L331.69,95.44 L450.05,140.59 L552.00,186.40"" stroke=""var(--colorBrandForeground1)"" stroke-width=""2"">
<path class=""graph-curve"" d=""M44.00,70.45 L162.36,72.13 L331.69,73.81 L450.05,75.49 L552.00,77.17"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<g class=""graph-probe"" clip-path=""url(#plot)"" aria-hidden=""true"">
<path class=""graph-probe-line"" d=""M331.692 52 V220"">
<circle cx=""331.692"" cy=""95.442"" r=""3"" fill=""var(--colorBrandForeground1)"">
<circle class=""graph-probe-phase"" cx=""331.692"" cy=""62.658"" r=""3"" stroke=""var(--colorBrandForeground1)"">
<circle cx=""331.692"" cy=""73.805"" r=""3"" fill=""var(--colorPaletteBerryForeground3)"">
<circle class=""graph-probe-phase"" cx=""331.692"" cy=""144.021"" r=""3"" stroke=""var(--colorPaletteBerryForeground3)"">
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""><strong>1,000 Hz</strong><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left: <b>-5.9 dB</b> &#xB7; <b>157.2&#xB0;</b></span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right: <b>7.0 dB</b> &#xB7; <b>-17.2&#xB0;</b></span></div>
",
            drawings[3]);
    }

    /// <summary>
    /// The paths of an impulse file, each with its name and its choice, a path without signal disabled
    /// </summary>
    [Fact]
    public async Task DrawsEachPath()
    {
        ResponseGraphData response = new ResponseGraphData(
            [10, 100, 1000, 10000],
            [
                new ResponseGraphTransfer(1, 1, [-2, -1, 0, 1], [0.1, 0.2, 0.3, 0.4], "Left ear"),
                new ResponseGraphTransfer(1, 2, [null, null, null, null], [0, 0, 0, 0], "Right ear"),
                new ResponseGraphTransfer(2, 2, [1, 2, 3, 4], [0, 0, 0, 0]),
            ]);
        Dictionary<string, object?> parameters = new Dictionary<string, object?> { ["Response"] = response, ["ByPath"] = true, ["class"] = "impulse-graph" };

        List<string> drawings = await DrawAsync(parameters);

        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">10</text>
<text x=""115.043"" y=""282"" text-anchor=""middle"">20</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">50</text>
<text x=""280"" y=""282"" text-anchor=""middle"">100</text>
<text x=""351.043"" y=""282"" text-anchor=""middle"">200</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">500</text>
<text x=""516"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""587.043"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-15</text>
<text x=""36"" y=""229.333"" text-anchor=""end"">-10</text>
<text x=""36"" y=""194.667"" text-anchor=""end"">-5</text>
<text x=""36"" y=""160"" text-anchor=""end"">0</text>
<text x=""36"" y=""125.333"" text-anchor=""end"">5</text>
<text x=""36"" y=""90.667"" text-anchor=""end"">10</text>
<text x=""36"" y=""56"" text-anchor=""end"">15</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""10"" aria-valuemax=""10000"" aria-valuenow=""10"" aria-valuetext=""Use the arrows to read the values"">
<path class=""graph-curve graph-phase"" d=""M44.00,152.69 L280.00,149.38 L516.00,146.07 L752.00,142.76"" stroke=""var(--colorBrandForeground1)"" stroke-width=""1.5"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,156.00 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorPalettePurpleForeground2)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,169.87 L280.00,162.93 L516.00,156.00 L752.00,149.07"" stroke=""var(--colorBrandForeground1)"" stroke-width=""2"">
<path class=""graph-curve"" d=""M44.00,149.07 L280.00,142.13 L516.00,135.20 L752.00,128.27"" stroke=""var(--colorPalettePurpleForeground2)"" stroke-width=""2"">
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""></div>
<div class=""graph-path-list""><div class=""graph-path-choice""><fluent-field id=""fluent-field"" label-position=""after""><label id=""fluent-label"" slot=""label"" for=""fluent""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left ear</span></label><fluent-checkbox aria-label=""Left ear"" checked=""true"" id=""fluent"" value=""True"" slot=""input""></fluent-checkbox></fluent-field></div>
",
            drawings[0]);
    }

    /// <summary>
    /// EQ bands and curve knots as points, moved by dragging them, and the Q of a band changed by a pinch and the wheel
    /// </summary>
    [Fact]
    public async Task MovesThePoints()
    {
        ResponseGraphData response = new ResponseGraphData(
            [20, 200, 2000, 20000],
            [
                new ResponseGraphTransfer(1, 1, [0, 4, 0, 0], [0, 0.3, 0, 0]),
                new ResponseGraphTransfer(2, 2, [0, 4, 0, 0], [0, 0.3, 0, 0]),
            ]);
        EqElement peak = new EqElement("b1", "Peak", false, new Channels(null), EqShape.Peak, 200, 1.41, 4);
        EqElement cut = new EqElement("b2", "Cut", false, new Channels(null), EqShape.LowPass, 5000, 0.71);
        List<string> events = new List<string>();
        object receiver = new object();
        Dictionary<string, object?> parameters = new Dictionary<string, object?>
        {
            ["Response"] = response,
            ["Bands"] = new List<EqElement> { peak, cut },
            ["Knots"] = new List<FirfitKnot> { new FirfitKnot(50, -2), new FirfitKnot(8000, 3) },
            ["BandSelected"] = EventCallback.Factory.Create<string>(receiver, id => events.Add("selected " + id)),
            ["BandChange"] = EventCallback.Factory.Create<ResponseGraphBandChange>(receiver, change => events.Add(change.ToString())),
            ["BandQChange"] = EventCallback.Factory.Create<ResponseGraphBandQChange>(receiver, change => events.Add(change.ToString())),
            ["KnotChange"] = EventCallback.Factory.Create<ResponseGraphKnotChange>(receiver, change => events.Add(change.ToString())),
        };

        List<string> drawings = await DrawAsync(
            parameters,
            async graph =>
            {
                await graph.StartDragAsync("band-b1", 100, 100);
                await graph.DragAsync(101, 101);
                await graph.DragAsync(160, 80);
                await graph.EndDragAsync(200, 60, true);
                graph.StartPinch();
                await graph.PinchAsync(1.5, 1, 1, 0, 0, 300, 150);
                await graph.EndPinchAsync(2, 1, 1, 0, 0, 300, 150);
                await graph.WheelQAsync(3, true);
                await graph.WheelQAsync(-2, false);
                await graph.StartDragAsync("knot-1", 500, 100);
                await graph.DragAsync(450, 140);
                await graph.EndDragAsync(450, 140, false);
                await graph.StartDragAsync("band-b2", 600, 200);
                await graph.EndDragAsync(650, 100, true);
            },
            graph =>
            {
                graph.StartPinch();
                return graph.EndPinchAsync(1, 2, 3, 10, -10, 400, 120);
            });

        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">20</text>
<text x=""137.914"" y=""282"" text-anchor=""middle"">50</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">100</text>
<text x=""280"" y=""282"" text-anchor=""middle"">200</text>
<text x=""373.914"" y=""282"" text-anchor=""middle"">500</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""516"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""609.914"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-36</text>
<text x=""36"" y=""222.4"" text-anchor=""end"">-24</text>
<text x=""36"" y=""180.8"" text-anchor=""end"">-12</text>
<text x=""36"" y=""139.2"" text-anchor=""end"">0</text>
<text x=""36"" y=""97.6"" text-anchor=""end"">12</text>
<text x=""36"" y=""56"" text-anchor=""end"">24</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""20"" aria-valuetext=""Use the arrows to read the values"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<g class=""selected-band"">
<circle cx=""280"" cy=""121.333"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b1"" cx=""280"" cy=""121.333"" r=""23"" class=""eq-hit"" data-point=""band-b1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Peak, frequency"" aria-valuetext=""200 Hz, 4 dB, Q 1.41"" aria-valuenow=""200"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""609.914"" cy=""135.2"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b2"" cx=""609.914"" cy=""135.2"" r=""23"" class=""eq-hit"" data-point=""band-b2"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight"" aria-description=""Left and right arrows: frequency."" aria-label=""Cut, frequency"" aria-valuetext=""5,000 Hz, Q 0.71"" aria-valuenow=""5000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""137.914"" cy=""142.133"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-0"" cx=""137.914"" cy=""142.133"" r=""23"" class=""eq-hit"" data-point=""knot-0"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 1, frequency"" aria-valuetext=""50 Hz, &#x2212;2 dB"" aria-valuenow=""50"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""658.086"" cy=""124.8"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-1"" cx=""658.086"" cy=""124.8"" r=""23"" class=""eq-hit"" data-point=""knot-1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 2, frequency"" aria-valuetext=""8,000 Hz, 3 dB"" aria-valuenow=""8000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""></div>
",
            drawings[0]);
        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">20</text>
<text x=""137.914"" y=""282"" text-anchor=""middle"">50</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">100</text>
<text x=""280"" y=""282"" text-anchor=""middle"">200</text>
<text x=""373.914"" y=""282"" text-anchor=""middle"">500</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""516"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""609.914"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-36</text>
<text x=""36"" y=""222.4"" text-anchor=""end"">-24</text>
<text x=""36"" y=""180.8"" text-anchor=""end"">-12</text>
<text x=""36"" y=""139.2"" text-anchor=""end"">0</text>
<text x=""36"" y=""97.6"" text-anchor=""end"">12</text>
<text x=""36"" y=""56"" text-anchor=""end"">24</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""20"" aria-valuetext=""Use the arrows to read the values"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<circle cx=""280"" cy=""121.333"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b1"" cx=""280"" cy=""121.333"" r=""23"" class=""eq-hit"" data-point=""band-b1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Peak, frequency"" aria-valuetext=""200 Hz, 4 dB, Q 1.41"" aria-valuenow=""200"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<g class=""selected-band gesture-selected"">
<circle cx=""609.914"" cy=""135.2"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b2"" cx=""609.914"" cy=""135.2"" r=""23"" class=""eq-hit"" data-point=""band-b2"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight"" aria-description=""Left and right arrows: frequency."" aria-label=""Cut, frequency"" aria-valuetext=""5,000 Hz, Q 0.71"" aria-valuenow=""5000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""137.914"" cy=""142.133"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-0"" cx=""137.914"" cy=""142.133"" r=""23"" class=""eq-hit"" data-point=""knot-0"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 1, frequency"" aria-valuetext=""50 Hz, &#x2212;2 dB"" aria-valuenow=""50"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""658.086"" cy=""124.8"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-1"" cx=""658.086"" cy=""124.8"" r=""23"" class=""eq-hit"" data-point=""knot-1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 2, frequency"" aria-valuetext=""8,000 Hz, 3 dB"" aria-valuenow=""8000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""></div>
",
            drawings[1]);
        Assert.Equal(
            @"<svg aria-busy=""false"" class=""audio-graph"" viewBox=""0 0 800 300"" role=""group"" aria-label=""DSP response"">
<rect x=""44"" y=""52"" width=""708"" height=""208"">
<text x=""44"" y=""282"" text-anchor=""middle"">20</text>
<text x=""137.914"" y=""282"" text-anchor=""middle"">50</text>
<text x=""208.957"" y=""282"" text-anchor=""middle"">100</text>
<text x=""280"" y=""282"" text-anchor=""middle"">200</text>
<text x=""373.914"" y=""282"" text-anchor=""middle"">500</text>
<text x=""444.957"" y=""282"" text-anchor=""middle"">1k</text>
<text x=""516"" y=""282"" text-anchor=""middle"">2k</text>
<text x=""609.914"" y=""282"" text-anchor=""middle"">5k</text>
<text x=""680.957"" y=""282"" text-anchor=""middle"">10k</text>
<text x=""752"" y=""282"" text-anchor=""middle"">20k</text>
<text x=""36"" y=""264"" text-anchor=""end"">-36</text>
<text x=""36"" y=""222.4"" text-anchor=""end"">-24</text>
<text x=""36"" y=""180.8"" text-anchor=""end"">-12</text>
<text x=""36"" y=""139.2"" text-anchor=""end"">0</text>
<text x=""36"" y=""97.6"" text-anchor=""end"">12</text>
<text x=""36"" y=""56"" text-anchor=""end"">24</text>
<text x=""760"" y=""264"">-180°</text>
<text x=""760"" y=""212"">-90°</text>
<text x=""760"" y=""160"">0°</text>
<text x=""760"" y=""108"">90°</text>
<text x=""760"" y=""56"">180°</text>
<text x=""36"" y=""44"" text-anchor=""end"">dB</text>
<rect id=""plot-probe"" class=""graph-probe-target"" x=""44"" y=""52"" width=""708"" height=""208"" tabindex=""0"" role=""slider"" aria-label=""Graph reading frequency"" aria-describedby=""plot-keys"" aria-valuemin=""20"" aria-valuemax=""20000"" aria-valuenow=""20"" aria-valuetext=""Use the arrows to read the values"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4"">
<path class=""graph-curve graph-phase"" d=""M44.00,156.00 L280.00,146.07 L516.00,156.00 L752.00,156.00"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""1.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorBrandForeground1)"" stroke-width=""4.5"">
<path class=""graph-curve"" d=""M44.00,135.20 L280.00,121.33 L516.00,135.20 L752.00,135.20"" stroke=""var(--colorPaletteBerryForeground3)"" stroke-width=""2"">
<circle cx=""280"" cy=""121.333"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b1"" cx=""280"" cy=""121.333"" r=""23"" class=""eq-hit"" data-point=""band-b1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Peak, frequency"" aria-valuetext=""200 Hz, 4 dB, Q 1.41"" aria-valuenow=""200"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<g class=""selected-band gesture-selected"">
<circle cx=""609.914"" cy=""135.2"" r=""5"" class=""eq-point"">
<circle id=""plot-band-b2"" cx=""609.914"" cy=""135.2"" r=""23"" class=""eq-hit"" data-point=""band-b2"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight"" aria-description=""Left and right arrows: frequency."" aria-label=""Cut, frequency"" aria-valuetext=""5,000 Hz, Q 0.71"" aria-valuenow=""5000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""137.914"" cy=""142.133"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-0"" cx=""137.914"" cy=""142.133"" r=""23"" class=""eq-hit"" data-point=""knot-0"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 1, frequency"" aria-valuetext=""50 Hz, &#x2212;2 dB"" aria-valuenow=""50"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<circle cx=""658.086"" cy=""124.8"" r=""5"" class=""eq-point"">
<circle id=""plot-knot-1"" cx=""658.086"" cy=""124.8"" r=""23"" class=""eq-hit"" data-point=""knot-1"" tabindex=""0"" role=""slider"" aria-keyshortcuts=""ArrowLeft ArrowRight ArrowUp ArrowDown"" aria-description=""Left and right arrows: frequency. Up and down arrows: gain."" aria-label=""Knot 2, frequency"" aria-valuetext=""8,000 Hz, 3 dB"" aria-valuenow=""8000"" aria-valuemin=""20"" aria-valuemax=""20000"" __internal_stopPropagation_onclick>
<div class=""graph-key"" role=""group"" aria-label=""Graph legend""><span><i class=""path-swatch"" style=""color: var(--colorBrandForeground1)"" aria-hidden=""true""></i>Left</span><span><i class=""path-swatch"" style=""color: var(--colorPaletteBerryForeground3)"" aria-hidden=""true""></i>Right</span><span><i aria-hidden=""true""></i>Magnitude (dB)</span> <span><i class=""phase-key"" aria-hidden=""true""></i>Phase (&#xB0;)</span></div>
<div class=""graph-reading"" aria-label=""Cursor values""></div>
",
            drawings[2]);
        Assert.Equal(
            @"selected b1
ResponseGraphBandChange { Id = b1, FrequencyHz = 359, GainDb = 9.8 }
ResponseGraphBandChange { Id = b1, FrequencyHz = 531, GainDb = 15.5 }
ResponseGraphBandQChange { Id = b1, Q = 2.11 }
ResponseGraphBandQChange { Id = b1, Q = 2.82 }
ResponseGraphBandQChange { Id = b1, Q = 1.88 }
ResponseGraphBandQChange { Id = b1, Q = 1.17 }
ResponseGraphKnotChange { Index = 1, FrequencyHz = 4912, GainDb = -8.5 }
selected b2
ResponseGraphBandChange { Id = b2, FrequencyHz = 8144, GainDb = 0 }",
            string.Join("\n", events));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Draws a graph, then applies the gestures one at a time
    /// </summary>
    /// <param name="parameters">The parameters of the graph</param>
    /// <param name="gestures">The gestures, each with the graph drawn after it</param>
    /// <returns>The drawing at the start and after each gesture</returns>
    private static async Task<List<string>> DrawAsync(Dictionary<string, object?> parameters, params Func<ResponseGraph, Task>[] gestures)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        ServiceCollection services = new ServiceCollection();
        services.AddLuxUi();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IJSRuntime>(new SilentRuntime());
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using HtmlRenderer renderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            ResponseGraph? graph = null;
            Action<ResponseGraph> capture = drawn => graph = drawn;
            ParameterView hostParameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["Graph"] = parameters, ["Capture"] = capture });
            HtmlRootComponent root = await renderer.RenderComponentAsync<GraphHost>(hostParameters);
            List<string> drawings = [Drawing(root.ToHtmlString())];
            foreach (Func<ResponseGraph, Task> gesture in gestures)
            {
                await gesture(graph!);
                drawings.Add(Drawing(root.ToHtmlString()));
            }
            return drawings;
        });
    }

    /// <summary>
    /// The elements of a drawing the tests compare, one per line, without the scope of the styles and the generated ids
    /// </summary>
    /// <param name="html">The markup of the graph</param>
    /// <returns>The text of the drawing</returns>
    private static string Drawing(string html)
    {
        StringBuilder text = new StringBuilder();
        foreach (Match match in s_drawn.Matches(html))
        {
            string element = Regex.Replace(match.Value, @" b-[a-z0-9]{10}", string.Empty);
            element = Regex.Replace(element, @"lux-response-plot-\d+", "plot");
            element = Regex.Replace(element, @"""f[0-9a-f]{6,8}", @"""fluent");
            element = Regex.Replace(element, @"\s+", " ");
            text.Append(element).Append('\n');
        }
        return text.ToString();
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// Draws a graph with the given parameters and hands it to the test
    /// </summary>
    private sealed class GraphHost : ComponentBase
    {
        /// <summary>
        /// The parameters of the graph
        /// </summary>
        [Parameter]
        public Dictionary<string, object?> Graph { get; set; } = [];

        /// <summary>
        /// Takes the graph once drawn
        /// </summary>
        [Parameter]
        public Action<ResponseGraph> Capture { get; set; } = _ => { };

        /// <inheritdoc />
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<ResponseGraph>(0);
            foreach (KeyValuePair<string, object?> parameter in this.Graph)
                builder.AddAttribute(1, parameter.Key, parameter.Value);
            builder.AddComponentReferenceCapture(2, graph => this.Capture((ResponseGraph)graph));
            builder.CloseComponent();
        }
    }

    /// <summary>
    /// A script runtime that answers every call with nothing
    /// </summary>
    private sealed class SilentRuntime : IJSRuntime
    {
        /// <inheritdoc />
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            return ValueTask.FromResult<TValue>(default!);
        }

        /// <inheritdoc />
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            return ValueTask.FromResult<TValue>(default!);
        }
    }

    #endregion
}
