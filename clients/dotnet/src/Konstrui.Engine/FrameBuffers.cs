using System.Buffers;

namespace Konstrui.Engine;

/// <summary>
/// Buffers for answers. Small ones come from the shared pool, so steady traffic allocates nothing.
/// Large ones are allocated for the one answer and left to the garbage collector, because the
/// shared pool would otherwise keep hundreds of megabytes alive inside Revit after one big model.
/// </summary>
internal static class FrameBuffers
{
    public const int PooledUpTo = 1 << 20;

    public static byte[] Rent(int length) =>
        length <= PooledUpTo ? ArrayPool<byte>.Shared.Rent(Math.Max(1, length)) : GC.AllocateUninitializedArray<byte>(length);

    public static void Return(byte[] buffer)
    {
        if (buffer.Length <= PooledUpTo) ArrayPool<byte>.Shared.Return(buffer);
    }
}
