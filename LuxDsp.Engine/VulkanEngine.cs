// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.Common.BaseModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace LuxDsp.Engine;

/// <summary>
/// The Vulkan device of the sox_ng2 executable, which loads Vulkan at runtime, and what its probe found
/// </summary>
public sealed class VulkanEngine
{
    #region Constants

    /// <summary>
    /// Bytes kept from the diagnostics and the stderr of a probe
    /// </summary>
    private const int ProbeOutputLimit = 256 * 1024;

    /// <summary>
    /// Start of the name of the directory each probe run writes its diagnostics to
    /// </summary>
    private const string ProbeDirectoryPrefix = ".vulkan-probe-";

    /// <summary>
    /// The modulator of sox_ng2 that runs on the device
    /// </summary>
    private const string DeviceModulatorEffect = "sdm-vulkan";

    #endregion

    #region Static fields

    /// <summary>
    /// Time a probe chain has to finish, shader compilation included
    /// </summary>
    private static readonly TimeSpan s_probeRun = TimeSpan.FromSeconds(30);

    #endregion

    #region Constructor

    /// <summary>
    /// An engine of the executable at <paramref name="path"/> that no probe has run on yet
    /// </summary>
    /// <param name="path">The sox_ng2 executable</param>
    private VulkanEngine(string path) => this.Path = path;

    #endregion

    #region Public methods

    /// <summary>
    /// Probes the device of the executable that <see cref="SoxEngine"/> verifies: the executable lists the profiles
    /// and tells whether it has the device modulator; then each profile runs a test chain whose <c>rate</c> must take
    /// the device. The probe files live in a directory of <paramref name="dataDirectory"/>, removed afterwards. A test
    /// chain that does not finish in time ends the probe: the device does not answer. An executable that does not list
    /// the profiles because the loader could not start it fails with the problem of <paramref name="verified"/>, the
    /// verification of the same executable, which names the missing library.
    /// <paramref name="cancellation"/> kills the processes that are still running.
    /// </summary>
    /// <param name="path">The sox_ng2 executable</param>
    /// <param name="dataDirectory">The directory the probe files live in</param>
    /// <param name="verified">The verification of the same executable</param>
    /// <param name="logger">The log of the runs</param>
    /// <param name="cancellation">Kills the processes that are still running</param>
    /// <returns>The engine with what the probe found</returns>
    public static async Task<VulkanEngine> ProbeAsync(string path, string dataDirectory, Task<SoxEngine> verified, ILogger logger, CancellationToken cancellation)
    {
        VulkanEngine engine = new VulkanEngine(path);
        if (!System.IO.Path.Exists(path))
            return engine.WithProfilesFailed(EngineProblem.Of("vulkan_no_executable"));

        string? help = (await SoxEngine.UsageAsync(path, ["--help"], logger, cancellation))?.Output;
        if (help is null)
            return engine.WithProfilesFailed(EngineProblem.Of("vulkan_not_started"));

        if (!Enum.GetValues<VulkanProfile>().All(profile => help.Contains(Option(profile), StringComparison.Ordinal)))
            return engine.WithProfilesFailed((await verified).LoaderProblem ?? EngineProblem.Of("vulkan_not_supported"));

        engine.DeviceModulator = SoxEngine.DescribesEffect(
            (await SoxEngine.UsageAsync(path, ["--help-effect", DeviceModulatorEffect], logger, cancellation))?.Output,
            DeviceModulatorEffect);

        List<ProfileRun> runs = new List<ProfileRun>();
        foreach (VulkanProfile profile in Enum.GetValues<VulkanProfile>())
        {
            ProfileRun run = await RunProfileAsync(path, dataDirectory, profile, logger, cancellation);
            if (run.TimedOut)
                return engine.WithProfilesFailed(EngineProblem.Of("vulkan_timeout", new ErrorParameter("seconds", s_probeRun.TotalSeconds)));

            if (engine.Device is null && run.Values?.GetValueOrDefault("device.gpu.name") is string name)
            {
                engine.Device = new VulkanDevice(
                    name,
                    run.Values.GetValueOrDefault("device.vulkan.api") ?? "",
                    run.Values.GetValueOrDefault("device.vulkan.shader_float64") == "1");
            }
            runs.Add(run);
        }
        if (engine.Device is not VulkanDevice device)
        {
            // No run reached a device: the reason of the first one is the reason of all
            ProfileRun first = runs[0];
            return engine.WithProfilesFailed(first.Values is null ? first.Failure ?? EngineProblem.Of("vulkan_test_failed") : Failure(first.Values));
        }
        engine.Profiles = runs.Select(run => CheckProfile(run, device)).ToList();
        return engine;
    }

