# Roadmap: Streams, TextWriter and encodings

The core (`ITextFormattable`, `TextHandler<TUnit>`) produces UTF-16 or UTF-8 into an `IBufferWriter<TUnit>`. Most real output, however, ends up in a `Stream` (files, sockets, HTTP bodies) or a `TextWriter` (console, `StreamWriter`, ASP.NET), and each of those has its own encoding. This document lists the work needed to get from the formatter to those sinks with as few conversions and copies as possible.

## Where we are

- `BufferedTextWriter` is the only sink adapter. It accepts UTF-16 (`IBufferWriter<char>`), buffers in a pooled array and forwards blocks to a `TextWriter` via `Write(char[], int, int)`.
- For a `StreamWriter` with UTF-8 encoding this means: values that could have been written as UTF-8 directly (`IUtf8SpanFormattable`) are formatted as UTF-16, copied into `BufferedTextWriter`'s buffer, copied again into `StreamWriter`'s char buffer, and then encoded to UTF-8. Two copies and one transcoding that the byte path would avoid.
- There is no `Stream` sink and no handling of encodings other than UTF-8 and UTF-16.

## Goals

1. **Write UTF-8 straight to a `Stream`** with one pooled buffer and no transcoding of values.
2. **Pick the cheapest path for a given `TextWriter`** automatically, including bypassing it when it is a UTF-8 `StreamWriter`.
3. **Support any `System.Text.Encoding`** on the output side without allocating, including encoders that keep state across buffer boundaries.
4. **Keep formatting synchronous** but let sinks flush asynchronously.

## Planned work

### 1. `StreamBufferWriter` — UTF-8 to `Stream`

An `IBufferWriter<byte>` over a `Stream`: pooled buffer, flushes to the stream when `GetSpan` cannot satisfy the size hint, plus `Flush`, `FlushAsync`, `Dispose` and `DisposeAsync`. Like `BufferedTextWriter`, it does not own the stream unless asked to (`leaveOpen` parameter, matching `StreamWriter`).

- Optional preamble: write `Encoding.UTF8.Preamble` (BOM) once before the first byte, off by default.
- Document `PipeWriter` as the zero-code alternative: `PipeWriter.Create(stream)` is already an `IBufferWriter<byte>`. The difference is that `PipeWriter` requires `FlushAsync`, so it fits async pipelines (Kestrel, sockets), while `StreamBufferWriter` also supports synchronous `Flush`.

### 2. `EncodingBufferWriter` — any encoding

An `IBufferWriter<char>` that encodes into a `Stream` or an `IBufferWriter<byte>` using a `System.Text.Encoder`. It generalizes `BufferedTextWriter` for non-UTF-8 targets (Latin-1, UTF-16 LE/BE, legacy code pages).

- Must use `Encoder.Convert(..., flush: false)` per block so that a surrogate pair split across two blocks is encoded correctly, and `flush: true` only at the end.
- Emit `Encoding.Preamble` optionally, as above.
- For `UTF8Encoding` the caller should be steered to `StreamBufferWriter` (goal 1) instead.

### 3. `TextWriter` path selection

A factory that inspects a `TextWriter` and returns the cheapest sink:

| Target | Path |
| --- | --- |
| `StreamWriter` whose `Encoding` is UTF-8 | Flush the `StreamWriter` (this also flushes its encoder state), then write UTF-8 directly to `BaseStream` via `StreamBufferWriter`; flush ours before anyone writes to the `StreamWriter` again. |
| `StringWriter` | Append to its `StringBuilder` (`GetStringBuilder()`), skipping the extra buffer. |
| Any other `TextWriter` | `BufferedTextWriter` (UTF-16). |

Open issues for the `StreamWriter` bypass:

- Interleaving: the caller must not write to the `StreamWriter` while our sink holds unflushed bytes. Probably needs a scoped API (`using (var sink = TextSinks.For(writer)) { … }`) that flushes in both directions at the boundaries.
- Preamble: `StreamWriter` writes the BOM on its first flush when its encoding has one. Bypassing it before anything was written could skip the BOM. Either force a zero-length `Flush` first or detect and write the preamble ourselves.
- `AutoFlush` writers (for example `Console.Out`) gain little from the bypass; measure before special-casing them.

