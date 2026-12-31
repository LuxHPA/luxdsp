// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Converters;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Text;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The output configuration of a player with what it can be set to and what keeps it from playing
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="State">Who configures the player and where its configuration stands</param>
/// <param name="Reason">Why the player is <see cref="PlayerState.ToConfigure"/></param>
/// <param name="Name">The name LuxDSP gave the player, or the one of the draft</param>
/// <param name="Config">The saved configuration, or the draft</param>
/// <param name="DeviceName">
/// The name the saved device had when it was saved, which names it while the player does not list it, whatever device
/// the draft chooses; <see langword="null"/> for the default device of the system
/// </param>
/// <param name="Connected">The list, the choices and the checks need the player connected</param>
/// <param name="Devices">The devices the player lists; <see langword="null"/> when it is not connected or configures itself</param>
/// <param name="Choices">What the configuration can be set to; <see langword="null"/> as <paramref name="Devices"/></param>
/// <param name="Issues">Why the configuration does not play</param>
public sealed record OutputView(
    string PlayerId,
    PlayerState State,
    StateReason? Reason,
    string? Name,
    OutputConfig? Config,
    string? DeviceName,
    bool Connected,
    IReadOnlyList<ListedDevice>? Devices,
    OutputChoices? Choices,
    List<OutputIssue> Issues);

/// <summary>
/// What the output configuration of a player can be set to, from its device list, the read of the chosen device and
/// its platform
/// </summary>
/// <param name="Devices">The default device of the system of each backend of the player, then the listed devices</param>
/// <param name="Volumes">The volume controls</param>
/// <param name="Mixers">The controls of the hardware volume of the chosen device</param>
/// <param name="Dsd">The DSD outputs of the chosen device</param>
/// <param name="Exclusive">The chosen device takes exclusive access</param>
/// <param name="RatesHz">The PCM rates of the chosen device, ascending</param>
/// <param name="Advanced">The advanced fields the backend of the chosen device takes</param>
public sealed record OutputChoices(
    List<DeviceRef> Devices,
    List<VolumeControl> Volumes,
    IReadOnlyList<MixerChoice> Mixers,
    List<DsdChoice> Dsd,
    bool Exclusive,
    List<uint> RatesHz,
    List<OutputField> Advanced);

/// <summary>
/// Why an output configuration cannot play
/// </summary>
/// <param name="Code">What is wrong</param>
/// <param name="Field">The field involved</param>
public sealed record OutputIssue(OutputIssueCode Code, OutputField Field);

/// <summary>
/// What keeps an output configuration from playing
/// </summary>
public enum OutputIssueCode
{
    /// <summary>
    /// Hardware volume on ALSA or ASIO without a control
    /// </summary>
    MixerMissing,

    /// <summary>
    /// DSD on WASAPI without exclusive access
    /// </summary>
    DsdNeedsExclusive,

    /// <summary>
    /// 24 bits in 32 on WASAPI without exclusive access
    /// </summary>
    SampleNeedsExclusive,

    /// <summary>
    /// The device has no hardware volume
    /// </summary>
    HardwareVolumeUnavailable,

    /// <summary>
    /// The device is not in the list of the player
    /// </summary>
    DeviceNotOffered,

    /// <summary>
    /// DSD with software volume, which cannot scale a bitstream
    /// </summary>
    DsdWithSoftwareVolume,

    /// <summary>
    /// A highest rate and a list of rates together
    /// </summary>
    MaxRateWithRates,

    /// <summary>
    /// The player could not open the device to read it
    /// </summary>
    DeviceUnreadable,
}

/// <summary>
/// A field of an <see cref="OutputConfig"/>
/// </summary>
public enum OutputField
{
    /// <summary>
    /// <see cref="OutputConfig.Device"/>
    /// </summary>
    Device,

    /// <summary>
    /// <see cref="OutputConfig.Volume"/>
    /// </summary>
    Volume,

