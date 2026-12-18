// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Design.Geometry;
using LuxHPA.Design.Tokens;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using System.Globalization;
using System.Text;

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The design tokens of the pages as CSS variables named <c>--lux-*</c>, written once in the head of the host page from
/// the design library: the fonts, the type scale, the spacing, the radii, the sizes and the motion on the root, with the
/// measures of the L frame of the desktop, up to the phone width and inside LuxDroid of the phone, and under the height of a landscape phone of the landscape phone; the colours, the shadows and the glow on the body and the backdrops of its dialogs, light by default and dark with <c>data-theme="dark"</c>. It is the
/// only place of the pages that holds a visual value
/// </summary>
public sealed class LuxTokens : ComponentBase
{
    #region Constants

    /// <summary>
    /// The family of Geist in the pages
    /// </summary>
    private const string SansFamily = "Geist";

    /// <summary>
    /// The family of Geist Mono in the pages
    /// </summary>
    private const string MonoFamily = "Geist Mono";

    #endregion

    #region Static fields

    /// <summary>
    /// The style sheet, built once
    /// </summary>
    private static readonly MarkupString s_style = new MarkupString($"<style>{BuildCss()}</style>");

    #endregion

    #region Protected methods

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddMarkupContent(0, s_style.Value);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The style sheet of the tokens
    /// </summary>
    /// <returns>The CSS text</returns>
    private static string BuildCss()
    {
        StringBuilder css = new StringBuilder();
        FontFace(css, SansFamily, "Geist[wght].woff2");
        FontFace(css, MonoFamily, "GeistMono[wght].woff2");

        css.Append(":root{");
        Variable(css, "font-sans", $"'{SansFamily}', system-ui, sans-serif");
        Variable(css, "font-mono", $"'{MonoFamily}', ui-monospace, monospace");
        foreach (LuxTypeStyle type in LuxType.All)
        {
            string name = Name(type.Name);
            string family = type.Family == LuxFontFamily.Mono ? "var(--lux-font-mono)" : "var(--lux-font-sans)";
            Variable(css, name, $"{type.Weight} {Px(type.Size)}/{Px(type.LineHeight)} {family}");
            if (type.ActiveWeight is int active)
                Variable(css, name + "-active-weight", Number(active));
            if (type.TrackingEm != 0)
                Variable(css, name + "-tracking", Number(type.TrackingEm) + "em");
        }

        foreach (double step in LuxSpace.Scale)
            Variable(css, "space-" + Number(step), Px(step));

        Variable(css, "radius-3", Px(LuxShape.RadiusCover));
        Variable(css, "radius-5", Px(LuxShape.RadiusThumb));
        Variable(css, "radius-12", Px(LuxShape.RadiusControl));
        Variable(css, "radius-14", Px(LuxShape.RadiusCard));
        Variable(css, "radius-22", Px(LuxShape.RadiusSheet));
        Variable(css, "stroke-icon", Number(LuxShape.StrokeIcon));
        Variable(css, "stroke-hair", Px(LuxShape.StrokeHair));
        Variable(css, "stroke-control", Px(LuxShape.StrokeControl));
        Variable(css, "stroke-light", Px(LuxShape.StrokeLight));
        Variable(css, "focus-offset", Px(LuxShape.FocusOffset));

        Variable(css, "touch", Px(LuxSizes.IconButton));
        Variable(css, "field", Px(LuxSizes.FieldHeight));
        Variable(css, "row-1", Px(LuxSizes.RowData));
        Variable(css, "row-2", Px(LuxSizes.RowFilterDesktop));
        Variable(css, "row-menu", Px(LuxSizes.RowMenuDesktop));
        Variable(css, "chip-option", Px(LuxChips.OptionDesktop));
        Variable(css, "chip", Px(LuxSizes.TagHeight));
        Variable(css, "button", Px(LuxSizes.ButtonHeight));
        Variable(css, "button-ghost", Px(LuxSizes.ButtonGhostHeight));
        Variable(css, "button-ghost-small", Px(LuxSizes.ButtonGhostSmallHeight));
        Variable(css, "icon", Px(LuxSizes.Icon));
        Variable(css, "icon-small", Px(LuxSizes.IconSmall));
        Variable(css, "icon-field", Px(LuxSizes.IconField));
        Frame(css, LuxFrame.Desktop, StemShoulder.Desktop, LuxType.Display);
        Variable(css, "taper-last", Number(TaperWeights.Last));

        foreach (LuxTransition motion in Motions())
            Variable(css, Name(motion.Name), Transition(motion));
        Variable(css, "motion-ignite-glow-delay", Ms(LuxMotion.Ignite.GlowDelay));
        Variable(css, "motion-snackbar-offset", Px(LuxMotion.SnackbarOffset));
        css.Append('}');

        // The touch sizes of the app: on a phone, on a touch screen with no mouse or trackpad, and inside LuxDroid
        StringBuilder touch = new StringBuilder();
        Variable(touch, "touch", Px(LuxSizes.TouchMin));
        Variable(touch, "field", Px(LuxSizes.TouchMin));
        Variable(touch, "row-1", Px(LuxSizes.RowMenu));
        Variable(touch, "row-2", Px(LuxSizes.RowMedia));
        Variable(touch, "row-menu", Px(LuxSizes.RowMenu));
        Variable(touch, "chip-option", Px(LuxChips.Option));
        css.Append($"@media (width<{Px(WindowClasses.TabletMinWidth)}),(pointer:coarse) and (not (any-pointer:fine)){{:root{{").Append(touch).Append("}}");

        // A touch screen with no mouse or trackpad takes the frame of the tablet at every width above the phone
        css.Append("@media (pointer:coarse) and (not (any-pointer:fine)){:root{");
        Frame(css, LuxFrame.Tablet, StemShoulder.Tablet, LuxType.Display);
        css.Append("}}");

        css.Append($"@media (width<{Px(WindowClasses.TabletMinWidth)}){{:root{{");
        Frame(css, LuxFrame.Phone, StemShoulder.Phone, LuxType.DisplayMd);
        css.Append("}}");

        // A page lower than a landscape phone takes its frame, whatever its width
        css.Append($"@media (height<{Px(WindowClasses.PhoneLandscapeMaxHeight)}){{:root{{");
        Frame(css, LuxFrame.PhoneLandscape, StemShoulder.PhoneLandscape, LuxType.DisplayMd);
        css.Append("}}");

        // Inside LuxDroid the pages take the frame of the window class of the app around them
        css.Append("body[data-embedded]{").Append(touch);
        Frame(css, LuxFrame.Phone, StemShoulder.Phone, LuxType.DisplayMd);
        css.Append('}');
        css.Append($"@media (min-width:{Px(WindowClasses.TabletMinWidth)}){{body[data-embedded]{{");
        Frame(css, LuxFrame.Tablet, StemShoulder.Tablet, LuxType.Display);
        css.Append("}}");
        css.Append($"@media (height<{Px(WindowClasses.PhoneLandscapeMaxHeight)}){{body[data-embedded]{{");
        Frame(css, LuxFrame.PhoneLandscape, StemShoulder.PhoneLandscape, LuxType.DisplayMd);
        css.Append("}}");

        css.Append("@media (prefers-reduced-motion:reduce){:root{");
        foreach (LuxTransition motion in Motions())
            Variable(css, Name(motion.Name), Transition(LuxMotion.ReducedFade));
        Variable(css, "motion-ignite-glow-delay", "0ms");
        css.Append("}}");

        // The backdrops of the dialogs take the theme too: before Chromium 122 they inherit nothing from the page
        Theme(css, "body,body ::backdrop", "light", dark: false);
        Theme(css, "body[data-theme=\"dark\"],body[data-theme=\"dark\"] ::backdrop", "dark", dark: true);
        return css.ToString();
    }

