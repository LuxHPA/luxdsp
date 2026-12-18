// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxHPA.Common.Database;

/// <summary>
/// A <c>$name</c> parameter of a command
/// </summary>
/// <param name="Name">The name, with its <c>$</c></param>
/// <param name="Value">The value; <see langword="null"/> is SQL <c>NULL</c></param>
public sealed record CommandParameter(string Name, object? Value);
