#!/usr/bin/env python3

# SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
# SPDX-License-Identifier: GPL-3.0-or-later

"""Black-box response checks: every element type, alone and in a chain, against
references computed here without SoX.

- EQ: the RBJ cookbook biquads, which SoX implements with the same closed
  formulas and exports with 17 significant digits. Only floating-point
  rounding separates the two (about 1e-14), so the tolerance is 1e-9 relative;
  a wrong shape, frequency, Q or gain moves the response by far more.
- Gain: the linear value of the dB figure, exact up to rounding (1e-12).
- Delay: the linear phase of the delay rounded to whole samples (1e-12).
- FIR: the direct DFT of the uploaded coefficients, referred to the nominal
  centre that the SoX `fir` effect compensates. The server uses an FFT whose
  bins are the returned frequencies; FFT and direct sum differ by rounding
  only (1e-9 relative).
- Biquad: the coefficients of the element, divided by a0 (1e-9 relative).
- Equalizer curve: a natural cubic spline of the knot gains over the logarithm
  of the frequency, flat beyond the first and the last knot, at zero phase:
  `firfit` designs a windowed FIR from it and compensates its delay, so the
  response follows the spline within the ripple of the window: 0.1 dB from
  twice the first knot to the last, where the default 2047 taps resolve the
  spline, and from closer to the first knot with more taps,
  and a phase of 0 up to rounding (1e-9 rad).
- Crossfeed: the bs2b filters of libbs2b (`init()` and `cross_feed_d()` in
  src/bs2b.c) evaluated at the real rate: the direct path is the high boost,
  the crossed path the low pass of the other channel, both scaled by `gain`.
  The server computes the same closed formulas, so rounding only (1e-12).
"""

from __future__ import annotations

import argparse
import cmath
import math
import os
from pathlib import Path
import tempfile
from typing import Any, Callable

from profile_api_harness import Server, check, json_body, upload_text
from lms_pipeline import fir_element, runtime_document


RATE = 48_000
GRID = {"minimum_hz": 20.0, "maximum_hz": 20_000.0, "points": 64}
SHAPES = ("peak", "low_shelf", "high_shelf", "high_pass", "low_pass", "notch", "all_pass")
STEREO_TAPS = ((1.0, 0.5, -0.25, 0.125, 0.0625), (0.5, -1.0, 0.25, 0.0, 0.0))
MATRIX_TAPS = ((1.0, 0.25, 0.0, -0.5), (0.0, 0.5, 0.25, 0.0), (0.125, 0.0, 0.0, 0.25), (0.75, -0.25, 0.5, 0.0))
Matrix = list[list[complex]]


def rbj(shape: str, frequency: float, q: float, gain_db: float | None, hz: float) -> complex:
    w0 = 2 * math.pi * frequency / RATE
    cos_w0, alpha = math.cos(w0), math.sin(w0) / (2 * q)
    a = 10 ** ((gain_db or 0.0) / 40)
    root = 2 * math.sqrt(a) * alpha
    b_coefficients, a_coefficients = {
        "peak": ((1 + alpha * a, -2 * cos_w0, 1 - alpha * a), (1 + alpha / a, -2 * cos_w0, 1 - alpha / a)),
        "low_shelf": (
            (a * ((a + 1) - (a - 1) * cos_w0 + root), 2 * a * ((a - 1) - (a + 1) * cos_w0), a * ((a + 1) - (a - 1) * cos_w0 - root)),
            ((a + 1) + (a - 1) * cos_w0 + root, -2 * ((a - 1) + (a + 1) * cos_w0), (a + 1) + (a - 1) * cos_w0 - root),
        ),
        "high_shelf": (
            (a * ((a + 1) + (a - 1) * cos_w0 + root), -2 * a * ((a - 1) + (a + 1) * cos_w0), a * ((a + 1) + (a - 1) * cos_w0 - root)),
            ((a + 1) - (a - 1) * cos_w0 + root, 2 * ((a - 1) - (a + 1) * cos_w0), (a + 1) - (a - 1) * cos_w0 - root),
        ),
        "low_pass": (((1 - cos_w0) / 2, 1 - cos_w0, (1 - cos_w0) / 2), (1 + alpha, -2 * cos_w0, 1 - alpha)),
        "high_pass": (((1 + cos_w0) / 2, -(1 + cos_w0), (1 + cos_w0) / 2), (1 + alpha, -2 * cos_w0, 1 - alpha)),
        "notch": ((1, -2 * cos_w0, 1), (1 + alpha, -2 * cos_w0, 1 - alpha)),
        "all_pass": ((1 - alpha, -2 * cos_w0, 1 + alpha), (1 + alpha, -2 * cos_w0, 1 - alpha)),
    }[shape]
    z = cmath.exp(-2j * math.pi * hz / RATE)
    return sum(c * z**k for k, c in enumerate(b_coefficients)) / sum(c * z**k for k, c in enumerate(a_coefficients))