### 4. Console

Console output can be written as UTF-8 bytes directly: `Console.OpenStandardOutput()` returns the raw standard-output `Stream`, which sits underneath `Console.Out` (`Console.Out` wraps an auto-flushing `StreamWriter` over that stream, behind a synchronizing wrapper). Writing through it with `StreamBufferWriter` skips the UTF-16 → encoder step entirely.

Points to handle:

- **The stream is unbuffered.** Every `Write` is a system call, so it must sit behind `StreamBufferWriter` (one write per block), never be written to per value.
- **Whether the bytes are interpreted as UTF-8 is up to the receiver.**
  - Redirected to a file or pipe: the bytes are passed through unchanged; the consumer decides. UTF-8 is usually what it expects.
  - Unix and macOS terminals: effectively always UTF-8.
  - Windows console: the bytes are interpreted in the console's output code page. Unless that is 65001 (UTF-8), non-ASCII characters come out garbled. Setting `Console.OutputEncoding = Encoding.UTF8` switches the code page; the sink can check `Console.OutputEncoding` (or offer to set it) before choosing the byte path, and otherwise fall back to `BufferedTextWriter(Console.Out)`.
- **No BOM.** .NET strips the preamble from console output; `StreamBufferWriter` must be used with the preamble off here.
- **Ordering with `Console.Out`.** Because `Console.Out` auto-flushes, it never holds unwritten data, so mixing is safe as long as our sink is flushed before anything else writes to `Console.Out` (or `Console.Error`, if both go to the same terminal). The scoped-sink API from section 3 covers this.

`BufferedTextWriter(Console.Out)` remains the simple default; the byte path is an optimization once it has been benchmarked.

### 5. Byte producers into `TextWriter`

The reverse direction: a caller that formats with `TUnit = byte` (for example because the same code also targets sockets) but has to write into a `TextWriter`. Needs an `IBufferWriter<byte>` that decodes UTF-8 to UTF-16 with a stateful `Decoder` (a multi-byte sequence can be split across blocks) and forwards chars. This is a convenience path; producers should normally choose `TUnit` to match the sink.

### 6. Choosing `TUnit` at runtime

Today the caller picks the encoding by the static type of the writer. A small sink abstraction could make that choice once per sink:

```csharp
public interface ITextSink
{
    void Write<T>(T value) where T : ITextFormattable;   // dispatches to Format<char> or Format<byte>
}
```

This would let application code say "write this diagnostics record to that output" without knowing whether the output is a UTF-8 stream or a UTF-16 writer. Implementations would wrap the writers from sections 1–3.

### 7. Async

`ITextFormattable.Format` stays synchronous: formatting into memory doesn't need to be async, and async interpolation would lose the allocation-free property. Sinks should instead offer:

- `FlushAsync` / `DisposeAsync` on every buffered sink.
- A size threshold: after each top-level `Format` call, if the buffered amount exceeds the threshold, the caller awaits `FlushAsync`. This bounds memory for large outputs while keeping the formatting code synchronous.

## Validation

- **Correctness tests:** round-trip tests for every sink and encoding, including surrogate pairs split across buffer boundaries, non-ASCII literals, alignment of non-ASCII values, preamble on and off, and interleaving with direct `StreamWriter` writes.
- **Benchmarks** (BenchmarkDotNet), formatting a nested record graph to:
  - `StreamWriter` via ordinary `$"..."` and `ToString()` (baseline)
  - `BufferedTextWriter` → `StreamWriter`
  - `StreamBufferWriter` (UTF-8 direct)
  - `PipeWriter`

  Measure time and allocated bytes, for ASCII-only and mixed non-ASCII content.

## Open questions

- Should `BufferedTextWriter` be renamed once there are several sinks (for example `TextWriterSink`), and should all sinks share a base class for buffering and flushing?
- Should alignment width for UTF-8 output stay in UTF-16 chars, or become configurable (bytes, or text elements via `StringInfo`)?
- Is an `IFormatProvider` needed on the sink, so that culture is fixed per output rather than per call?
