// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Localization;
using LuxDsp.Ui.Localization;
using LuxDsp.Ui.Services;
using LuxHPA.Api;

namespace LuxDsp.Ui.Components;

/// <summary>
/// Files chosen to import into the FIR library: several WAV files become variants of one impulse; a text file goes
/// alone
/// </summary>
public sealed class ImpulseImport
{
    #region Constants

    /// <summary>
    /// The largest impulse file the server reads
    /// </summary>
    public const long MaximumFileBytes = 32 * 1024 * 1024;

    /// <summary>
    /// The longest default name of an impulse
    /// </summary>
    private const int MaximumNameLength = 128;

    #endregion

    #region Constructor

    /// <summary>
    /// Holds the files chosen
    /// </summary>
    /// <param name="files">The files chosen</param>
    public ImpulseImport(IReadOnlyList<IBrowserFile> files)
    {
        this.Files = files;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Why the files cannot be imported
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <returns>The reason, or <see langword="null"/></returns>
    public string? Error(IStringLocalizer<Strings> localizer)
    {
        IBrowserFile? invalid = this.Files.FirstOrDefault(file => file.Size == 0 || file.Size > MaximumFileBytes);
        if (invalid is not null)
            return localizer["impulses.fileInvalid", invalid.Name];

        foreach (IBrowserFile file in this.Files)
        {
            string extension = Path.GetExtension(file.Name).ToLowerInvariant();
            if (extension != ".wav" && extension != ".txt" && extension != ".csv")
                return localizer["impulses.fileType", file.Name];
        }

        if (this.Format == ImpulseFileFormat.Text && this.Files.Count > 1)
            return localizer["impulses.oneTextFile"];
        return null;
    }

    /// <summary>
    /// Creates an impulse from the first file and adds the others as variants
    /// </summary>
    /// <param name="api">The server API</param>
    /// <param name="name">The name of the impulse</param>
    /// <param name="textRate">The rate of the coefficients of a text file</param>
    /// <returns>The impulse with every variant imported</returns>
    /// <exception cref="ImpulseImportException">A file was refused; it names the file</exception>
    public async Task<FirImpulse> ImportAsync(LuxDspApi api, string name, uint? textRate)
    {
        ImpulseFileFormat format = this.Format ?? ImpulseFileFormat.Wav;
        FirImpulse? impulse = null;
        foreach (IBrowserFile file in this.Files)
        {
            try
            {
                impulse = impulse is null
                    ? await api.CreateImpulseAsync(name, await ReadAsync(file, format, textRate))
                    : await api.AddImpulseVariantAsync(impulse.Id, await ReadAsync(file, ImpulseFileFormat.Wav, null));
            }
            catch (Exception error)
            {
                if (!error.IsRequestFailure() && error is not IOException)
                    throw;
                throw new ImpulseImportException(file.Name, error);
            }
        }
        return impulse!;
    }

    /// <summary>
    /// Adds the first file as a variant of an impulse
    /// </summary>
    /// <param name="api">The server API</param>
    /// <param name="id">The impulse</param>
    /// <param name="textRate">The rate of the coefficients of a text file</param>
    /// <returns>The impulse with the new variant</returns>
    public async Task<FirImpulse> AddVariantAsync(LuxDspApi api, string id, uint? textRate)
    {
        return await api.AddImpulseVariantAsync(id, await ReadAsync(this.Files[0], this.Format ?? ImpulseFileFormat.Wav, textRate));
    }

    /// <summary>
    /// How an impulse channel is applied, in words
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="role">The role of the channel</param>
    /// <returns>The label</returns>
    public static string RoleLabel(IStringLocalizer<Strings> localizer, FirChannelRole role)
    {
        return role is FirChannelRole.Route route
            ? localizer["impulses.route", route.InputChannel, route.OutputChannel]
            : localizer["impulses.everyChannel"];
    }

    /// <summary>
    /// The message of a failed library call, prefixed with the file an import stopped at
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="error">What the call threw</param>
    /// <param name="fallback">The text when the error carries none</param>
    /// <returns>The message</returns>
    public static string LibraryError(IStringLocalizer<Strings> localizer, Exception error, string fallback)
    {
        return error is ImpulseImportException import
            ? $"{import.FileName}: {LibraryError(localizer, import.InnerException!, fallback)}"
            : localizer.ApiErrorMessage(error, fallback);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads a file whole
    /// </summary>
    /// <param name="file">The file chosen</param>
    /// <param name="format">How the server reads it</param>
    /// <param name="textRate">The rate of the coefficients of a text file</param>
    /// <returns>The file as the server takes it</returns>
    private static async Task<ImpulseFile> ReadAsync(IBrowserFile file, ImpulseFileFormat format, uint? textRate)
    {
        using MemoryStream bytes = new MemoryStream((int)file.Size);
        await using (Stream stream = file.OpenReadStream(MaximumFileBytes))
        {
            await stream.CopyToAsync(bytes);
        }
        return new ImpulseFile(file.Name, bytes.ToArray(), format, textRate);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The files chosen
    /// </summary>
    public IReadOnlyList<IBrowserFile> Files { get; }

    /// <summary>
    /// How the server reads the files: WAV when every file is WAV; absent without files
    /// </summary>
    public ImpulseFileFormat? Format
    {
        get
        {
            if (this.Files.Count == 0)
                return null;
            return this.Files.All(file => file.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) ? ImpulseFileFormat.Wav : ImpulseFileFormat.Text;
        }
    }

    /// <summary>
    /// The name of the first file without its extension, as a default impulse name; empty without files
    /// </summary>
    public string DefaultName
    {
        get
        {
            if (this.Files.Count == 0)
                return string.Empty;
            string name = Path.GetFileNameWithoutExtension(this.Files[0].Name);
            return name.Length > MaximumNameLength ? name.Substring(0, MaximumNameLength) : name;
        }
    }

    #endregion
}

/// <summary>
/// An import into the FIR library stopped at a file
/// </summary>
public sealed class ImpulseImportException : Exception
{
    #region Constructor

    /// <summary>
    /// Records the file the import stopped at
    /// </summary>
    /// <param name="fileName">The file the server refused</param>
    /// <param name="reason">What the request threw</param>
    public ImpulseImportException(string fileName, Exception reason)
        : base(fileName, reason)
    {
        this.FileName = fileName;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The file the server refused
    /// </summary>
    public string FileName { get; }

    #endregion
}