def dft(taps: tuple[float, ...], hz: float) -> complex:
    centre = len(taps) - 1 - len(taps) // 2
    omega = 2 * math.pi * hz / RATE
    return sum(value * cmath.exp(-1j * omega * (index - centre)) for index, value in enumerate(taps))


def bs2b(cutoff_hz: float, feed_db: float, hz: float) -> tuple[complex, complex]:
    """Direct and crossed response of the bs2b crossfeed."""
    gb_lo = feed_db * -5 / 6 - 3
    gb_hi = feed_db / 6 - 3
    g_lo = 10 ** (gb_lo / 20)
    g_hi = 1 - 10 ** (gb_hi / 20)
    cutoff_hi = cutoff_hz * 2 ** ((gb_lo - 20 * math.log10(g_hi)) / 12)
    x_lo = math.exp(-2 * math.pi * cutoff_hz / RATE)
    x_hi = math.exp(-2 * math.pi * cutoff_hi / RATE)
    gain = 1 / (1 - g_hi + g_lo)
    z = cmath.exp(-2j * math.pi * hz / RATE)
    direct = (1 - g_hi * (1 - x_hi) - x_hi * z) / (1 - x_hi * z) * gain
    crossed = g_lo * (1 - x_lo) / (1 - x_lo * z) * gain
    return direct, crossed


def biquad(element: dict[str, Any], hz: float) -> complex:
    z = cmath.exp(-2j * math.pi * hz / RATE)
    b = (element["b0"], element["b1"], element["b2"])
    a = (element["a0"], element["a1"], element["a2"])
    return sum(c * z**k for k, c in enumerate(b)) / sum(c * z**k for k, c in enumerate(a))


def spline(knots: list[tuple[float, float]]) -> Callable[[float], float]:
    """The natural cubic spline of the gains over the logarithm of the frequencies, flat outside the knots."""
    xs = [math.log(max(frequency, 1.0)) for frequency, _ in knots]
    ys = [gain for _, gain in knots]
    n = len(xs)
    second = [0.0] * n
    u = [0.0] * n
    for i in range(1, n - 1):
        sig = (xs[i] - xs[i - 1]) / (xs[i + 1] - xs[i - 1])
        p = sig * second[i - 1] + 2
        second[i] = (sig - 1) / p
        u[i] = (ys[i + 1] - ys[i]) / (xs[i + 1] - xs[i]) - (ys[i] - ys[i - 1]) / (xs[i] - xs[i - 1])
        u[i] = (6 * u[i] / (xs[i + 1] - xs[i - 1]) - sig * u[i - 1]) / p
    for k in range(n - 2, -1, -1):
        second[k] = second[k] * second[k + 1] + u[k]

    def value(hz: float) -> float:
        if hz < max(knots[0][0], 1.0):
            return ys[0]
        if hz > knots[-1][0]:
            return ys[-1]
        x = math.log(hz)
        high = next(index for index in range(1, n) if xs[index] >= x)
        low = high - 1
        h = xs[high] - xs[low]
        a, b = (xs[high] - x) / h, (x - xs[low]) / h
        return a * ys[low] + b * ys[high] + ((a**3 - a) * second[low] + (b**3 - b) * second[high]) * h * h / 6
    return value


def channel_scale(selected: str | list[int], value: complex) -> Callable[[int], complex]:
    return lambda channel: value if selected == "all" or channel in selected else 1.0


