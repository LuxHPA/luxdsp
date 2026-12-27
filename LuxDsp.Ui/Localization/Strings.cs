// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api.Presentation;

namespace LuxDsp.Ui.Localization;

/// <summary>
/// The texts of the interface, in <c>Strings.resx</c> (English) and <c>Strings.it.resx</c> (Italian): read them with
/// <c>IStringLocalizer&lt;Strings&gt;</c>, which also gives the shared ones of <see cref="PresentationTexts"/>. A key is
/// the dotted path of the text, as <c>shell.signOut</c>; a text with values takes them as composite format items,
/// <c>{0}</c> first
/// </summary>
public sealed class Strings;
