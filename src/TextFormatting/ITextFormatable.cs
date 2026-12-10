namespace TextFormatting;

using System.Buffers;

public interface ITextFormattable
{
    void Format<TUnit>(IBufferWriter<TUnit> w) where TUnit : unmanaged;
}