    /// <summary>
    /// The colours, shadows and glow of a theme
    /// </summary>
    /// <param name="css">The style sheet being built</param>
    /// <param name="selector">The element the theme applies to</param>
    /// <param name="scheme">The colour scheme of the native controls</param>
    /// <param name="dark">The dark values, rather than the light ones</param>
    private static void Theme(StringBuilder css, string selector, string scheme, bool dark)
    {
        css.Append(selector).Append('{');
        css.Append("color-scheme:").Append(scheme).Append(';');
        foreach (LuxColor color in LuxColors.All)
            Variable(css, Name(color.Name), Color(dark ? color.Dark : color.Light));
        Variable(css, "shadow-menu", Shadow(LuxElevation.Menu, dark));
        Variable(css, "shadow-snackbar", Shadow(LuxElevation.Snackbar, dark));
        Variable(css, "shadow-sheet", Shadow(LuxElevation.Sheet, dark));
        Variable(css, "shadow-dialog", Shadow(LuxElevation.Dialog, dark));
        IReadOnlyList<LuxShadow> glow = dark ? LuxElevation.Glow.Dark : LuxElevation.Glow.Light;
        Variable(css, "glow", string.Join(' ', glow.Select(layer => $"drop-shadow({Px(layer.X)} {Px(layer.Y)} {Px(layer.Blur)} {Color(layer.Color)})")));
        css.Append('}');
    }