def element_reference(element: dict[str, Any], impulses: dict[str, tuple[tuple[tuple[float, ...], ...], int]]) -> Callable[[float], Matrix]:
    """The 2x2 transfer matrix, indexed [output][input], of one element."""
    kind = element["type"]
    if element.get("bypass"):
        return lambda hz: [[1 + 0j, 0j], [0j, 1 + 0j]]
    if kind == "crossfeed":
        def crossfeed(hz: float) -> Matrix:
            direct, crossed = bs2b(element["cutoff_hz"], element["feed_db"], hz)
            return [[direct, crossed], [crossed, direct]]
        return crossfeed
    if kind == "eq":
        def eq(hz: float) -> Matrix:
            h = rbj(element["shape"], element["frequency_hz"], element["q"], element.get("gain_db"), hz)
            scale = channel_scale(element["channels"], h)
            return [[scale(1), 0j], [0j, scale(2)]]
        return eq
    if kind == "gain":
        scale = channel_scale(element["channels"], 10 ** (element["gain_db"] / 20))
        return lambda hz: [[scale(1), 0j], [0j, scale(2)]]
    if kind == "biquad":
        def filtered(hz: float) -> Matrix:
            scale = channel_scale(element["channels"], biquad(element, hz))
            return [[scale(1), 0j], [0j, scale(2)]]
        return filtered
    if kind == "delay":
        samples = math.floor(element["delay_ms"] / 1000 * RATE + 0.5)

        def delay(hz: float) -> Matrix:
            scale = channel_scale(element["channels"], cmath.exp(-2j * math.pi * hz * samples / RATE))
            return [[scale(1), 0j], [0j, scale(2)]]
        return delay
    taps, peak = impulses[element["impulse_id"]]
    # An early peak is delayed back onto the origin of every route.
    advance = min(peak, 0)

    def routed(channel: int, hz: float) -> complex:
        return dft(taps[channel], hz) * cmath.exp(2j * math.pi * hz * advance / RATE)

    if len(taps) == 2:
        return lambda hz: [[routed(0, hz), 0j], [0j, routed(1, hz)]]
    # File channels L→L, L→R, R→L, R→R.
    return lambda hz: [[routed(0, hz), routed(2, hz)], [routed(1, hz), routed(3, hz)]]


def multiply(left: Matrix, right: Matrix) -> Matrix:
    return [[sum(left[row][k] * right[k][column] for k in range(2)) for column in range(2)] for row in range(2)]


def compare(label: str, response: dict[str, Any], reference: Callable[[float], Matrix], tolerance: float) -> float:
    """Largest relative error of the four transfers; magnitude and phase must agree with them."""
    check(response["processing_rate_hz"] == RATE and len(response["transfers"]) == 4, (label, response))
    worst = 0.0
    for transfer in response["transfers"]:
        output, input_ = transfer["output_channel"] - 1, transfer["input_channel"] - 1
        for index, hz in enumerate(response["frequency_hz"]):
            expected = reference(hz)[output][input_]
            actual = complex(transfer["real"][index], transfer["imaginary"][index])
            error = abs(actual - expected) / max(1.0, abs(expected))
            worst = max(worst, error)
            check(error <= tolerance, (label, transfer["input_channel"], transfer["output_channel"], hz, actual, expected))
            magnitude = transfer["magnitude_db"][index]
            if abs(actual) == 0:
                check(magnitude is None, (label, hz, magnitude))
            else:
                check(abs(magnitude - 20 * math.log10(abs(actual))) < 1e-9, (label, hz, magnitude))
                check(abs(cmath.phase(actual) - transfer["phase_rad"][index]) < 1e-9, (label, hz, transfer["phase_rad"][index]))
    return worst


