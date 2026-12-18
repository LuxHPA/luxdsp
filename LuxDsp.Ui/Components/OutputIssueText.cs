// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Localization;
using LuxDsp.Ui.Localization;
using LuxDsp.Ui.Services;
using LuxHPA.Api;
using LuxHPA.Api.Json;

namespace LuxDsp.Ui.Components;

/// <summary>
/// The texts of the output configuration of a player: its issues and the names of its noise shaping filters
/// </summary>
internal static class OutputIssueText
{
    #region Public methods

    /// <summary>
    /// What a conversion issue means for the user and what to change
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="formats">The labels of rates</param>
    /// <param name="issue">The issue</param>
    /// <returns>The message</returns>
    public static string IssueMessage(this IStringLocalizer<Strings> localizer, Formats formats, ConversionIssue issue)
    {
        string where = issue.Section is null
            ? string.Empty
            : $"{localizer["output.sections." + SnakeCaseEnumConverter<SourceKind>.Name(issue.Section.Value)]}: ";
        string sources = string.Join(", ", issue.SourceRatesHz.Select(formats.RateLabel));
        string rate = issue.RateHz is null ? string.Empty : formats.RateLabel(issue.RateHz.Value);
        bool hasBits = issue.Bits > 0;
        bool hasRate = !string.IsNullOrEmpty(rate);

        switch (issue.Code)
        {
            case IssueCode.NoPcmOutput:
                return localizer["issues.noPcmOutput", where];
            case IssueCode.NoDsdOutput:
                string cause = issue.DsdCause switch
                {
                    DsdCause.DeviceWithoutDsd => "device_without_dsd",
                    DsdCause.PlayerWithoutDsd => "player_without_dsd",
                    DsdCause.SoftwareVolume => "software_volume",
                    _ => "other",
                };
                return localizer["issues.noDsdOutput." + cause, where];
            case IssueCode.RateNotAccepted:
                if (hasRate)
                    return localizer["issues.rateNotAccepted", where, rate];
                return localizer["issues.sourcesRateNotAccepted", where, sources];
            case IssueCode.DepthNotAccepted:
                string depthKey;
                if (hasBits)
                {
                    depthKey = hasRate ? "bitsRate" : "bits";
                }
                else
                {
                    depthKey = hasRate ? "rate" : "plain";
                }
                return localizer["issues.depthNotAccepted." + depthKey, where, issue.Bits ?? 0, rate];
            case IssueCode.NoiseShapingUnavailable:
                return localizer["issues.noiseShapingUnavailable", where, localizer.ShapingLabel(issue.Filter), rate, formats.RateListLabel(issue.FilterRatesHz)];
            case IssueCode.DitherNotApplicable:
                return localizer["issues.ditherNotApplicable", where];
            case IssueCode.ChoiceNotAllowed:
                switch (issue.Field)
                {
                    case IssueField.RateLimit:
                        return localizer["issues.rateLimitNotAllowed", where];
                    case IssueField.Modulator:
                        return localizer["issues.deviceModulatorOptions", where];
                    case IssueField.Dither:
                        return localizer["issues.ditherWhenNeededWithoutDither", where];
                    case IssueField.Resampler:
                        return localizer["issues.resamplerNotAllowed", where];
                    case IssueField.Bitrate:
                        return localizer["issues.bitrateNotAllowed"];
                    default:
                        return localizer["issues.sameAsSourceNotAllowed", where];
                }
            case IssueCode.TrellisOutOfRange:
                return localizer["issues.trellisOutOfRange", where];
            case IssueCode.ProfileWithBitPerfect:
                return localizer["issues.profileWithBitPerfect"];
            case IssueCode.FirVariantMissing:
                return localizer["issues.firVariantMissing", issue.Impulse ?? string.Empty, rate];
            case IssueCode.EngineEffectMissing:
                return localizer["issues.engineEffectMissing", issue.Effect ?? string.Empty];
            case IssueCode.SourceNotAccepted:
                return localizer["issues.sourceNotAccepted." + (hasBits ? "bits" : "plain"), sources, issue.Bits ?? 0];
            case IssueCode.SourceRateBelowMinimum:
                return localizer["issues.sourceRateBelowMinimum", rate];
            case IssueCode.VulkanRequired:
                return localizer["issues.vulkanRequired", where];
            case IssueCode.DeviceModulatorMissing:
                return localizer["issues.deviceModulatorMissing", where];
            case IssueCode.OpusNotAccepted:
                return localizer["issues.opusNotAccepted"];
            default:
                return where + SnakeCaseEnumConverter<IssueCode>.Name(issue.Code);
        }
    }

    /// <summary>
    /// The issues of a list, one after the other
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="formats">The labels of rates</param>
    /// <param name="issues">The issues</param>
    /// <returns>The messages joined by a space</returns>
    public static string IssueMessages(this IStringLocalizer<Strings> localizer, Formats formats, IEnumerable<ConversionIssue> issues)
    {
        return string.Join(' ', issues.Select(issue => localizer.IssueMessage(formats, issue)));
    }

    /// <summary>
    /// The name of a SoX noise shaping filter
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="filter">The filter; empty for none</param>
    /// <returns>The name</returns>
    public static string ShapingLabel(this IStringLocalizer<Strings> localizer, ShapingFilter? filter)
    {
        if (filter is null)
            return string.Empty;
        string name = SnakeCaseEnumConverter<ShapingFilter>.Name(filter.Value);
        LocalizedString label = localizer["output.shaping." + name];
        return label.ResourceNotFound ? name : label.Value;
    }

    #endregion
}
