using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Odd.Core;

/// <summary>Writes a question for the engine: <c>new Ask().Path(folder).Yes(true)</c>. Rust reads it in the same order.</summary>
public sealed class Ask
{
    private readonly ArrayBufferWriter<byte> _to = new();

    internal List<Kept> Held { get; } = [];

    internal ReadOnlySpan<byte> Written => _to.WrittenSpan;

    public Ask Yes(bool yes)
    {
        _to.Write([yes ? (byte)1 : (byte)0]);
        return this;
    }

    public Ask Number(long number)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_to.GetSpan(8), number);
        _to.Advance(8);
        return this;
    }

    /// <summary>Something that stays in Rust. When it is disposed while the call runs, it closes after it.</summary>
    public Ask Kept(Kept kept)
    {
        Held.Add(kept);
        return Number(kept.Number);
    }

    public Ask Decimal(double number)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(_to.GetSpan(8), number);
        _to.Advance(8);
        return this;
    }

    public Ask Text(string text)
    {
        Count(Encoding.UTF8.GetByteCount(text));
        Encoding.UTF8.GetBytes(text, _to);
        return this;
    }

    /// <summary>For names of files. Unlike <see cref="Text"/> it also keeps names whole that are no proper text.</summary>
    public Ask Path(string path)
    {
        Count(path.Length);
        _to.Write(MemoryMarshal.AsBytes(path.AsSpan()));
        return this;
    }

    public Ask Bytes(ReadOnlySpan<byte> bytes)
    {
        Count(bytes.Length);
        _to.Write(bytes);
        return this;
    }

    /// <summary>How many things of a list follow.</summary>
    public Ask Count(int count)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_to.GetSpan(4), count);
        _to.Advance(4);
        return this;
    }

    /// <summary>A list: how many, then each of them. <c>.List(files, (ask, file) => ask.Path(file))</c></summary>
    public Ask List<T>(IReadOnlyCollection<T> things, Action<Ask, T> each)
    {
        Count(things.Count);
        foreach (var thing in things)
            each(this, thing);
        return this;
    }
}
