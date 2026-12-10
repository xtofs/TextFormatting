namespace TextFormatting;

using System.Buffers;

/// <summary>
/// Pooled, growable <see cref="IBufferWriter{T}"/> used by <see cref="TextHandler{TUnit}"/> for aligned holes.
/// One instance is cached per thread; nested use (an aligned hole inside an aligned value) gets a fresh instance.
/// </summary>
internal sealed class ScratchWriter<TUnit> : IBufferWriter<TUnit> where TUnit : unmanaged
{
    const int INITIAL_SIZE = 256;
    const int MAX_CACHED_SIZE = 4096;

    [ThreadStatic]
    static ScratchWriter<TUnit>? t_cached;

    TUnit[] _buffer = ArrayPool<TUnit>.Shared.Rent(INITIAL_SIZE);
    int _written;

    public static ScratchWriter<TUnit> Rent()
    {
        var w = t_cached ?? new ScratchWriter<TUnit>();
        t_cached = null;
        return w;
    }

    public static void Return(ScratchWriter<TUnit> w)
    {
        w._written = 0;
        if (w._buffer.Length > MAX_CACHED_SIZE)
        {
            ArrayPool<TUnit>.Shared.Return(w._buffer);
            w._buffer = ArrayPool<TUnit>.Shared.Rent(INITIAL_SIZE);
        }

        t_cached = w;
    }

    public ReadOnlySpan<TUnit> WrittenSpan => _buffer.AsSpan(0, _written);

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _buffer.Length - _written);
        _written += count;
    }

    public Span<TUnit> GetSpan(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public Memory<TUnit> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsMemory(_written);
    }

    void Ensure(int sizeHint)
    {
        sizeHint = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written >= sizeHint) { return; }

        var bigger = ArrayPool<TUnit>.Shared.Rent(Math.Max(_buffer.Length * 2, _written + sizeHint));
        _buffer.AsSpan(0, _written).CopyTo(bigger);
        ArrayPool<TUnit>.Shared.Return(_buffer);
        _buffer = bigger;
    }
}
