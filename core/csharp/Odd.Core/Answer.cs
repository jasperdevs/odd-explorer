using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Odd.Core;

/// <summary>Reads what the engine wrote, in the same order. Its memory belongs to Rust, so it can't be kept.</summary>
public ref struct Answer(ReadOnlySpan<byte> bytes)
{
    private ReadOnlySpan<byte> _rest = bytes;

    /// <summary>Whether a part has something left: parts can hold several things one after the other.</summary>
    public readonly bool More => !_rest.IsEmpty;

    private ReadOnlySpan<byte> Next(int length)
    {
        if ((uint)length > (uint)_rest.Length)
            throw new InvalidDataException("The answer is shorter than the app expects.");
        var next = _rest[..length];
        _rest = _rest[length..];
        return next;
    }

    public bool Yes() => Next(1)[0] != 0;

    public long Number() => BinaryPrimitives.ReadInt64LittleEndian(Next(8));

    public double Decimal() => BinaryPrimitives.ReadDoubleLittleEndian(Next(8));

    public string Text() => Encoding.UTF8.GetString(Bytes());

    public string Path() => new(MemoryMarshal.Cast<byte, char>(Next(checked(Count() * 2))));

    /// <summary>Only there until the reading is over. Copy what you want to keep.</summary>
    public ReadOnlySpan<byte> Bytes() => Next(Count());

    /// <summary>How many things of a list follow.</summary>
    public int Count() => BinaryPrimitives.ReadInt32LittleEndian(Next(4));

    /// <summary>A list. <c>answer.List((ref Answer a) => a.Path())</c></summary>
    public T[] List<T>(Read<T> each)
    {
        var count = Count();
        // Each thing takes at least a byte. So a wrong count can't ask for all memory.
        if ((uint)count > (uint)_rest.Length)
            throw new InvalidDataException("The answer is shorter than the app expects.");
        var list = new T[count];
        for (var i = 0; i < count; i++)
            list[i] = each(ref this);
        return list;
    }

    internal readonly void End()
    {
        if (More)
            throw new InvalidDataException("The answer is longer than the app expects.");
    }
}
