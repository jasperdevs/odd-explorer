using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;
using ComStream = System.Runtime.InteropServices.ComTypes.IStream;

namespace OddExplorer.Shell.Tests;

/// <summary>What Outlook, a browser or a zip file would hold over a window. Nothing is dragged, and the clipboard is not used.</summary>
[ComVisible(true)]
public class MadeUpData : ComData
{
    private const int NoFormat = unchecked((int)0x80040064), NoIndex = unchecked((int)0x80040068);
    private const uint IsThere = 4 | 8 | 0x20 | 0x40;

    public sealed record File(string Name, byte[]? Content = null, bool IsFolder = false, long? Size = null, DateTime? Modified = null, DateTime? Created = null, Func<object>? Give = null);

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32")] private static extern bool GlobalUnlock(nint memory);

    private readonly Dictionary<short, Func<byte[]?>> _formats = [];
    private readonly List<File> _files = [];
    public List<int> AskedFrom { get; } = []; // threads

    public static short Id(string name) => name switch { "FileDrop" => 15, "Dib" => 8, "UnicodeText" => 13, _ => (short)RegisterClipboardFormatW(name) };
    public MadeUpData With(string format, Func<byte[]?> data) { _formats[Id(format)] = data; return this; }
    public MadeUpData With(string format, byte[] data) => With(format, () => data);
    public MadeUpData With(string format, string text) => With(format, Encoding.Unicode.GetBytes(text + "\0"));

    public MadeUpData Files(params File[] files) => Files(true, files);
    public MadeUpData Files(bool wide, params File[] files)
    {
        _files.AddRange(files);
        int letters = wide ? 520 : 260, one = 72 + letters;
        byte[] list = new byte[4 + one * files.Length];
        BinaryPrimitives.WriteInt32LittleEndian(list, files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var to = list.AsSpan(4 + i * one, one);
            long size = file.Size ?? file.Content?.Length ?? 0;
            uint flags = 4 | (file.Created is null ? 0u : 8) | (file.Modified is null ? 0u : 0x20) | (file.Size is null && file.Content is null ? 0u : 0x40);
            BinaryPrimitives.WriteUInt32LittleEndian(to, flags & IsThere);
            BinaryPrimitives.WriteInt32LittleEndian(to[36..], file.IsFolder ? 0x10 : 0x80);
            BinaryPrimitives.WriteInt64LittleEndian(to[40..], file.Created?.ToFileTimeUtc() ?? 0);
            BinaryPrimitives.WriteInt64LittleEndian(to[56..], file.Modified?.ToFileTimeUtc() ?? 0);
            BinaryPrimitives.WriteInt32LittleEndian(to[64..], (int)(size >> 32));
            BinaryPrimitives.WriteInt32LittleEndian(to[68..], (int)size);
            byte[] name = (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(file.Name);
            name.AsSpan(0, Math.Min(name.Length, letters)).CopyTo(to[72..]);
        }

        return With(wide ? "FileGroupDescriptorW" : "FileGroupDescriptor", list);
    }

    public nint Pointer() => Marshal.GetComInterfaceForObject<object, ComData>(this);

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        lock (AskedFrom)
            AskedFrom.Add(Environment.CurrentManagedThreadId);
        medium = default;
        if (format.cfFormat == Id("FileContents"))
        {
            if (format.lindex < 0 || format.lindex >= _files.Count)
                throw new COMException("", NoIndex);
            var file = _files[format.lindex];
            object given = file.Give?.Invoke() ?? file.Content!;
            switch (given)
            {
                case byte[] bytes when (format.tymed & TYMED.TYMED_HGLOBAL) != 0: (medium.tymed, medium.unionmember) = (TYMED.TYMED_HGLOBAL, Memory(bytes)); return;
                case ComStream stream when (format.tymed & TYMED.TYMED_ISTREAM) != 0: (medium.tymed, medium.unionmember) = (TYMED.TYMED_ISTREAM, Marshal.GetComInterfaceForObject<object, ComStream>(stream)); return;
                case nint storage when (format.tymed & TYMED.TYMED_ISTORAGE) != 0: (medium.tymed, medium.unionmember) = (TYMED.TYMED_ISTORAGE, storage); return;
                default: throw new COMException("", NoFormat);
            }
        }

        if (!_formats.TryGetValue(format.cfFormat, out var data) || (format.tymed & TYMED.TYMED_HGLOBAL) == 0 || data() is not { } there)
            throw new COMException("", NoFormat);
        (medium.tymed, medium.unionmember) = (TYMED.TYMED_HGLOBAL, Memory(there));
    }

