// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The JSON of the API for the models of the interface
/// </summary>
internal static class UiJson
{
    #region Public methods

    /// <summary>
    /// The metadata of <typeparamref name="T"/> in the context of the API
    /// </summary>
    /// <typeparam name="T">A model of the API</typeparam>
    /// <returns>Its metadata</returns>
    public static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)ApiJsonContext.Default.Options.GetTypeInfo(typeof(T));

    #endregion
}
