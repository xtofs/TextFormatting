using System.Buffers;

using TextFormatting;

internal class Program
{
    private static void Main(string[] args)
    {


        var x = new Diagnostics("test", new Line(17, 42));

        if (args.Length > 0 && args[0] == "char")
        {
            var buffer = new ArrayBufferWriter<char>();
            buffer.Format($"{x}");
            Console.WriteLine(buffer.WrittenSpan);
        }
        else if (args.Length > 0 && args[0] == "byte")
        {
            var buffer = new ArrayBufferWriter<byte>();
            buffer.Format($"{x}");
            Console.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
        else
        {
            using var buffer = new BufferedTextWriter(Console.Out);
            buffer.Format($"{x}");
        }
    }
}

public readonly record struct Line(int Start, int End) : ITextFormattable
{
    public void Format<TUnit>(IBufferWriter<TUnit> w) where TUnit : unmanaged
        => w.Format($"Line({Start} .. {End})");
}

public record Diagnostics(string message, Line line) : ITextFormattable
{
    public void Format<TUnit>(IBufferWriter<TUnit> w) where TUnit : unmanaged
        => w.Format($"Diagnostics({message}, {line})");
}



