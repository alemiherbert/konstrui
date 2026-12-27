namespace Konstrui.Scene;

/// <summary>The window's shader source and entry points.</summary>
public static class ShaderSource
{
    public const string BuildingVertex = "BuildingVS";
    public const string AnalysisVertex = "AnalysisVS";
    public const string Pixel = "ScenePS";
    public const string OverlayVertex = "OverlayVS";
    public const string OverlayPixel = "OverlayPS";
    public const string LayerVertex = "LayerVS";
    public const string LayerPixel = "LayerPS";

    /// <summary>Shader model 5.0 profiles (Direct3D 11 feature level 11_0).</summary>
    public const string VertexProfile = "vs_5_0";
    public const string PixelProfile = "ps_5_0";

    private static readonly Lazy<string> Text = new(() =>
    {
        using var s = typeof(ShaderSource).Assembly.GetManifestResourceStream("Konstrui.Scene.Shaders.Scene.hlsl")
            ?? throw new InvalidOperationException("Scene.hlsl is missing from the assembly.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    public static string Hlsl => Text.Value;
}
