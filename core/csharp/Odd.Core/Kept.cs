using System.Runtime.InteropServices;

namespace Odd.Core;

/// <summary>
/// The number of something that stays in Rust, like an index (see shelf.rs). Dispose gives it back, and so does the
/// garbage collector when that was forgotten.
/// </summary>
/// <param name="number">What the function that opened it gave.</param>
/// <param name="close">The function that takes the number back.</param>
public sealed class Kept(long number, string close) : SafeHandle(0, ownsHandle: true)
{
    private readonly long _number = number;

    public override bool IsInvalid => false;

    internal long Number
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            return _number;
        }
    }

    protected override bool ReleaseHandle()
    {
        try
        {
            Engine.Run(close, new Ask().Number(_number));
            return true;
        }
        catch (Exception)
        {
            return false; // The app may be closing. There is nobody to tell.
        }
    }
}
