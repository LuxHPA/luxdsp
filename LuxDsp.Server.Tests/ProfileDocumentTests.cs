// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Profiles;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The checks of a profile document
/// </summary>
public sealed class ProfileDocumentTests
{
    #region Public methods

    /// <summary>
    /// The impulse of a convolution is given by its id as the library writes it
    /// </summary>
    /// <param name="impulse">The impulse of the element</param>
    /// <param name="accepted">Whether it is an id of the library</param>
    [Theory]
    [InlineData("3f2a9c10-7b4e-4d5a-9e8f-0a1b2c3d4e5f", true)]
    [InlineData("3F2A9C10-7B4E-4D5A-9E8F-0A1B2C3D4E5F", false)]
    [InlineData("3f2a9c107b4e4d5a9e8f0a1b2c3d4e5f", false)]
    [InlineData("{3f2a9c10-7b4e-4d5a-9e8f-0a1b2c3d4e5f}", false)]
    [InlineData("urn:uuid:3f2a9c10-7b4e-4d5a-9e8f-0a1b2c3d4e5f", false)]
    [InlineData("", false)]
    public void AnImpulseIsGivenByTheIdOfTheLibrary(string impulse, bool accepted)
    {
        ProfileDocument document = new ProfileDocument(
            ProfileDocument.FormatName, ProfileDocument.SchemaVersion, "Profile", true, 0.0, [new FirElement("fir", "", false, impulse)]);
        EngineError? error = Record.Exception(() => document.Validate(2)) as EngineError;
        Assert.Equal(accepted ? null : "invalid_profile", error?.Code);
    }

    #endregion
}
