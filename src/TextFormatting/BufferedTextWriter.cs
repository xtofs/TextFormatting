namespace TextFormatting;

using System.Buffers;

/// <summary>
/// Buffers chars from an <see cref="IBufferWriter{T}"/> producer and forwards them to a
/// <see cref="TextWriter"/> in large blocks. Does not own (flush or dispose) the inner writer.
/// </summary>
public sealed class BufferedTextWriter(TextWriter writer, int initialSize = 2048) : IBufferWriter<char>, IDisposable
{
    char[] _buffer = ArrayPool<char>.Shared.Rent(initialSize);
    int _written;

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _buffer.Length - _written);
        _written += count;
    }

    public Span<char> GetSpan(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public Memory<char> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsMemory(_written);
    }

    void Ensure(int sizeHint)
    {
        ObjectDisposedException.ThrowIf(_buffer.Length == 0, this);
        sizeHint = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written >= sizeHint) { return; }

        Flush();
        if (_buffer.Length < sizeHint)
        {
            ArrayPool<char>.Shared.Return(_buffer);
            _buffer = ArrayPool<char>.Shared.Rent(sizeHint);
        }
    }

    /// <summary>Writes buffered chars to the inner writer (does not flush the inner writer).</summary>
    public void Flush()
    {
        if (_written == 0) { return; }
        // Write(char[], int, int) rather than Write(ReadOnlySpan<char>): the base TextWriter
        // implementation of the span overload rents and copies.
        writer.Write(_buffer, 0, _written);
        _written = 0;
    }

    public void Dispose()
    {
        if (_buffer.Length == 0) { return; }
        Flush();
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = [];
    }
}
