namespace Konstrui.Engine.Tests;

public sealed class FrameBufferTests
{
    /// <summary>
    /// Answers arrive on whichever thread is free. A pool that keeps spare buffers for each thread
    /// makes a new one for every thread it meets, so memory climbs for a long time before it settles.
    /// </summary>
    [Fact]
    public void A_buffer_given_back_on_one_thread_is_used_again_on_another()
    {
        const int size = 700_000;
        var seen = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < 12; i++)
        {
            var thread = new Thread(() =>
            {
                var buffer = FrameBuffers.Rent(size);
                lock (seen) seen.Add(buffer);
                FrameBuffers.Return(buffer);
            });
            thread.Start();
            thread.Join();
        }
        Assert.Single(seen);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(FrameBuffers.PooledUpTo)]
    [InlineData(FrameBuffers.PooledUpTo + 1)]
    public void A_buffer_is_at_least_as_long_as_asked_and_can_be_given_back(int length)
    {
        var buffer = FrameBuffers.Rent(length);
        Assert.True(buffer.Length >= length);
        FrameBuffers.Return(buffer);
    }
}
