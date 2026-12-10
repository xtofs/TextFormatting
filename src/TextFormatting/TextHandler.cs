namespace TextFormatting;

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

[InterpolatedStringHandler]
#pragma warning disable CS9113 // Parameter is unread.
public readonly ref struct TextHandler<TUnit>(int literalLength, int formattedCount, IBufferWriter<TUnit> w) where TUnit : unmanaged
#pragma warning restore CS9113 // Parameter is unread.
{
    // Upper bound for the TryFormat retry loops; a type that keeps returning false would otherwise grow forever.
    const int MAX_FORMAT_LENGTH = 1 << 20;

    readonly IBufferWriter<TUnit> _w = w;

    public void AppendLiteral(string s) => Append(s.AsSpan());

    // Same overload set as DefaultInterpolatedStringHandler: an exact one-argument overload for string and span,
    // and generic overloads without optional parameters. Optional parameters on the generic overloads make
    // `{someString}` ambiguous (CS0121). The format is ignored for strings and spans, as in the BCL.
    public void AppendFormatted(ReadOnlySpan<char> s) => Append(s);

    public void AppendFormatted(ReadOnlySpan<char> s, int alignment = 0, string? format = null)
    {
        int pad = Math.Abs(alignment) - s.Length;
        if (alignment > 0) { Pad(pad); }
        Append(s);
        if (alignment < 0) { Pad(pad); }
    }

    public void AppendFormatted(string? s) => Append(s.AsSpan());

    public void AppendFormatted(string? s, int alignment = 0, string? format = null)
        => AppendFormatted(s.AsSpan(), alignment, format);

    /// <summary>
    /// <c>{value,alignment[:format]}</c>. The width is measured in UTF-16 chars for both encodings,
    /// so char and byte output pad identically (as string.Format would).
    /// The value is formatted into a per-thread scratch buffer first, since the padding of a
    /// right-aligned value has to be written before it.
    /// </summary>
    public void AppendFormatted<T>(T value, int alignment) => AppendFormatted(value, alignment, null);

    /// <inheritdoc cref="AppendFormatted{T}(T, int)"/>
    public void AppendFormatted<T>(T value, int alignment, string? format)
    {
        if (alignment == 0)
        {
            AppendCore(value, format);
            return;
        }

        var scratch = ScratchWriter<TUnit>.Rent();
        try
        {
            new TextHandler<TUnit>(0, 0, scratch).AppendCore(value, format);
            var written = scratch.WrittenSpan;
            int width = typeof(TUnit) == typeof(char)
                ? written.Length
                : Encoding.UTF8.GetCharCount(MemoryMarshal.Cast<TUnit, byte>(written));
            int pad = Math.Abs(alignment) - width;

            if (alignment > 0) { Pad(pad); }
            written.CopyTo(_w.GetSpan(written.Length));
            _w.Advance(written.Length);
            if (alignment < 0) { Pad(pad); }
        }
        finally
        {
            ScratchWriter<TUnit>.Return(scratch);
        }
    }


    public void AppendFormatted<T>(T value) => AppendCore(value, null);

    public void AppendFormatted<T>(T value, string? format) => AppendCore(value, format);

#pragma warning disable IDE0038 // Use pattern matching
    // `value is I` followed by `((I)value).M()` on a generic T is the pattern the BCL uses:
    // for value types the JIT specializes it and removes the box. `value is I x` is not guaranteed to.
    void AppendCore<T>(T value, string? format)
    {
        if (value is ITextFormattable)
        {
            if (format is not null)
            {
                throw new FormatException($"{typeof(T)} implements ITextFormattable, which does not support format strings.");
            }

            // Direct call: for structs the JIT knows the exact target (no box, no lookup);
            // for classes this is a generic-virtual-method lookup (cached).
            ((ITextFormattable)value).Format(_w);
            return;
        }

        // Native formatting in the target encoding: ISpanFormattable for char, IUtf8SpanFormattable for byte.
        // `typeof(TUnit) == typeof(char)` is a JIT-time constant because TUnit is a value type, so the untaken branches disappear.
        if (typeof(TUnit) == typeof(char) ? value is ISpanFormattable : value is IUtf8SpanFormattable)
        {
            AppendSpanFormattable(value, format);
            return;
        }

        // UTF-8 target, but the type only formats as UTF-16: format into a char scratch buffer
        // with the same loop (TextHandler<char>), then transcode (what Utf8.TryWrite does).
        if (typeof(TUnit) == typeof(byte) && value is ISpanFormattable)
        {
            var scratch = ScratchWriter<char>.Rent();
            try
            {
                new TextHandler<char>(0, 0, scratch).AppendSpanFormattable(value, format);
                Append(scratch.WrittenSpan);
            }
            finally
            {
                ScratchWriter<char>.Return(scratch);
            }

            return;
        }

        // Last resort: allocates, but honors the format string for IFormattable.
        string? s = value is IFormattable ? ((IFormattable)value).ToString(format, null) : value?.ToString();
        Append(s.AsSpan());
    }
#pragma warning restore IDE0038 // Use pattern matching

    /// <summary>
    /// The single TryFormat/grow loop. Precondition: <paramref name="value"/> implements
    /// ISpanFormattable when TUnit is char, IUtf8SpanFormattable when TUnit is byte.
    /// </summary>
    void AppendSpanFormattable<T>(T value, string? format)
    {
        int hint = 0, n;
        while (true)
        {
            var span = _w.GetSpan(hint);
            if (TryFormat(value, span, out n, format)) { break; }
            hint = Grow(span.Length);
        }

        _w.Advance(n);
    }

    // The only place that differs by encoding; the typeof test is a JIT-time constant.
    static bool TryFormat<T>(T value, Span<TUnit> destination, out int written, string? format)
        => typeof(TUnit) == typeof(char)
            ? ((ISpanFormattable)value!).TryFormat(MemoryMarshal.Cast<TUnit, char>(destination), out written, format, null)
            : ((IUtf8SpanFormattable)value!).TryFormat(MemoryMarshal.Cast<TUnit, byte>(destination), out written, format, null);

    void Pad(int count)
    {
        if (count <= 0) { return; }

        var span = _w.GetSpan(count)[..count];
        if (typeof(TUnit) == typeof(char)) { MemoryMarshal.Cast<TUnit, char>(span).Fill(' '); }
        else { MemoryMarshal.Cast<TUnit, byte>(span).Fill((byte)' '); }
        _w.Advance(count);
    }

    static int Grow(int current)
    {
        if (current >= MAX_FORMAT_LENGTH)
        {
            throw new FormatException("TryFormat kept reporting insufficient space.");
        }

        return Math.Max(current, 8) * 2;
    }

    void Append(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) { return; }

        if (typeof(TUnit) == typeof(char))
        {
            s.CopyTo(MemoryMarshal.Cast<TUnit, char>(_w.GetSpan(s.Length)));
            _w.Advance(s.Length);
        }
        else
        {
            var dst = MemoryMarshal.Cast<TUnit, byte>(_w.GetSpan(Encoding.UTF8.GetMaxByteCount(s.Length)));
            _w.Advance(Encoding.UTF8.GetBytes(s, dst));   // vectorized, no allocation
        }
    }
}
