// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine;

/// <summary>
/// A device profile of sox_ng2, selected with <c>--vulkan-&lt;profile&gt;</c>
/// </summary>
public enum VulkanProfile
{
    /// <summary>
    /// FP32 arithmetic
    /// </summary>
    Fast,

    /// <summary>
    /// FP64 where the device has it, double-single FP32 otherwise
    /// </summary>
    Precise,

    /// <summary>
    /// FP64 double-double; requires hardware <c>shaderFloat64</c>
    /// </summary>
    Reference,
}
