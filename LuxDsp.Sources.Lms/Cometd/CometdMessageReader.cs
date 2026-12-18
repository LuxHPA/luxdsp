// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms.Json;
using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Cometd;

/// <summary>
/// Reads the batches of Bayeux messages of an answer of the Cometd interface of LMS as they arrive: each batch is a
/// JSON array, and a streaming answer is a sequence of arrays with nothing between them, split anywhere by the
/// network
/// </summary>
internal sealed class CometdMessageReader : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The body of the answer
    /// </summary>
    private readonly PipeReader _pipe;

    /// <summary>
    /// The state of the scan of the batch in progress, where the last read stopped
    /// </summary>
    private JsonReaderState _state;

    /// <summary>
    /// Bytes of the batch in progress already scanned: the next read resumes there
    /// </summary>
    private long _scanned;

    /// <summary>
    /// Whether the scan of the batch in progress met its opening bracket
    /// </summary>
    private bool _started;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the batches of <paramref name="pipe"/>
    /// </summary>
    /// <param name="pipe">The body of the answer</param>
    public CometdMessageReader(PipeReader pipe)
    {
        this._pipe = pipe;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The next batch
    /// </summary>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The messages of the batch, or <see langword="null"/> at the end of the answer</returns>
    /// <exception cref="InvalidDataException">The answer is not a sequence of arrays, or ends inside one</exception>
    public async ValueTask<IReadOnlyList<CometdMessage>?> ReadAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            ReadResult read = await this._pipe.ReadAsync(cancellationToken);
            ReadOnlySequence<byte> buffer = read.Buffer;
            IReadOnlyList<CometdMessage>? messages = null;
            try
            {
                Utf8JsonReader reader = new Utf8JsonReader(buffer.Slice(this._scanned), isFinalBlock: false, this._state);
                while (messages is null && reader.Read())
                {
                    if (!this._started)
                    {
                        if (reader.TokenType != JsonTokenType.StartArray)
                            throw new InvalidDataException($"Cometd batch expected, found {reader.TokenType}");
                        this._started = true;
                    }
                    else if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == 0)
                    {
                        ReadOnlySequence<byte> batch = buffer.Slice(0, this._scanned + reader.BytesConsumed);
                        Utf8JsonReader batchReader = new Utf8JsonReader(batch);
                        messages = JsonSerializer.Deserialize(ref batchReader, LmsJsonContext.Default.IReadOnlyListCometdMessage) ?? Array.Empty<CometdMessage>();
                        this._state = default;
                        this._scanned = 0;
                        this._started = false;
                        this._pipe.AdvanceTo(batch.End);
                    }
                }
                if (messages is null)
                {
                    this._scanned += reader.BytesConsumed;
                    this._state = reader.CurrentState;
                }
            }
            catch (JsonException error)
            {
                throw new InvalidDataException("Cometd batch is not valid JSON", error);
            }
            if (messages is not null)
                return messages;

            if (read.IsCompleted)
            {
                foreach (ReadOnlyMemory<byte> segment in buffer)
                {
                    if (segment.Span.IndexOfAnyExcept(" \t\r\n"u8) >= 0)
                        throw new InvalidDataException("Cometd answer ends inside a batch");
                }
                this._pipe.AdvanceTo(buffer.End);
                return null;
            }
            this._pipe.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    /// <summary>
    /// Completes the pipe, which returns its buffers and closes the body
    /// </summary>
    /// <returns>The completion</returns>
    public ValueTask DisposeAsync()
    {
        return this._pipe.CompleteAsync();
    }

    #endregion
}
