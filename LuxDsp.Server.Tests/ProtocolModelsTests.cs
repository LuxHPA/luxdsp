using LuxDsp.Engine.Conversion;
using LuxDsp.Server.Api;
using LuxHPA.Protocol.Messages;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The declaration of a player, as the protocol carries it, in the API models
/// </summary>
public sealed class ProtocolModelsTests
{
    #region Public methods

    /// <summary>
    /// The buffer and the period the options ask the device for keep their unit
    /// </summary>
    /// <param name="bufferUnit">The unit of the buffer, or <see langword="null"/> for none</param>
    /// <param name="periodUnit">The unit of the period, or <see langword="null"/> for none</param>
    [Theory]
    [InlineData(BufferRequestUnit.Milliseconds, PeriodRequestUnit.Count)]
    [InlineData(BufferRequestUnit.Frames, PeriodRequestUnit.Frames)]
    [InlineData(null, null)]
    public void TheDeviceRequestsKeepTheirUnit(BufferRequestUnit? bufferUnit, PeriodRequestUnit? periodUnit)
    {
        PlayerInfo info = Info(
            bufferUnit is null ? null : new BufferRequest(bufferUnit.Value, 40),
            periodUnit is null ? null : new PeriodRequest(periodUnit.Value, 4));

        M.StartOptions options = info.ToModel().Options;

        Assert.Equal(
            bufferUnit switch
            {
                BufferRequestUnit.Milliseconds => new M.BufferRequest(Milliseconds: 40),
                BufferRequestUnit.Frames => new M.BufferRequest(Frames: 40),
                _ => null,
            },
            options.DeviceBuffer);
        Assert.Equal(
            periodUnit switch
            {
                PeriodRequestUnit.Count => new M.PeriodRequest(Count: 4),
                PeriodRequestUnit.Frames => new M.PeriodRequest(Frames: 4),
                _ => null,
            },
            options.DevicePeriod);
    }

    /// <summary>
    /// The version, the platform, the options and the device reach the API model in their place
    /// </summary>
    [Fact]
    public void MapsThePlayer()
    {
        M.PlayerInfo model = Info(null, null).ToModel();

        Assert.Equal(new M.PlayerVersion("1.2.3"), model.Version);
        Assert.Equal(new M.PlayerPlatform("linux", null, "aarch64", "studio"), model.Platform);
        Assert.Equal(M.DeviceAccess.Exclusive, model.Options.Access);
        Assert.Equal(M.VolumeControl.Hardware, model.Options.Volume);
        Assert.True(model.Options.FollowsLms);
        Assert.Equal(65536U, model.Options.OutputBufferBytes);
        Assert.Equal(M.OutputBackendKind.Alsa, model.Device.Backend.Kind);
        Assert.Equal("hw:0", model.Device.Id);
        Assert.Null(model.Device.Capabilities);
    }

    /// <summary>
    /// Opus reaches the API model as the format, the conversion mode and the step, and the conversion comes back the
    /// same
    /// </summary>
    [Fact]
    public void MapsOpus()
    {
        Assert.Equal(new M.AudioFormat.Opus(48_000, 2), new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 }.ToModel());
        M.PlayerConversion model = new PlayerConversion(false, new Mode.Opus(160)).ToModel();
        Assert.Equal(new M.ConversionMode.Opus(160), model.Mode);
        Assert.Equal(new Mode.Opus(160), model.ToDomain().Mode);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The declaration of a player with <paramref name="buffer"/> and <paramref name="period"/>
    /// </summary>
    /// <param name="buffer">The buffer the options ask the device for, if any</param>
    /// <param name="period">The period the options ask the device for, if any</param>
    /// <returns>The declaration</returns>
    private static PlayerInfo Info(BufferRequest? buffer, PeriodRequest? period) =>
        new PlayerInfo
        {
            Version = new PlayerVersion { Version = "1.2.3" },
            Platform = new PlayerPlatform { Os = "linux", Arch = "aarch64", HostName = "studio" },
            Options = new StartOptions
            {
                Access = DeviceAccess.Exclusive,
                Volume = VolumeControl.Hardware,
                FollowsMusicServer = true,
                OutputBufferBytes = 65536,
                DeviceBuffer = buffer,
                DevicePeriod = period,
                RateChangeDelayMs = 0,
                DsdSwitchDelayMs = 0,
            },
            Device = new DeviceInfo { Backend = OutputBackend.Alsa, Id = "hw:0" },
        };

    #endregion
}
