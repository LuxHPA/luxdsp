using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Configuration;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The images of the control kept in the data directory, trimmed of the ones used least recently
/// </summary>
public sealed class ImageCacheTests : IDisposable
{
    #region Constants

    /// <summary>
    /// The size of each image: four fit under the capacity of the folder, five go past it
    /// </summary>
    private const int ImageBytes = 60 << 20;

    #endregion

    #region Fields

    /// <summary>
    /// The data directory of the test
    /// </summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"luxdsp-images-{Guid.NewGuid():N}");

    #endregion

    #region Public methods

    /// <summary>
    /// Past the capacity, the files used least recently go until the folder is back under the trimmed size; a file read
    /// counts as used
    /// </summary>
    [Fact]
    public async Task TheFilesUsedLeastRecentlyGoPastTheCapacity()
    {
        StartupConfig config = (StartupConfig)RuntimeHelpers.GetUninitializedObject(typeof(StartupConfig));
        typeof(StartupConfig).GetProperty(nameof(StartupConfig.DataDirectory))!.SetValue(config, this._directory);
        ImageCache cache = new ImageCache(config);
        IPlayerControl control = DispatchProxy.Create<IPlayerControl, ImageControl>();
        ImageControl images = (ImageControl)(object)control;

        foreach (string key in new[] { "a", "b", "c", "d" })
        {
            await cache.GetAsync("lms\nhost", control, key, 100, CancellationToken.None);
            await Task.Delay(20);
        }
        await cache.GetAsync("lms\nhost", control, "a", 100, CancellationToken.None);
        await Task.Delay(20);
        Assert.Equal(["a", "b", "c", "d"], images.Read);
        await cache.GetAsync("lms\nhost", control, "e", 100, CancellationToken.None);

        Assert.Equal(3, Directory.GetFiles(Path.Combine(this._directory, "images")).Length);
        foreach (string key in new[] { "a", "d", "e" })
        {
            ControlImage image = await cache.GetAsync("lms\nhost", control, key, 100, CancellationToken.None);
            Assert.Equal("image/png", image.ContentType);
            Assert.Equal(ImageBytes, image.Content.Length);
        }
        Assert.Equal(["a", "b", "c", "d", "e"], images.Read);
        await cache.GetAsync("lms\nhost", control, "b", 100, CancellationToken.None);
        Assert.Equal(["a", "b", "c", "d", "e", "b"], images.Read);
    }

    /// <summary>
    /// Deletes the data directory of the test
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(this._directory))
            Directory.Delete(this._directory, true);
    }

    #endregion

    #region Nested types

    /// <summary>
    /// A control that only reads images, each <see cref="ImageBytes"/> long, and records the keys it reads
    /// </summary>
    public class ImageControl : DispatchProxy
    {
        #region Protected methods

        /// <inheritdoc/>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IPlayerControl.GetImageAsync))
                throw new NotSupportedException(targetMethod?.Name);
            this.Read.Add((string)args![0]!);
            return Task.FromResult(new ControlImage(new byte[ImageBytes], "image/png"));
        }

        #endregion

        #region Properties

        /// <summary>
        /// The keys of the images read, in order
        /// </summary>
        public List<string> Read { get; } = new List<string>();

        #endregion
    }

    #endregion
}