def complete_elements(stereo_id: str, matrix_id: str) -> list[dict[str, Any]]:
    elements: list[dict[str, Any]] = [
        {
            "type": "eq",
            "channels": "all",
            "shape": shape,
            "frequency_hz": 250.0 * (index + 1),
            "q": 0.6 + index / 10,
            **({"gain_db": 4.5 - 2 * index} if shape in ("peak", "low_shelf", "high_shelf") else {}),
        }
        for index, shape in enumerate(SHAPES)
    ]
    return elements + [
        {"type": "eq", "channels": [2], "shape": "peak", "frequency_hz": 3000.0, "q": 2.0, "gain_db": -5.0},
        fir_element(stereo_id),
        fir_element(matrix_id),
        {"type": "gain", "channels": "all", "gain_db": -6.0},
        {"type": "gain", "channels": [2], "gain_db": 0.5},
        {"type": "delay", "channels": [1], "delay_ms": 0.75},
        {"type": "crossfeed", "preset": "custom", "cutoff_hz": 900.0, "feed_db": 7.5},
        {"type": "biquad", "channels": [1], "b0": 0.9, "b1": -1.6, "b2": 0.75, "a0": 1.1, "a1": -1.5, "a2": 0.6},
        {"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 100.0, "q": 1.0, "gain_db": 12.0, "bypass": True},
    ]


def run(root: Path, binary: Path, sox: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="luxdsp-response-") as temporary:
        server = Server(root, binary, sox, Path(temporary))

        def post(document: dict[str, Any], scope: dict[str, Any], request_id: str, *, rate: int = RATE, grid: dict[str, Any] | None = GRID, cookie: str | None = None, csrf: str | None = None) -> tuple[int, dict[str, Any]]:
            body: dict[str, Any] = {"request_id": request_id, "document": document, "scope": scope, "analysis_rate_hz": rate}
            if grid is not None:
                body["grid"] = grid
            status, _, raw = server.request("POST", "/api/profiles/response", body, cookie=server.cookie if cookie is None else cookie, csrf=server.csrf if csrf is None else csrf)
            return status, json_body(raw)

        def ready(document: dict[str, Any], scope: dict[str, Any], request_id: str) -> dict[str, Any]:
            status, response = post(document, scope, request_id)
            check(status == 200 and response["request_id"] == request_id and response["scope"] == scope, (status, response))
            check(response["method"]["kind"] == "compiled_coefficients" and response["method"]["sox_fingerprint"], response)
            check(len(response["analysis_hash"]) == 64, response)
            return response

        try:
            stereo_text = "".join(f"{left} {right}\n" for left, right in zip(*STEREO_TAPS)).encode()
            matrix_text = "".join(" ".join(str(value) for value in row) + "\n" for row in zip(*MATRIX_TAPS)).encode()
            stereo = upload_text(server, "response-stereo", RATE, stereo_text)
            matrix = upload_text(server, "response-matrix", RATE, matrix_text)
            impulses = {
                stereo["id"]: (STEREO_TAPS, stereo["variants"][0]["peak_offset_samples"]),
                matrix["id"]: (MATRIX_TAPS, matrix["variants"][0]["peak_offset_samples"]),
            }
            elements = complete_elements(stereo["id"], matrix["id"])
            document = {**runtime_document(elements, "Response"), "headroom_db": -3.0}

            # Authentication and CSRF.
            status, response = post(document, {"kind": "chain"}, "auth", cookie="", csrf="")
            check(status == 401 and response["error"]["code"] == "unauthorized", response)
            status, response = post(document, {"kind": "chain"}, "csrf", csrf="wrong")
            check(status == 403 and response["error"]["code"] == "forbidden", response)

            # Every element alone, through the element scope of the full document.
            errors: dict[str, float] = {}
            for element in document["elements"]:
                label = element["type"] + ("-" + element["shape"] if element["type"] == "eq" else "") + (f"-{element.get('channels')}" if element["type"] in ("eq", "gain", "delay", "biquad") else "")
                if element["type"] == "fir":
                    label += f"-{len(impulses[element['impulse_id']][0])}ch"
                if element["bypass"]:
                    label += "-bypassed"
                response = ready(document, {"kind": "element", "element_id": element["id"]}, f"element-{element['id']}")
                tolerance = 1e-9 if element["type"] in ("eq", "fir", "biquad") and not element["bypass"] else 1e-12
                errors[label] = compare(label, response, element_reference(element, impulses), tolerance)

            # The chain is the ordered product of headroom and elements.
            def chain(hz: float) -> Matrix:
                headroom = 10 ** (document["headroom_db"] / 20)
                total: Matrix = [[headroom + 0j, 0j], [0j, headroom + 0j]]
                for element in document["elements"]:
                    total = multiply(element_reference(element, impulses)(hz), total)
                return total
            errors["chain"] = compare("chain", ready(document, {"kind": "chain"}, "chain"), chain, 1e-9)

            # The equalizer curve follows the spline of its knots on every channel, at zero phase.
            knots = [(100.0, 0.0), (400.0, -4.0), (2_000.0, 3.0), (8_000.0, -2.0), (16_000.0, 1.0)]
            target = spline(knots)
            # The taps resolve about 23 Hz at 48 kHz by default, and 3 Hz with 16383: the spline bends faster than the
            # first just above the first knot.
            for taps, first_hz in ((None, 2 * knots[0][0]), (16_383, 1.1 * knots[0][0])):
                element: dict[str, Any] = {"type": "firfit", "knots": [{"frequency_hz": hz, "gain_db": gain} for hz, gain in knots]}
                if taps is not None:
                    element["taps"] = taps
                response = ready(runtime_document([element], "Curve"), {"kind": "chain"}, f"curve-{taps}")
                worst_db = worst_phase = 0.0
                for transfer in response["transfers"]:
                    if transfer["input_channel"] != transfer["output_channel"]:
                        check(all(abs(complex(re, im)) < 1e-12 for re, im in zip(transfer["real"], transfer["imaginary"])), transfer)
                        continue
                    for index, hz in enumerate(response["frequency_hz"]):
                        if first_hz <= hz <= knots[-1][0]:
                            worst_db = max(worst_db, abs(transfer["magnitude_db"][index] - target(hz)))
                            worst_phase = max(worst_phase, abs(transfer["phase_rad"][index]))
                check(worst_db <= 0.1 and worst_phase <= 1e-9, (taps, worst_db, worst_phase))
                errors[f"firfit {taps or 'default'} (dB, rad)"] = max(worst_db, worst_phase)

            # A 0 dB peak is a SoX null effect: still a finite, flat response.
            unity = runtime_document([{"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 1000.0, "q": 1.0, "gain_db": 0.0}], "Unity")
            compare("unity-eq", ready(unity, {"kind": "chain"}, "unity-eq"), lambda hz: [[1 + 0j, 0j], [0j, 1 + 0j]], 1e-12)
            # A band at or above Nyquist is left out of the chain.
            above = runtime_document([{"type": "eq", "channels": "all", "shape": "peak", "frequency_hz": 25000.0, "q": 1.0, "gain_db": 6.0}], "Above")
            compare("above-nyquist", ready(above, {"kind": "chain"}, "above-nyquist"), lambda hz: [[1 + 0j, 0j], [0j, 1 + 0j]], 1e-12)

            # The variant is chosen at the exact analysis rate.
            status, response = post(document, {"kind": "chain"}, "missing-variant", rate=44_100, grid=None)
            check(status == 422 and response["error"]["code"] == "fir_variant_missing", response)

            # Element scope, grid and request bounds.
            status, response = post(document, {"kind": "element", "element_id": "absent"}, "absent")
            check(status == 404, (status, response))
            status, response = post(document, {"kind": "chain"}, "bad-grid", grid={"minimum_hz": 0.0, "maximum_hz": 20000.0, "points": 16})
            check(status == 422 and response["error"]["code"] == "response_analysis_failed", response)
            status, response = post(document, {"kind": "chain"}, "x" * 129)
            check(status == 400 and response["error"]["code"] == "invalid_request", response)
            status, response = post(unity, {"kind": "chain"}, "low-rate", rate=32_000, grid=None)
            check(status == 200 and response["processing_rate_hz"] == 32_000 and max(response["frequency_hz"]) <= 16_000.0, response)

            # Changing only the referenced impulse changes the analysis identity.
            alternate = upload_text(server, "response-alternate", RATE, b"2 2\n")
            first = ready(runtime_document([fir_element(stereo["id"])], "A"), {"kind": "chain"}, "identity-a")
            second = ready(runtime_document([fir_element(alternate["id"])], "A"), {"kind": "chain"}, "identity-b")
            check(first["analysis_hash"] != second["analysis_hash"], (first["analysis_hash"], second["analysis_hash"]))

            for label, error in errors.items():
                print(f"  {label}: max relative error {error:.2e}")
            print("profile_response: PASS")
        finally:
            server.stop()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cwd", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--server", type=Path, required=True)
    parser.add_argument("--sox", type=Path, required=True)
    args = parser.parse_args()
    check(args.server.is_file() and os.access(args.server, os.X_OK), args.server)
    check(args.sox.is_file() and os.access(args.sox, os.X_OK), args.sox)
    run(args.cwd.resolve(), args.server.resolve(), args.sox.resolve())


if __name__ == "__main__":
    main()