    /// <summary>
    /// The measures of the L frame, and the first size of the tapered title, of a window class
    /// </summary>
    /// <param name="css">The style sheet being built</param>
    /// <param name="frame">The frame of the window class</param>
    /// <param name="shoulder">The shoulder at the top of the stem of the window class</param>
    /// <param name="title">The size the title of a page starts from before it steps down</param>
    private static void Frame(StringBuilder css, LuxFrame frame, StemShoulder shoulder, LuxTypeStyle title)
    {
        // The shoulder as a mask over the top of the stem, in the coordinates of the stem: from its inner edge at the
        // top, bending out and down to its outer edge
        double width = frame.StemWidth;
        string curve = FormattableString.Invariant(
            $"M{width} 0C{width - shoulder.InnerPull} {shoulder.TopDrop} 0 {shoulder.OuterDrop} 0 {shoulder.Height}L{width} {shoulder.Height}Z");
        string mask = FormattableString.Invariant(
            $"%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {width} {shoulder.Height}'%3E%3Cpath d='{curve}'/%3E%3C/svg%3E");
        Variable(css, "stem-top", Px(shoulder.Top));
        Variable(css, "stem-shoulder", Px(shoulder.Height));
        Variable(css, "stem-shoulder-mask", $"url(\"data:image/svg+xml,{mask}\")");
        Variable(css, "stem", Px(frame.StemWidth));
        Variable(css, "stem-inset", Px(frame.StemInset));
        Variable(css, "content-left", Px(frame.ContentLeft));
        Variable(css, "page-margin", Px(frame.ContentRight));
        Variable(css, "app-bar", Px(frame.HeaderMin));
        Variable(css, "nav-pitch", Px(frame.NavPitch));
        Variable(css, "nav-icon", Px(frame.NavIcon));
        Variable(css, "nav-chip", Px(frame.NavChip));
        Variable(css, "nav-label", frame.NavLabels ? "block" : "none");
        Variable(css, "taper-first", Number(TaperWeights.Steps.ToList().IndexOf(title)));
    }

    /// <summary>
    /// The motions that have a CSS variable
    /// </summary>
    /// <returns>The motions</returns>
    private static IEnumerable<LuxTransition> Motions() =>
        [LuxMotion.Press, LuxMotion.Yard, LuxMotion.Off, LuxMotion.Bypass, LuxMotion.Ignite, LuxMotion.Confluence, LuxMotion.Loading, LuxMotion.Page];

    /// <summary>
    /// Appends a font face served by the library
    /// </summary>
    /// <param name="css">The style sheet being built</param>
    /// <param name="family">The name of the family</param>
    /// <param name="file">The file under <c>fonts/</c></param>
    private static void FontFace(StringBuilder css, string family, string file)
    {
        css.Append($"@font-face{{font-family:'{family}';src:url('_content/LuxDsp.Ui/fonts/{file}') format('woff2');font-weight:100 900;font-style:normal;font-display:swap}}");
    }

    /// <summary>
    /// Appends a variable
    /// </summary>
    /// <param name="css">The style sheet being built</param>
    /// <param name="name">The name after <c>--lux-</c></param>
    /// <param name="value">The value</param>
    private static void Variable(StringBuilder css, string name, string value)
    {
        css.Append("--lux-").Append(name).Append(':').Append(value).Append(';');
    }

    /// <summary>
    /// The CSS name of a token of the design system: <c>surface.bg</c> is <c>surface-bg</c>, <c>type.body</c> is <c>type-body</c>
    /// </summary>
    /// <param name="name">The name of the design system</param>
    /// <returns>The name after <c>--lux-</c></returns>
    private static string Name(string name) => name.Replace('.', '-');

    /// <summary>
    /// A length in CSS pixels
    /// </summary>
    /// <param name="value">The length</param>
    /// <returns>The CSS length</returns>
    private static string Px(double value) => Number(value) + "px";

    /// <summary>
    /// A duration in milliseconds
    /// </summary>
    /// <param name="value">The duration</param>
    /// <returns>The CSS time</returns>
    private static string Ms(TimeSpan value) => Number(value.TotalMilliseconds) + "ms";

    /// <summary>
    /// A number as CSS writes it
    /// </summary>
    /// <param name="value">The number</param>
    /// <returns>The text of the number</returns>
    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A colour as 0xAARRGGBB in CSS
    /// </summary>
    /// <param name="argb">The colour</param>
    /// <returns>The CSS colour</returns>
    private static string Color(uint argb)
    {
        uint alpha = argb >> 24;
        string rgb = $"{(argb >> 16) & 0xFF} {(argb >> 8) & 0xFF} {argb & 0xFF}";
        return alpha == 0xFF ? $"rgb({rgb})" : $"rgb({rgb} / {Number(Math.Round(alpha / 255.0, 3))})";
    }

    /// <summary>
    /// A shadow of a theme as a CSS box shadow
    /// </summary>
    /// <param name="shadows">The shadow</param>
    /// <param name="dark">The dark layers, rather than the light ones</param>
    /// <returns>The CSS box shadow</returns>
    private static string Shadow(LuxShadows shadows, bool dark) =>
        string.Join(", ", (dark ? shadows.Dark : shadows.Light).Select(layer => $"{Px(layer.X)} {Px(layer.Y)} {Px(layer.Blur)} {Color(layer.Color)}"));

    /// <summary>
    /// A motion as the duration and easing of a CSS transition
    /// </summary>
    /// <param name="motion">The motion</param>
    /// <returns>The CSS duration and timing function</returns>
    private static string Transition(LuxTransition motion)
    {
        LuxCurve curve = motion.Curve;
        string easing = curve == LuxMotion.Linear ? "linear" : $"cubic-bezier({Number(curve.X1)},{Number(curve.Y1)},{Number(curve.X2)},{Number(curve.Y2)})";
        return $"{Ms(motion.Duration)} {easing}";
    }

    #endregion
}
