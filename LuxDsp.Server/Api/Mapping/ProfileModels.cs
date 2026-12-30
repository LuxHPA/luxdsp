// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Profiles;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The profiles and their responses between the engine and the API models
/// </summary>
public static class ProfileModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="document"/> to its API model
    /// </summary>
    /// <param name="document">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ProfileDocument ToModel(this ProfileDocument document) =>
        new M.ProfileDocument(
            document.Format,
            document.Version,
            document.Name,
            document.AutoHeadroom,
            document.HeadroomDb,
            [.. document.Elements.Select(element => element switch
            {
                EqElement eq => (M.ProfileElement)new M.EqElement(
                    eq.Id,
                    eq.Name,
                    eq.Bypass,
                    new M.Channels(eq.Channels.List),
                    EnumModels.Map<EqShape, M.EqShape>(eq.Shape),
                    eq.FrequencyHz,
                    eq.Q,
                    eq.GainDb),
                FirElement fir => new M.FirElement(fir.Id, fir.Name, fir.Bypass, fir.ImpulseId),
                GainElement gain => new M.GainElement(gain.Id, gain.Name, gain.Bypass, new M.Channels(gain.Channels.List), gain.GainDb),
                DelayElement delay => new M.DelayElement(delay.Id, delay.Name, delay.Bypass, new M.Channels(delay.Channels.List), delay.DelayMs),
                CrossfeedElement crossfeed => new M.CrossfeedElement(
                    crossfeed.Id,
                    crossfeed.Name,
                    crossfeed.Bypass,
                    EnumModels.Map<CrossfeedPreset, M.CrossfeedPreset>(crossfeed.Preset),
                    crossfeed.CutoffHz,
                    crossfeed.FeedDb),
                FirfitElement firfit => new M.FirfitElement(
                    firfit.Id,
                    firfit.Name,
                    firfit.Bypass,
                    [.. firfit.Knots.Select(knot => new M.FirfitKnot(knot.FrequencyHz, knot.GainDb))],
                    firfit.Taps),
                BiquadElement biquad => new M.BiquadElement(
                    biquad.Id,
                    biquad.Name,
                    biquad.Bypass,
                    new M.Channels(biquad.Channels.List),
                    biquad.B0,
                    biquad.B1,
                    biquad.B2,
                    biquad.A0,
                    biquad.A1,
                    biquad.A2),
                _ => throw new InvalidOperationException("unknown element"),
            })]);

    /// <summary>
    /// Maps the API model <paramref name="document"/> to its engine value
    /// </summary>
    /// <param name="document">The value to map</param>
    /// <returns>The engine value</returns>
    public static ProfileDocument ToDomain(this M.ProfileDocument document) =>
        new ProfileDocument(
            document.Format,
            document.Version,
            document.Name,
            document.AutoHeadroom,
            document.HeadroomDb,
            [.. document.Elements.Select(element => element switch
            {
                M.EqElement eq => (Element)new EqElement(
                    eq.Id,
                    eq.Name,
                    eq.Bypass,
                    new Channels(eq.Channels.List),
                    EnumModels.Map<M.EqShape, EqShape>(eq.Shape),
                    eq.FrequencyHz,
                    eq.Q,
                    eq.GainDb),
                M.FirElement fir => new FirElement(fir.Id, fir.Name, fir.Bypass, fir.ImpulseId),
                M.GainElement gain => new GainElement(gain.Id, gain.Name, gain.Bypass, new Channels(gain.Channels.List), gain.GainDb),
                M.DelayElement delay => new DelayElement(delay.Id, delay.Name, delay.Bypass, new Channels(delay.Channels.List), delay.DelayMs),
                M.CrossfeedElement crossfeed => new CrossfeedElement(
                    crossfeed.Id,
                    crossfeed.Name,
                    crossfeed.Bypass,
                    EnumModels.Map<M.CrossfeedPreset, CrossfeedPreset>(crossfeed.Preset),
                    crossfeed.CutoffHz,
                    crossfeed.FeedDb),
                M.FirfitElement firfit => new FirfitElement(
                    firfit.Id,
                    firfit.Name,
                    firfit.Bypass,
                    [.. firfit.Knots.Select(knot => new FirfitKnot(knot.FrequencyHz, knot.GainDb))],
                    firfit.Taps),
                M.BiquadElement biquad => new BiquadElement(
                    biquad.Id,
                    biquad.Name,
                    biquad.Bypass,
                    new Channels(biquad.Channels.List),
                    biquad.B0,
                    biquad.B1,
                    biquad.B2,
                    biquad.A0,
                    biquad.A1,
                    biquad.A2),
                _ => throw new InvalidOperationException("unknown element"),
            })]);

    /// <summary>
    /// Maps <paramref name="profile"/> to its API model
    /// </summary>
    /// <param name="profile">The value to map</param>
    /// <returns>The API model</returns>
    public static M.AudioProfile ToModel(this Profile profile) =>
        new M.AudioProfile(profile.Id, profile.Revision, profile.Document.ToModel(), profile.UpdatedAt.ToSqliteText());

    /// <summary>
    /// Maps <paramref name="listing"/> to its API model
    /// </summary>
    /// <param name="listing">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ProfileListing ToModel(this ProfileListing listing) =>
        new M.ProfileListing(
            listing.Id,
            listing.Revision,
            listing.Document.ToModel(),
            listing.UpdatedAt.ToSqliteText(),
            [.. listing.Players.Select(player => new M.PlayerRef(player.Id, player.Name))]);

    /// <summary>
    /// Maps <paramref name="scope"/> to its API model
    /// </summary>
    /// <param name="scope">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ResponseScope ToModel(this Scope scope) => scope switch
    {
        Scope.Element element => new M.ResponseScope.Element(element.ElementId),
        _ => new M.ResponseScope.Chain(),
    };

    /// <summary>
    /// Maps the API model <paramref name="scope"/> to its engine value
    /// </summary>
    /// <param name="scope">The value to map</param>
    /// <returns>The engine value</returns>
    public static Scope ToDomain(this M.ResponseScope scope) => scope switch
    {
        M.ResponseScope.Element element => new Scope.Element(element.ElementId),
        _ => new Scope.Chain(),
    };

    /// <summary>
    /// The response of <paramref name="result"/> to the request <paramref name="requestId"/>
    /// </summary>
    /// <param name="result">The analysis of the document</param>
    /// <param name="requestId">The id the request gave the analysis</param>
    /// <returns>The API model</returns>
    public static M.ProfileResponse ToModel(this DocumentAnalysis result, string requestId)
    {
        Analysis analysis = result.Analysis;
        return new M.ProfileResponse(
            requestId,
            result.HeadroomDb,
            analysis.Scope.ToModel(),
            analysis.ProcessingRateHz,
            analysis.FrequencyHz,
            [.. analysis.Transfers.Select(transfer => new M.ResponseTransfer(
                transfer.InputChannel,
                transfer.OutputChannel,
                transfer.Real,
                transfer.Imaginary,
                transfer.MagnitudeDb,
                transfer.PhaseRad))],
            analysis.AnalysisHash,
            new M.AnalysisMethod(analysis.Method.Kind, analysis.Method.SoxFingerprint, analysis.Method.FrequencySampling));
    }

    #endregion
}
