using Konstrui.Scene;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Konstrui.Render;

/// <summary>One batch on the card: vertices, opaque then transparent indices, and its copies.</summary>
public sealed class GpuBatch : IDisposable
{
    internal GpuBatch(ID3D11Device d, SceneBatch b, ID3D11Buffer instances, int instanceCount, bool ownsInstances)
    {
        VertexBuffer = d.CreateBuffer(b.Vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
        // 16-bit indices when the vertices allow it: most family geometry does, and it halves the bytes.
        Use16 = b.Vertices.Length <= ushort.MaxValue;
        var all = new uint[b.Opaque.Length + b.Transparent.Length];
        b.Opaque.CopyTo(all, 0);
        b.Transparent.CopyTo(all, b.Opaque.Length);
        if (all.Length > 0)
            IndexBuffer = Use16
                ? d.CreateBuffer(Array.ConvertAll(all, i => (ushort)i), BindFlags.IndexBuffer, ResourceUsage.Immutable)
                : d.CreateBuffer(all, BindFlags.IndexBuffer, ResourceUsage.Immutable);
        OpaqueCount = b.Opaque.Length;
        TransparentCount = b.Transparent.Length;
        Instances = instances;
        InstanceCount = instanceCount;
        _ownsInstances = ownsInstances;
        Bytes = (long)b.Vertices.Length * BuildingVertex.SizeInBytes + (long)all.Length * (Use16 ? 2 : 4) + (ownsInstances ? (long)instanceCount * InstanceTransform.SizeInBytes : 0);
    }

    private readonly bool _ownsInstances;

    public ID3D11Buffer VertexBuffer { get; }
    public ID3D11Buffer? IndexBuffer { get; }
    public ID3D11Buffer Instances { get; }
    public bool Use16 { get; }
    public int OpaqueCount { get; }
    public int TransparentCount { get; }
    public int InstanceCount { get; }
    public long Bytes { get; }
    public Format IndexFormat => Use16 ? Format.R16_UInt : Format.R32_UInt;

    public void Dispose()
    {
        VertexBuffer.Dispose();
        IndexBuffer?.Dispose();
        if (_ownsInstances) Instances.Dispose();
    }
}

/// <summary>
/// The building on the card: uploaded once, immutable. Drawing a frame sends no geometry, only
/// the camera. Large batches are cut to fit Direct3D 11's single-buffer limit.
/// </summary>
public sealed class GpuScene : IDisposable
{
    private readonly List<GpuBatch> _batches = new();
    private readonly List<ID3D11Buffer> _sharedInstances = new();

    public GpuScene(GpuDevice gpu, SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Scene = scene;
        var d = gpu.Device;
        var maxVertices = (int)Math.Min(BatchSplitter.DefaultMaxVertices, gpu.MaxBufferBytes / BuildingVertex.SizeInBytes);
        var maxIndices = (int)Math.Min(BatchSplitter.DefaultMaxIndices, gpu.MaxBufferBytes / 4);
        try
        {
            var identity = d.CreateBuffer(new[] { InstanceTransform.Identity }, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            _sharedInstances.Add(identity);
            Bytes += InstanceTransform.SizeInBytes;
            foreach (var part in BatchSplitter.Split(scene.Static, maxVertices, maxIndices))
                if (part.Vertices.Length > 0) Add(new GpuBatch(d, part, identity, 1, false));
            foreach (var def in scene.Definitions)
            {
                if (def.Instances.Length == 0 || def.Batch.Vertices.Length == 0) continue;
                var transforms = Array.ConvertAll(def.Instances, i => i.Transform);
                var buf = d.CreateBuffer(transforms, BindFlags.VertexBuffer, ResourceUsage.Immutable);
                _sharedInstances.Add(buf);
                Bytes += (long)transforms.Length * InstanceTransform.SizeInBytes;
                foreach (var part in BatchSplitter.Split(def.Batch, maxVertices, maxIndices))
                    Add(new GpuBatch(d, part, buf, transforms.Length, false));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Add(GpuBatch b) { _batches.Add(b); Bytes += b.Bytes; }

    public SceneModel Scene { get; }
    public IReadOnlyList<GpuBatch> Batches => _batches;

    /// <summary>Bytes actually placed on the card.</summary>
    public long Bytes { get; private set; }

    public void Dispose()
    {
        foreach (var b in _batches) b.Dispose();
        foreach (var b in _sharedInstances) b.Dispose();
        _batches.Clear();
        _sharedInstances.Clear();
    }
}

/// <summary>
/// The analytical model on the card: resting positions, triangles, lines and every result shape.
/// Movement is worked out by the vertex shader from the shape buffer each frame, so animation
/// costs the processor nothing.
/// </summary>
public sealed class GpuAnalysis : IDisposable
{
    public GpuAnalysis(GpuDevice gpu, AnalysisLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        Layer = layer;
        var d = _device = gpu.Device;
        if (layer.GpuBytes > gpu.Budget)
            throw new InsufficientGraphicsMemoryException($"The analytical model and results need {layer.GpuBytes >> 20:N0} MB; {gpu.Budget >> 20:N0} MB of this card is allowed.");
        if (4L * layer.Shapes.Length > gpu.MaxShapeBytes)
            throw new InsufficientGraphicsMemoryException($"The results take {4L * layer.Shapes.Length >> 20:N0} MB, more than one buffer on this card can hold ({gpu.MaxShapeBytes >> 20:N0} MB). Fewer frames are needed.");
        try
        {
            if (layer.Vertices.Length > 0) VertexBuffer = d.CreateBuffer(layer.Vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            if (layer.Triangles.Length > 0) Triangles = d.CreateBuffer(layer.Triangles, BindFlags.IndexBuffer, ResourceUsage.Immutable);
            if (layer.Lines.Length > 0) Lines = d.CreateBuffer(layer.Lines, BindFlags.IndexBuffer, ResourceUsage.Immutable);
            // Never empty, so the shader's buffer is always bound (it reads it only with a shape).
            var shapes = layer.Shapes.Length > 0 ? layer.Shapes : new float[3];
            ShapeBuffer = d.CreateBuffer(shapes, BindFlags.ShaderResource, ResourceUsage.Immutable);
            ShapeView = d.CreateShaderResourceView(ShapeBuffer, new ShaderResourceViewDescription(ShapeBuffer, Format.R32_Float, 0, (uint)shapes.Length, BufferExtendedShaderResourceViewFlags.None));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public AnalysisLayer Layer { get; }
    public ID3D11Buffer? VertexBuffer { get; }
    public ID3D11Buffer? Triangles { get; }
    public ID3D11Buffer? Lines { get; }
    public ID3D11Buffer? ShapeBuffer { get; }
    public ID3D11ShaderResourceView? ShapeView { get; }
    public long Bytes => Layer.GpuBytes;

    /// <summary>Makes some of the triangles stand out, also through what is in front of them. Null or none for no mark.</summary>
    public void Mark(uint[]? triangles)
    {
        Marked?.Dispose();
        Marked = triangles is { Length: > 0 } ? _device.CreateBuffer(triangles, BindFlags.IndexBuffer, ResourceUsage.Immutable) : null;
        MarkedCount = triangles?.Length ?? 0;
    }

    public ID3D11Buffer? Marked { get; private set; }
    public int MarkedCount { get; private set; }
    private readonly ID3D11Device _device;

    public void Dispose()
    {
        Mark(null);
        ShapeView?.Dispose();
        ShapeBuffer?.Dispose();
        Lines?.Dispose();
        Triangles?.Dispose();
        VertexBuffer?.Dispose();
    }
}
