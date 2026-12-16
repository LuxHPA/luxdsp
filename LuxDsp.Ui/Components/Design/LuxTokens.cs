using LuxHPA.Design.Geometry;
using LuxHPA.Design.Tokens;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using System.Globalization;
using System.Text;

namespace LuxDsp.Ui.Components.Design;

/// <summary>
/// The design tokens of the pages as CSS variables named <c>--lux-*</c>, written once in the head of the host page from
/// the design library: the fonts, the type scale, the spacing, the radii, the sizes and the motion on the root; the
/// colours, the shadows and the glow on the body and the backdrops of its dialogs, light by default and dark with <c>data-theme="dark"</c>. It is the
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

    /// <summary>
    /// The height of the navigation bar of a desktop, until the L frame takes its place
    /// </summary>
    private const double TopBarHeight = 56;

    /// <summary>
    /// The height of the navigation bar at the bottom of a phone, until the L frame takes its place
    /// </summary>
    private const double TabBarHeight = 64;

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

        Variable(css, "touch", Px(LuxSizes.IconButton));
        Variable(css, "field", Px(LuxSizes.FieldHeight));
        Variable(css, "row-1", Px(LuxSizes.RowData));
        Variable(css, "row-2", Px(LuxSizes.RowFilterDesktop));
        Variable(css, "row-menu", Px(LuxSizes.RowMenuDesktop));
        Variable(css, "chip", Px(LuxSizes.TagHeight));
        Variable(css, "button", Px(LuxSizes.ButtonHeight));
        Variable(css, "button-ghost", Px(LuxSizes.ButtonGhostHeight));
        Variable(css, "button-ghost-small", Px(LuxSizes.ButtonGhostSmallHeight));
        Variable(css, "icon", Px(LuxSizes.Icon));
        Variable(css, "icon-small", Px(LuxSizes.IconSmall));
        Variable(css, "icon-field", Px(LuxSizes.IconField));
        Variable(css, "app-bar", Px(LuxFrame.Desktop.HeaderMin));
        Variable(css, "page-margin", Px(LuxFrame.Desktop.ContentRight));
        Variable(css, "top-bar-height", Px(TopBarHeight));
        Variable(css, "tab-bar-height", Px(TabBarHeight));

        foreach (LuxTransition motion in Motions())
            Variable(css, Name(motion.Name), Transition(motion));
        Variable(css, "motion-ignite-glow-delay", Ms(LuxMotion.Ignite.GlowDelay));
        css.Append('}');

        css.Append($"@media (max-width:{Px(WindowClasses.WebPhoneMaxWidth)}){{:root{{");
        Variable(css, "touch", Px(LuxSizes.TouchMin));
        Variable(css, "field", Px(LuxSizes.TouchMin));
        Variable(css, "row-1", Px(LuxSizes.RowMenu));
        Variable(css, "row-2", Px(LuxSizes.RowMedia));
        Variable(css, "row-menu", Px(LuxSizes.RowMenu));
        Variable(css, "app-bar", Px(LuxFrame.Phone.HeaderMin));
        Variable(css, "page-margin", Px(LuxFrame.Phone.ContentRight));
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
