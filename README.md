# TextFormatting

Composable, allocation-free text formatting for .NET that writes UTF-16 or UTF-8 directly into a growable buffer, using C# interpolated strings.

## Why

`object.ToString()` composes badly. A structured type's `ToString` calls `ToString` on each component, every call allocates a small string, and the results are concatenated into yet another string. `ISpanFormattable` avoids the allocations, but it writes into a fixed-size span and is all-or-nothing: when any nested component runs out of space, the outermost caller has to grow the buffer and format the whole tree again.

This library inverts the model: components append into a shared `IBufferWriter<TUnit>` that grows on demand, so nothing is retried and no intermediate strings are created. The same formatting code produces UTF-16 (`TUnit = char`) or UTF-8 (`TUnit = byte`).

## Usage

Implement `ITextFormattable` with an interpolated string:

```csharp
using System.Buffers;
using TextFormatting;

public readonly record struct Line(int Start, int End) : ITextFormattable
{
    public void Format<TUnit>(IBufferWriter<TUnit> w) where TUnit : unmanaged
        => w.Format($"Line({Start} .. {End})");
}

public record Diagnostics(string Message, Line Line) : ITextFormattable
{
    public void Format<TUnit>(IBufferWriter<TUnit> w) where TUnit : unmanaged
        => w.Format($"Diagnostics({Message}, {Line,-20})");
}
```

Then format into any `IBufferWriter<char>` or `IBufferWriter<byte>`:

```csharp
var utf16 = new ArrayBufferWriter<char>();
utf16.Format($"{diagnostics}");          // utf16.WrittenSpan

var utf8 = new ArrayBufferWriter<byte>();
utf8.Format($"{diagnostics}");           // utf8.WrittenSpan, no transcoding of values

using var console = new BufferedTextWriter(Console.Out);
console.Format($"{diagnostics}");        // flushed to Console.Out on Dispose
```

## How it works

- **`TextHandler<TUnit>`** is a custom `[InterpolatedStringHandler]`. The compiler lowers `w.Format($"...")` into `AppendLiteral` / `AppendFormatted` calls that write straight into the writer `w` (passed via `[InterpolatedStringHandlerArgument]`).
- **Encoding selection is compile-time.** `char` and `byte` are value types, so the JIT compiles a separate copy of the handler (and of each `Format<TUnit>` implementation) per encoding, and `typeof(TUnit) == typeof(char)` tests fold to constants.
- **Values are written natively where possible.** For each hole the handler tries, in order:
    1. `ITextFormattable` — calls `Format(w)` on the same writer.
    2. `ISpanFormattable` (UTF-16) or `IUtf8SpanFormattable` (UTF-8) — one shared `GetSpan` / `TryFormat` / grow loop.
    3. UTF-8 target with only `ISpanFormattable` — formats as UTF-16 into a per-thread scratch buffer, then transcodes.
    4. `IFormattable.ToString(format, null)` or `ToString()` — allocates; last resort.
- **No boxing for structs.** Holes use the BCL pattern `value is I` followed by `((I)value).M()`, which the JIT specializes for value types. For a struct, `Format<TUnit>` is bound directly; for a class it is a generic-virtual-method call (runtime lookup, cached).
- **Literals** are always UTF-16 in C#; for UTF-8 targets they are transcoded with `Encoding.UTF8.GetBytes` (vectorized, no allocation). This is also what the BCL's `Utf8.TryWrite` does.

## Formatting semantics

- **Format strings** (`{x:X8}`) are passed to `TryFormat` / `ToString`. They are rejected with `FormatException` for `ITextFormattable` values, and ignored for strings and spans (as in the BCL).
- **Alignment** (`{x,10}`, `{x,-10}`) pads with spaces. Width is measured in UTF-16 chars for both encodings, so `char` and `byte` output pad identically. Aligned values are formatted into a scratch buffer first, because right-alignment padding has to precede the value.
- **Culture:** a `null` provider is passed, which means the current culture — the same as ordinary `$"..."`. There is no `IFormatProvider` overload yet.

## Types

| Type                               | Role                                                                                                                             |
| ---------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- |
| `ITextFormattable`                 | Implemented by your types: `void Format<TUnit>(IBufferWriter<TUnit> w)`.                                                         |
| `TextHandler<TUnit>`               | The interpolated string handler.                                                                                                 |
| `TextFormattableExtensions.Format` | `w.Format($"...")` entry point on any `IBufferWriter<TUnit>`.                                                                    |
| `BufferedTextWriter`               | `IBufferWriter<char>` that buffers in a pooled array and forwards to a `TextWriter`. Does not flush or dispose the inner writer. |
| `ScratchWriter<TUnit>`             | Internal pooled writer, cached per thread, used for aligned holes and UTF-16→UTF-8 fallback.                                     |

## Building

Requires the .NET 11 SDK.

```sh
dotnet build TextFormatting.slnx
dotnet run --project src/console -- char   # UTF-16 into ArrayBufferWriter<char>
dotnet run --project src/console -- byte   # UTF-8 into ArrayBufferWriter<byte>
dotnet run --project src/console           # via BufferedTextWriter to Console.Out
```

## Status

Prototype. Not benchmarked yet; the performance claims above follow from how the JIT treats generics and have not been measured here. See [ROADMAP.md](ROADMAP.md) for planned work on streams, `TextWriter` and encodings.