    /// <summary>
    /// <see cref="OutputConfig.Mixer"/>
    /// </summary>
    Mixer,

    /// <summary>
    /// <see cref="OutputConfig.Dsd"/>
    /// </summary>
    Dsd,

    /// <summary>
    /// <see cref="OutputConfig.Access"/>
    /// </summary>
    Access,

    /// <summary>
    /// <see cref="OutputConfig.MaxRateHz"/>
    /// </summary>
    MaxRateHz,

    /// <summary>
    /// <see cref="OutputConfig.RatesHz"/>
    /// </summary>
    RatesHz,

    /// <summary>
    /// <see cref="OutputConfig.OutputBufferKib"/>
    /// </summary>
    OutputBufferKib,

    /// <summary>
    /// <see cref="OutputConfig.DeviceBuffer"/>
    /// </summary>
    DeviceBuffer,

    /// <summary>
    /// <see cref="OutputConfig.DevicePeriod"/>
    /// </summary>
    DevicePeriod,

    /// <summary>
    /// <see cref="OutputConfig.PcmSample"/>
    /// </summary>
    PcmSample,

    /// <summary>
    /// <see cref="OutputConfig.Io"/>
    /// </summary>
    Io,

    /// <summary>
    /// <see cref="OutputConfig.AlsaDoubleOpen"/>
    /// </summary>
    AlsaDoubleOpen,

    /// <summary>
    /// <see cref="OutputConfig.AlsaPcmBridge"/>
    /// </summary>
    AlsaPcmBridge,

    /// <summary>
    /// <see cref="OutputConfig.RealtimePriority"/>
    /// </summary>
    RealtimePriority,

    /// <summary>
    /// <see cref="OutputConfig.RateChangeDelayMs"/>
    /// </summary>
    RateChangeDelayMs,

    /// <summary>
    /// <see cref="OutputConfig.DsdSwitchDelayMs"/>
    /// </summary>
    DsdSwitchDelayMs,

    /// <summary>
    /// <see cref="OutputConfig.IdleCloseSeconds"/>
    /// </summary>
    IdleCloseSeconds,
}

/// <summary>
/// The output configuration of each player LuxDSP configures: read with the devices of the player, checked against
/// them, and sent to the player, which applies it, then saved
/// </summary>
public sealed partial class OutputConfigChecks
{
    #region Static fields

    /// <summary>
    /// The DSD outputs each backend takes
    /// </summary>
    private static readonly Dictionary<OutputBackendKind, DsdChoice[]> s_backendDsd = new Dictionary<OutputBackendKind, DsdChoice[]>
    {
        [OutputBackendKind.Alsa] = Enum.GetValues<DsdChoice>(),
        [OutputBackendKind.Wasapi] = [DsdChoice.Dop, DsdChoice.Dop24],
        [OutputBackendKind.Asio] = [DsdChoice.Dop, DsdChoice.Native],
        [OutputBackendKind.CoreAudio] = [DsdChoice.Dop],
        [OutputBackendKind.Oss] = [DsdChoice.Dop],
    };

    /// <summary>
    /// The native DSD outputs in a word of their own, with the word
    /// </summary>
    private static readonly Dictionary<DsdChoice, DsdWord> s_dsdWords = new Dictionary<DsdChoice, DsdWord>
    {
        [DsdChoice.U8] = DsdWord.U8,
        [DsdChoice.U16le] = DsdWord.U16Le,
        [DsdChoice.U16be] = DsdWord.U16Be,
        [DsdChoice.U32le] = DsdWord.U32Le,
        [DsdChoice.U32be] = DsdWord.U32Be,
    };

    /// <summary>
    /// The advanced fields every backend takes
    /// </summary>
    private static readonly OutputField[] s_commonAdvanced =
        [OutputField.RatesHz, OutputField.OutputBufferKib, OutputField.RateChangeDelayMs, OutputField.DsdSwitchDelayMs, OutputField.IdleCloseSeconds];