    /// <summary>
    /// Fails with the reason when the probe did not verify <paramref name="profile"/>
    /// </summary>
    /// <param name="profile">The profile</param>
    /// <exception cref="InvalidOperationException">The profile is unavailable</exception>
    public void EnsureAvailable(VulkanProfile profile)
    {
        VulkanProfileCheck check = this.Profiles.First(item => item.Profile == profile);
        if (!check.Available)
            throw new InvalidOperationException($"the Vulkan {Name(profile)} profile is unavailable: {check.Reason}");
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The global option that selects <paramref name="profile"/>
    /// </summary>
    /// <param name="profile">The profile</param>
    /// <returns>The option, <c>--vulkan-</c> followed by the name of the profile</returns>
    internal static string Option(VulkanProfile profile) => "--vulkan-" + Name(profile);

    #endregion

    #region Private methods

    /// <summary>
    /// Whether the run of a profile used the requested profile and the device for <c>rate</c>; the check carries the
    /// reason when it did not. The reference profile takes only a device with <c>shaderFloat64</c>: its run that
    /// reached no device, on a host whose <paramref name="device"/> lacks it, found no device with it.
    /// </summary>
    /// <param name="run">The run of the profile</param>
    /// <param name="device">The device the probe found</param>
    /// <returns>The check of the profile</returns>
    private static VulkanProfileCheck CheckProfile(ProfileRun run, VulkanDevice device)
    {
        EngineProblem? reason;
        if (run.Values is null)
        {
            reason = run.Failure;
        }
        else if (run.Values.GetValueOrDefault("result.status") != "ok")
        {
            bool withoutFloat64 = run.Profile == VulkanProfile.Reference && !device.ShaderFloat64 && !run.Values.ContainsKey("device.gpu.name");
            reason = withoutFloat64
                ? EngineProblem.Of("vulkan_no_fp64") with { Detail = run.Values.GetValueOrDefault("result.message") }
                : Failure(run.Values);
        }
        else
        {
            string? effective = run.Values.GetValueOrDefault("profile.effective");
            if (effective != Name(run.Profile))
            {
                reason = EngineProblem.Of("vulkan_other_profile", new ErrorParameter("profile", effective ?? "none"));
            }
            else
            {
                bool rateOnDevice = run.Values.Any(pair =>
                    pair.Key.EndsWith(".name", StringComparison.Ordinal)
                    && pair.Value == "rate"
                    && run.Values.GetValueOrDefault(pair.Key.Substring(0, pair.Key.Length - ".name".Length) + ".backend") == "vulkan");
                reason = rateOnDevice ? null : EngineProblem.Of("vulkan_not_on_device");
            }
        }
        return new VulkanProfileCheck(run.Profile, reason is null, reason);
    }

    /// <summary>
    /// The name of <paramref name="profile"/> in the option that selects it
    /// </summary>
    /// <param name="profile">The profile</param>
    /// <returns>The name of the profile, in lowercase</returns>
    private static string Name(VulkanProfile profile) => profile.ToString().ToLowerInvariant();

    /// <summary>
    /// Why a probe run failed, from its diagnostics
    /// </summary>
    /// <param name="values">The diagnostics of the run</param>
    /// <returns>The problem, with the message of the run as detail</returns>
    private static EngineProblem Failure(Dictionary<string, string> values) =>
        EngineProblem.Of("vulkan_test_failed") with { Detail = values.GetValueOrDefault("result.message") };

    /// <summary>
    /// Runs the test chain of <paramref name="profile"/> in a fresh directory of <paramref name="dataDirectory"/>.
    /// The test chain gives its diagnostics as key-value pairs, or the error sox_ng2 printed when it wrote none.
    /// </summary>
    /// <param name="path">The sox_ng2 executable</param>
    /// <param name="dataDirectory">The directory the run directory is created in</param>
    /// <param name="profile">The profile the test chain runs under</param>
    /// <param name="logger">The log of the run</param>
    /// <param name="cancellation">Kills the process that is still running</param>
    /// <returns>The outcome of the test chain</returns>
    private static async Task<ProfileRun> RunProfileAsync(string path, string dataDirectory, VulkanProfile profile, ILogger logger, CancellationToken cancellation)
    {
        string directory = System.IO.Path.Combine(dataDirectory, ProbeDirectoryPrefix + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException)
                throw;

            return new ProfileRun(profile, null, EngineProblem.Of("vulkan_probe_failed") with { Detail = error.Message }, false);
        }
        Dictionary<string, string>? values = null;
        EngineProblem? failure = null;
        try
        {
            using Process process = new Process
            {
                StartInfo = SoxEngine.StartInfo(path,
                    ["--diagnostics", directory, Option(profile), "-n", "-n", "synth", "0.01", "sine", "1000", "rate", "96k"]),
            };
            process.Start();
            SoxLog.Started(logger, process);
            process.StandardInput.Close();
            Task output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellation);
            Task<byte[]> error = SoxEngine.ReadBoundedAsync(process.StandardError.BaseStream, ProbeOutputLimit);
            if (!await SoxEngine.WaitOrKillAsync(process, s_probeRun, cancellation))
                return new ProfileRun(profile, null, null, true);

            string stderr = await SoxEngine.ReadStderrAsync(output, error);
            if (process.ExitCode == 0)
                SoxLog.Exited(logger, process.Id, process.ExitCode, stderr.Trim());
            else
                SoxLog.Failed(logger, process.Id, process.ExitCode, stderr.Trim());
            string report = "";
            string reportPath = System.IO.Path.Combine(directory, "run.txt");
            if (File.Exists(reportPath))
            {
                await using FileStream file = File.OpenRead(reportPath);
                report = Encoding.UTF8.GetString(await SoxEngine.ReadBoundedAsync(file, ProbeOutputLimit));
            }
            values = [];
            foreach (string line in report.Split('\n'))
            {
                string[] pair = line.TrimEnd('\r').Split('=', 2);
                if (pair.Length == 2)
                    values[pair[0]] = pair[1];
            }
            if (values.Count == 0)
            {
                // Without diagnostics the error is on stderr, after "FAIL"
                values = null;
                string message = SoxEngine.FailureReason(stderr);
                failure = EngineProblem.Of("vulkan_test_failed") with { Detail = string.IsNullOrEmpty(message) ? null : message };
            }
        }
        catch (Win32Exception error)
        {
            failure = EngineProblem.Of("vulkan_probe_failed") with { Detail = error.Message };
        }
        catch (IOException error)
        {
            failure = EngineProblem.Of("vulkan_probe_failed") with { Detail = error.Message };
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception)
            {
                if (exception is not IOException && exception is not UnauthorizedAccessException)
                    throw;
                // The directory stays behind; its name is unique to this run
                logger.LogWarning("Vulkan probe directory not removed path={Path} error={Error}", directory, exception.Message);
            }
        }
        return new ProfileRun(profile, values, failure, false);
    }


    /// <summary>
    /// Every profile fails with the reason of the engine
    /// </summary>
    /// <param name="problem">The reason of the engine</param>
    /// <returns>This engine</returns>
    private VulkanEngine WithProfilesFailed(EngineProblem problem)
    {
        this.Problem = problem;
        this.Profiles = Enum.GetValues<VulkanProfile>().Select(profile => new VulkanProfileCheck(profile, false, problem)).ToList();
        return this;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The executable
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// The first step that failed: the executable, then the device, or the test chain that did not finish in time.
    /// <see langword="null"/> when a device was found; each profile then has its own result.
    /// </summary>
    public EngineProblem? Problem { get; private set; }

    /// <summary>
    /// The device sox_ng2 selected
    /// </summary>
    public VulkanDevice? Device { get; private set; }

    /// <summary>
    /// Whether each profile runs a test chain on the device
    /// </summary>
    public IReadOnlyList<VulkanProfileCheck> Profiles { get; private set; } = [];

    /// <summary>
    /// The executable exposes the device modulator
    /// </summary>
    public bool DeviceModulator { get; private set; }

    #endregion

    #region Nested classes

    /// <summary>
    /// The outcome of the test chain of one profile
    /// </summary>
    /// <param name="Profile">The profile the chain ran under</param>
    /// <param name="Values">The diagnostics the chain wrote; <see langword="null"/> when it wrote none</param>
    /// <param name="Failure">Why the chain produced no diagnostics</param>
    /// <param name="TimedOut">The chain did not finish in time</param>
    private sealed record ProfileRun(VulkanProfile Profile, Dictionary<string, string>? Values, EngineProblem? Failure, bool TimedOut);

    #endregion
}

/// <summary>
/// The device sox_ng2 selected
/// </summary>
/// <param name="Name">The device name</param>
/// <param name="ApiVersion">The Vulkan API version of the device</param>
/// <param name="ShaderFloat64">The device has hardware <c>shaderFloat64</c></param>
public sealed record VulkanDevice(string Name, string ApiVersion, bool ShaderFloat64);

/// <summary>
/// Whether a profile runs a test chain on the device, and why not
/// </summary>
/// <param name="Profile">The profile</param>
/// <param name="Available">The test chain ran on the device under this profile</param>
/// <param name="Reason">Why the profile is unavailable; <see langword="null"/> when it is available</param>
public sealed record VulkanProfileCheck(VulkanProfile Profile, bool Available, EngineProblem? Reason);
