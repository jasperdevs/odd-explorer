using System.Runtime.InteropServices;
using System.Text;

namespace Odd.Commands;

/// <summary>The terminal or the pipes around the program. Tests make their own with the other constructor.</summary>
public sealed class Terminal : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly PosixSignalRegistration[] _signals = [];
    private readonly Encoding? _before;

    public TextReader In { get; }
    public TextWriter Out { get; }
    public TextWriter Error { get; }
    public bool InIsPipe { get; }
    public bool OutIsPipe { get; }
    public bool ErrorIsPipe { get; }
    public int Width { get; } = 80;
    public Func<Stream> OpenIn { get; }
    public Func<Stream> OpenOut { get; }
    internal CancellationToken Stop => _stop.Token;

    /// <summary>The real one. Everything is UTF-8, on Windows too.</summary>
    public Terminal()
    {
        (InIsPipe, OutIsPipe, ErrorIsPipe) = (Console.IsInputRedirected, Console.IsOutputRedirected, Console.IsErrorRedirected);
        var utf8 = new UTF8Encoding(false);
        try
        {
            _before = Console.OutputEncoding;
            Console.OutputEncoding = utf8;
            if (InIsPipe)
                Console.InputEncoding = utf8;
            if (!OutIsPipe)
                Width = Math.Clamp(Console.WindowWidth, 40, 100);
        }
        catch (IOException)
        {
            // There is no console at all, for example in a service. The pipes work anyway.
        }
        (OpenIn, OpenOut) = (Console.OpenStandardInput, Console.OpenStandardOutput);
        // Into a pipe in big pieces, which is many times faster for long lists.
        (In, Error) = (Console.In, Console.Error);
        Out = OutIsPipe ? new StreamWriter(Console.OpenStandardOutput(), utf8, 32 * 1024) : Console.Out;
        _signals = [Listen(PosixSignal.SIGINT), Listen(PosixSignal.SIGTERM)];
    }

    /// <summary>For tests: with text instead of a terminal. <paramref name="answers"/> is what somebody types, null is a pipe.</summary>
    public Terminal(TextWriter output, TextWriter error, string? answers = null, Stream? input = null, Stream? result = null)
    {
        (Out, Error, InIsPipe, OutIsPipe, ErrorIsPipe) = (output, error, answers is null, answers is null || result is not null, answers is null);
        In = answers is null ? new StreamReader(input ?? Stream.Null) : new StringReader(answers);
        (OpenIn, OpenOut) = (() => input ?? Stream.Null, () => result ?? Stream.Null);
    }

    /// <summary>The first Ctrl+C lets the command clean up. The second one ends it at once.</summary>
    private PosixSignalRegistration Listen(PosixSignal signal) => PosixSignalRegistration.Create(signal, context =>
    {
        context.Cancel = !_stop.IsCancellationRequested;
        _stop.Cancel();
    });

    public void Dispose()
    {
        foreach (var signal in _signals)
            signal.Dispose();
        try
        {
            Out.Flush();
            if (_before is not null)
                Console.OutputEncoding = _before; // It belongs to the window, and that stays open.
        }
        catch (IOException)
        {
            // Whoever read the pipe is gone.
        }
        _stop.Dispose();
    }
}