    private static nint Memory(byte[] bytes)
    {
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        if (bytes.Length > 0)
        {
            Marshal.Copy(bytes, 0, GlobalLock(memory), bytes.Length);
            GlobalUnlock(memory);
        }

        return memory;
    }

    public int QueryGetData(ref FORMATETC format) => _formats.ContainsKey(format.cfFormat) || format.cfFormat == Id("FileContents") && _files.Count > 0 ? 0 : NoFormat;

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotImplementedException();
    public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut) => throw new NotImplementedException();
    public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release) => throw new NotImplementedException();
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotImplementedException();
    public int DAdvise(ref FORMATETC pFormatetc, ADVF advf, IAdviseSink adviseSink, out int connection) => throw new NotImplementedException();
    public void DUnadvise(int connection) => throw new NotImplementedException();
    public int EnumDAdvise(out IEnumSTATDATA? enumAdvise) => throw new NotImplementedException();
}

[ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICanWait
{
    void SetAsyncMode(int on);
    void GetAsyncMode(out int on);
    void StartOperation(nint reserved);
    void InOperation(out int isIt);
    void EndOperation(int result, nint reserved, uint effects);
}

/// <summary>One that gives its files after the drop, while its window goes on.</summary>
[ComVisible(true)]
public sealed class MadeUpWaitingData : MadeUpData, ICanWait
{
    public bool HasStarted { get; private set; }
    public (int Result, uint Effects)? Ended { get; private set; }
    public void SetAsyncMode(int on) { }
    public void GetAsyncMode(out int on) => on = 1;
    public void StartOperation(nint reserved) => HasStarted = true;
    public void InOperation(out int isIt) => isIt = HasStarted && Ended is null ? 1 : 0;
    public void EndOperation(int result, nint reserved, uint effects) => Ended = (result, effects);
}

/// <summary>So many bytes, and then the end, or a fault.</summary>
[ComVisible(true)]
public sealed class MadeUpStream(long length, long says = -1, long failsAt = -1, Action<long>? read = null) : ComStream
{
    private long _at;
    public static byte ByteAt(long at) => (byte)(at * 31 + (at >> 13));

    public void Read(byte[] pv, int cb, nint pcbRead)
    {
        read?.Invoke(_at);
        if (failsAt >= 0 && _at >= failsAt)
            throw new COMException("", unchecked((int)0x8003001E)); // STG_E_READFAULT
        int count = (int)Math.Min(Math.Min(cb, 50_000), (failsAt >= 0 ? failsAt : length) - _at);
        for (int i = 0; i < count; i++)
            pv[i] = ByteAt(_at + i);
        _at += count;
        if (pcbRead != 0)
            Marshal.WriteInt32(pcbRead, count);
    }

    public void Seek(long dlibMove, int dwOrigin, nint plibNewPosition) => throw new NotImplementedException(); // as with a download
    public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, int grfStatFlag) => pstatstg = new() { cbSize = says >= 0 ? says : length, type = 2 };
    public void Write(byte[] pv, int cb, nint pcbWritten) => throw new NotImplementedException();
    public void SetSize(long libNewSize) => throw new NotImplementedException();
    public void CopyTo(ComStream pstm, long cb, nint pcbRead, nint pcbWritten) => throw new NotImplementedException();
    public void Commit(int grfCommitFlags) => throw new NotImplementedException();
    public void Revert() => throw new NotImplementedException();
    public void LockRegion(long libOffset, long cb, int dwLockType) => throw new NotImplementedException();
    public void UnlockRegion(long libOffset, long cb, int dwLockType) => throw new NotImplementedException();
    public void Clone(out ComStream ppstm) => throw new NotImplementedException();
}