    /// <summary>
    /// The advanced fields of each backend beyond the common ones
    /// </summary>
    private static readonly Dictionary<OutputBackendKind, OutputField[]> s_backendAdvanced = new Dictionary<OutputBackendKind, OutputField[]>
    {
        [OutputBackendKind.Alsa] =
        [
            OutputField.DeviceBuffer, OutputField.DevicePeriod, OutputField.PcmSample, OutputField.Io, OutputField.AlsaDoubleOpen,
            OutputField.AlsaPcmBridge,
        ],
        [OutputBackendKind.Oss] = [OutputField.DeviceBuffer, OutputField.PcmSample],
        [OutputBackendKind.Wasapi] = [OutputField.DeviceBuffer, OutputField.PcmSample],
        [OutputBackendKind.Asio] = [OutputField.DeviceBuffer],
        [OutputBackendKind.CoreAudio] = [],
    };

    #endregion

    #region Fields

    /// <summary>
    /// The registry of the players and their saved settings
    /// </summary>
    private readonly PlayerRegistry _players;

    /// <summary>
    /// The log of the failures
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the checks
    /// </summary>
    /// <param name="players">The registry of the players and their saved settings</param>
    /// <param name="logger">The log of the failures</param>
    public OutputConfigChecks(PlayerRegistry players, ILogger logger)
    {
        this._players = players;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The saved output configuration of a player. A connected player LuxDSP configures gives its devices afresh and
    /// reads its saved device, for the choices and the issues
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The view of the saved configuration</returns>
    /// <exception cref="EngineError"><c>not_found</c>, a failed request to the player, or an internal error</exception>
    public async Task<OutputView> ViewAsync(string playerId, CancellationToken cancellation)
    {
        OutputContext context = await this.ContextAsync(playerId, cancellation);
        // A player that configures itself shows only its state; its conversion is the one of the conversion routes
        if (context.State == PlayerState.SelfConfigured)
            return new OutputView(playerId, context.State, null, null, null, null, context.Connected, null, null, []);
        if (!context.Connected)
            return new OutputView(playerId, context.State, context.Reason, context.Name, context.Output?.Config, context.Output?.DeviceName, false, null, null, []);
        return await this.EvaluateAsync(playerId, context, context.Name, context.Output?.Config, true, cancellation);
    }

    /// <summary>
    /// The choices and the issues of a draft, without saving it; a device other than the one read last, or whose last
    /// read failed, is read
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name of the draft</param>
    /// <param name="config">The configuration of the draft</param>
    /// <param name="cancellation">Cancels the check</param>
    /// <returns>The view of the draft</returns>
    /// <exception cref="EngineError">
    /// <c>not_found</c>, <c>not_configurable</c>, <c>player_disconnected</c>, a failed request to the player, or an
    /// internal error
    /// </exception>
    public async Task<OutputView> CheckAsync(string playerId, string name, OutputConfig config, CancellationToken cancellation)
    {
        OutputContext context = await this.ConfigurableContextAsync(playerId, cancellation);
        return await this.EvaluateAsync(playerId, context, name, config, false, cancellation);
    }

    /// <summary>
    /// Saves the name and the output configuration of a player. A changed configuration goes to the player first and is
    /// saved once the player applies it, or keeps it while its device is missing; a changed name alone is saved at once
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name</param>
    /// <param name="config">The configuration</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <returns>The view of the saved configuration</returns>
    /// <exception cref="EngineError">
    /// <c>invalid_request</c> for a name out of bounds, <c>not_found</c>, <c>not_configurable</c>,
    /// <c>player_disconnected</c>, <c>invalid_output_config</c> with the codes of the issues,
    /// <c>output_config_rejected</c> with the code and the message of the player, a failed request to the player, or an
    /// internal error
    /// </exception>
    public async Task<OutputView> SaveAsync(string playerId, string name, OutputConfig config, CancellationToken cancellation)
    {
        if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > ProtocolLimits.MaxInfoText || name.Any(char.IsControl))
            throw EngineError.BadRequest(new ErrorParameter("field", "name"));
        OutputContext context = await this.ConfigurableContextAsync(playerId, cancellation);
        config = Canonical(config);
        OutputView draft = await this.EvaluateAsync(playerId, context, name, config, false, cancellation);
        try
        {
            if (context.Output is SavedOutput saved && saved.Config == config)
            {
                await this._players.RenameAsync(playerId, name, saved, cancellation);
                return draft;
            }
            if (draft.Issues.Count > 0)
            {
                throw EngineError.Unprocessable(
                    "invalid_output_config",
                    new ErrorParameter("issues", string.Join(',', draft.Issues.Select(issue => SnakeCaseEnumConverter<OutputIssueCode>.Name(issue.Code)))));
            }
            ListedDevice? listed = Listed(draft.Devices!, config.Device);
            string? deviceName = listed?.Backend == OutputBackend.Alsa ? listed.Description ?? listed.Name : listed?.Name;
            ControlMessage.OutputConfigApplied answer =
                await this._players.ApplyOutputAsync(playerId, name, new SavedOutput(config, deviceName), cancellation);
            if (answer.Result == ConfigResult.Rejected)
            {
                throw EngineError.Unprocessable(
                    "output_config_rejected",
                    new ErrorParameter("code", SnakeCaseEnumConverter<ConfigError>.Name(answer.Code!.Value)),
                    new ErrorParameter("message", answer.Message!));
            }
        }
        catch (Exception error) when (error is SqliteException or InvalidOperationException)
        {
            LogSaveFailed(this._logger, error.Message);
            throw EngineError.Internal();
        }
        // The player may be opening its output on a new session: the view is the one of the draft, with the state the
        // answer left
        OutputContext applied = await this.ContextAsync(playerId, cancellation);
        return draft with { State = applied.State, Reason = applied.Reason, DeviceName = applied.Output?.DeviceName };
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The output context of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved configuration of the player and the state of its session</returns>
    /// <exception cref="EngineError"><c>not_found</c>, or an internal error when the database fails</exception>
    private async Task<OutputContext> ContextAsync(string playerId, CancellationToken cancellation)
    {
        OutputContext? context;
        try
        {
            context = await this._players.OutputContextAsync(playerId, cancellation);
        }
        catch (SqliteException error)
        {
            LogContextFailed(this._logger, error.Message);
            throw EngineError.Internal();
        }
        return context ?? throw EngineError.NotFound("player");
    }

    /// <summary>
    /// Like <see cref="ContextAsync"/>, failing for a player that configures itself or is not connected
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved configuration of the player and the state of its session</returns>
    /// <exception cref="EngineError"><c>not_found</c>, <c>not_configurable</c>, <c>player_disconnected</c>, or an internal error</exception>
    private async Task<OutputContext> ConfigurableContextAsync(string playerId, CancellationToken cancellation)
    {
        OutputContext context = await this.ContextAsync(playerId, cancellation);
        if (context.State == PlayerState.SelfConfigured)
            throw EngineError.Conflict("not_configurable");
        if (!context.Connected)
            throw EngineError.Conflict("player_disconnected");
        return context;
    }

    /// <summary>
    /// The view of <paramref name="config"/> on a connected player: the devices it lists, the read of the device of
    /// the configuration, the choices and the issues. The standard output of the tests skips the list and the read
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="context">The saved configuration of the player and the state of its session</param>
    /// <param name="name">The name of the view</param>
    /// <param name="config">The configuration; <see langword="null"/> for a player to activate</param>
    /// <param name="fresh">The player lists its devices and reads the device again, in place of the last answers</param>
    /// <param name="cancellation">Cancels the requests</param>
    /// <returns>The view</returns>
    /// <exception cref="EngineError">A failed request to the player</exception>
    private async Task<OutputView> EvaluateAsync(
        string playerId,
        OutputContext context,
        string? name,
        OutputConfig? config,
        bool fresh,
        CancellationToken cancellation)
    {
        ControlMessage.Devices devices = !fresh && context.Devices is not null
            ? context.Devices
            : await this._players.RequestAsync<ControlMessage.Devices>(
                playerId,
                (session, request) => new ControlMessage.ListDevices { Session = session, RequestId = request },
                cancellation);
        ControlMessage.DeviceQueried? read = null;
        if (config is not null && config.Device.Backend != OutputBackend.Stdout)
        {
            // A read that failed says nothing of the device now: the program that held it may have left it
            read = !fresh && context.Read is { Error: null } && context.Read.Device == config.Device
                ? context.Read
                : await this._players.RequestAsync<ControlMessage.DeviceQueried>(
                    playerId,
                    (session, request) => new ControlMessage.QueryDevice { Session = session, RequestId = request, Device = config.Device },
                    cancellation);
        }
        List<DeviceRef> refs =
        [
            // An ASIO driver is a device of its own: the backend has no default device of the system
            .. devices.Backends.Where(backend => backend.Kind != OutputBackendKind.Asio).Select(backend => new DeviceRef { Backend = backend }),
            .. devices.Listed.Select(device => new DeviceRef { Backend = device.Backend, Id = device.Id }),
        ];
        OutputChoices choices;
        List<OutputIssue> issues = new List<OutputIssue>();
        if (config is null)
        {
            choices = new OutputChoices(refs, [VolumeControl.Software, VolumeControl.Fixed], [], [], false, [], []);
        }
        else
        {
            OutputBackendKind kind = config.Device.Backend.Kind;
            bool stdout = kind == OutputBackendKind.Stdout;
            ListedDevice? listed = Listed(devices.Listed, config.Device);
            IReadOnlyList<MixerChoice> mixers = listed?.Mixers ?? (IReadOnlyList<MixerChoice>)[];
            bool hardware = read?.HardwareVolume == true || (kind is OutputBackendKind.Alsa or OutputBackendKind.Asio && mixers.Count > 0);
            DeviceCapabilities? device = read?.Capabilities;
            List<DsdChoice> dsd = [];
            bool exclusive = false;
            List<uint> rates = [];
            List<OutputField> advanced = [];
            if (kind == OutputBackendKind.External)
            {
                // LuxDSP saves the configuration of the backends a player has itself
                issues.Add(new OutputIssue(OutputIssueCode.DeviceNotOffered, OutputField.Device));
            }
            else if (!stdout)
            {
                if (device is not null)
                {
                    // Shared access takes the entries of shared access and those of any access; exclusive takes all
                    bool exclusiveDraft = config.Access == DeviceAccess.Exclusive;
                    PcmSupport[] pcmFit = [.. device.Pcm.Where(pcm => exclusiveDraft || pcm.Access != DeviceAccess.Exclusive)];
                    NativeDsdSupport[] nativeFit = [.. device.NativeDsd.Where(native => exclusiveDraft || native.Access != DeviceAccess.Exclusive)];
                    bool dopFits = device.Dop.Any(dop => exclusiveDraft || dop.Access != DeviceAccess.Exclusive);
                    dsd = [.. s_backendDsd[kind].Where(choice => choice switch
                    {
                        DsdChoice.Dop or DsdChoice.Dop24 or DsdChoice.Dop24_3 => dopFits,
                        DsdChoice.Native => nativeFit.Length > 0,
                        _ => nativeFit.Any(native => native.Word == s_dsdWords[choice]),
                    })];
                    exclusive = kind != OutputBackendKind.Asio
                                && (device.Pcm.Any(pcm => pcm.Access == DeviceAccess.Exclusive)
                                    || device.NativeDsd.Any(native => native.Access == DeviceAccess.Exclusive)
                                    || device.Dop.Any(dop => dop.Access == DeviceAccess.Exclusive));
                    rates = [.. pcmFit.SelectMany(pcm => pcm.RatesHz).Distinct().Order()];
                }
                advanced = [.. s_commonAdvanced, .. s_backendAdvanced[kind]];
                if (kind == OutputBackendKind.Alsa && context.Os == "linux")
                    advanced.Add(OutputField.RealtimePriority);
                if ((config.Device.Id is null && !refs.Contains(config.Device)) || (config.Device.Id is not null && listed is null))
                    issues.Add(new OutputIssue(OutputIssueCode.DeviceNotOffered, OutputField.Device));
                else if (read?.Error is not null)
                    issues.Add(new OutputIssue(OutputIssueCode.DeviceUnreadable, OutputField.Device));
            }
            choices = new OutputChoices(
                refs,
                hardware ? [VolumeControl.Software, VolumeControl.Hardware, VolumeControl.Fixed] : [VolumeControl.Software, VolumeControl.Fixed],
                mixers,
                dsd,
                exclusive,
                rates,
                advanced);
            if (config.Volume == VolumeControl.Hardware && !hardware)
                issues.Add(new OutputIssue(OutputIssueCode.HardwareVolumeUnavailable, OutputField.Volume));
            else if (config.Volume == VolumeControl.Hardware && kind is OutputBackendKind.Alsa or OutputBackendKind.Asio && config.Mixer is null)
                issues.Add(new OutputIssue(OutputIssueCode.MixerMissing, OutputField.Mixer));
            if (config.Dsd is not null && config.Volume == VolumeControl.Software)
                issues.Add(new OutputIssue(OutputIssueCode.DsdWithSoftwareVolume, OutputField.Dsd));
            if (kind == OutputBackendKind.Wasapi && config.Dsd is not null && config.Access != DeviceAccess.Exclusive)
                issues.Add(new OutputIssue(OutputIssueCode.DsdNeedsExclusive, OutputField.Access));
            if (kind == OutputBackendKind.Wasapi
                && config.PcmSample == DeviceSample.S24In32Le
                && config.Access != DeviceAccess.Exclusive)
                issues.Add(new OutputIssue(OutputIssueCode.SampleNeedsExclusive, OutputField.Access));
            if (config.MaxRateHz is not null && config.RatesHz is not null)
                issues.Add(new OutputIssue(OutputIssueCode.MaxRateWithRates, OutputField.RatesHz));
        }
        return new OutputView(playerId, context.State, context.Reason, name, config, context.Output?.DeviceName, true, devices.Listed, choices, issues);
    }

    /// <summary>
    /// <paramref name="config"/> as it is saved: each rate once, from the lowest, and the transfer the device chooses
    /// as the absence of one
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <returns>The configuration to compare, send and save</returns>
    private static OutputConfig Canonical(OutputConfig config) => config with
    {
        RatesHz = config.RatesHz is { } rates ? ValueList.Create<uint>([.. rates.Distinct().Order()]) : null,
        Io = config.Io == OutputIo.Auto ? null : config.Io,
    };

    /// <summary>
    /// The device of <paramref name="devices"/> that <paramref name="device"/> names; <see langword="null"/> for the
    /// default device of the system and for a device the player does not list
    /// </summary>
    /// <param name="devices">The devices of the player</param>
    /// <param name="device">The device</param>
    /// <returns>The listed device; <see langword="null"/> when the player does not list it</returns>
    private static ListedDevice? Listed(IReadOnlyList<ListedDevice> devices, DeviceRef device) =>
        devices.FirstOrDefault(listed => listed.Backend == device.Backend && listed.Id == device.Id);

    /// <summary>
    /// Logs that the output configuration of a player could not be read
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "player output configuration could not be read error={Error}")]
    private static partial void LogContextFailed(ILogger logger, string error);

    /// <summary>
    /// Logs that the output configuration of a player could not be saved
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "player output configuration could not be saved error={Error}")]
    private static partial void LogSaveFailed(ILogger logger, string error);

    #endregion
}
