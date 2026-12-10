namespace TextFormatting;

using System.Buffers;
using System.Runtime.CompilerServices;

public static class TextFormattableExtensions
{
    public static void Format<TUnit>(
        this IBufferWriter<TUnit> writer,
        [InterpolatedStringHandlerArgument("writer")] ref TextHandler<TUnit> h
    )
         where TUnit : unmanaged
    {
    }
}
