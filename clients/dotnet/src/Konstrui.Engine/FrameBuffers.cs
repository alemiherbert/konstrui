using System.Buffers;

namespace Konstrui.Engine;

/// <summary>
/// Buffers for answers. Small ones come from a pool, so steady traffic allocates nothing.
/// Large ones are allocated for the one answer and left to the garbage collector, because the
/// pool would otherwise keep hundreds of megabytes alive inside Revit after one big model.
/// The pool is the client's own: .NET's shared one keeps a spare buffer for every thread, and
/// answers arrive on whichever thread is free, so it went on filling for dozens of analyses.
/// </summary>
internal static class FrameBuffers
{
    public const int PooledUpTo = 1 << 20;

    /// <summary>Spare buffers of each size, for any thread. Those beyond it go to the garbage collector.</summary>
    private static readonly ArrayPool<byte> Pool = ArrayPool<byte>.Create(PooledUpTo, 8);

    public static byte[] Rent(int length) =>
        length <= PooledUpTo ? Pool.Rent(Math.Max(1, length)) : GC.AllocateUninitializedArray<byte>(length);

    public static void Return(byte[] buffer)
    {
        if (buffer.Length <= PooledUpTo) Pool.Return(buffer);
    }
}
