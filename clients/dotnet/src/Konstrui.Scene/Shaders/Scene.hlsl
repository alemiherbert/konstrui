// Konstrui 3D window shaders (Direct3D 11, shader model 5.0).
// The C# twins of these structures and sums are FrameConstants, DrawConstants, the vertex structs
// and ShaderMirror in Konstrui.Scene; the tests hold them to the same layout and arithmetic.

cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProj;   // scene metres to clip space, reversed depth
    float3 LightDir;  float Ghost;  // Ghost: opacity multiplier for the building
    float3 Eye;       float ShapeFactor;
    uint ShapeOffsetA; uint ShapeOffsetB; float ShapeBlend; uint Flags;
    float ColorMin; float ColorMax; uint Bands; uint NodeCount;
    float4 SurfaceColor;
    float4 LineColor;
    float4 BandColors[64];
};

cbuffer Draw : register(b1)
{
    uint Mode;          // 0 building, 1 analysis surface, 2 analysis lines, 3 marked analysis surface
    uint UseColorMap;
    float DepthBias;   // fraction nearer, e.g. 0.002
    float DrawPad;
    float4 DrawColor;
};

// ux, uy, uz per node, shape after shape (R32_FLOAT).
Buffer<float> Shapes : register(t0);

static const uint FLAG_HAS_SHAPE = 1u;
static const uint FLAG_COLOR_BY_MOVEMENT = 2u;

struct BuildingIn
{
    float3 Pos   : POSITION;   // family or scene metres
    float2 Oct   : NORMAL;     // octahedral normal, R16G16_SNORM
    float4 Color : COLOR;      // R8G8B8A8_UNORM, alpha = opacity
    float4 Row0  : INSTANCE0;  // 3 x 4 placement, one per copy
    float4 Row1  : INSTANCE1;
    float4 Row2  : INSTANCE2;
};

struct AnalysisIn
{
    float3 Pos  : POSITION;    // resting position, scene metres
    uint   Node : NODE;        // index into Shapes (x 3)
};

struct PixelIn
{
    float4 Clip   : SV_Position;
    float3 World  : WORLDPOS;
    float3 Normal : NORMAL;
    float4 Color  : COLOR;
};

// NaN by bits: the compiler may optimise isnan() away.
bool IsNan(float v)
{
    return (asuint(v) & 0x7FFFFFFFu) > 0x7F800000u;
}

float3 DecodeOct(float2 e)
{
    float3 n = float3(e.x, e.y, 1.0 - abs(e.x) - abs(e.y));
    float t = max(-n.z, 0.0);
    n.x += (n.x >= 0.0) ? -t : t;
    n.y += (n.y >= 0.0) ? -t : t;
    return normalize(n);
}

float3 ShapeAt(uint offset, uint node)
{
    uint b = offset + 3u * node;
    return float3(Shapes.Load(b), Shapes.Load(b + 1u), Shapes.Load(b + 2u));
}

uint BandOf(float v)
{
    if (Bands == 0u) return 0u;
    if (IsNan(v)) return 0u;
    if (ColorMax == ColorMin) return Bands / 2u;
    float t = (v - ColorMin) / (ColorMax - ColorMin);
    t = clamp(t, -1.0, 2.0);
    int b = (int)floor(t * (float)Bands);
    return (uint)clamp(b, 0, (int)Bands - 1);
}

PixelIn BuildingVS(BuildingIn i)
{
    float4 p = float4(i.Pos, 1.0);
    float3 w = float3(dot(i.Row0, p), dot(i.Row1, p), dot(i.Row2, p));
    float3 n = DecodeOct(i.Oct);
    float3 nw = float3(dot(i.Row0.xyz, n), dot(i.Row1.xyz, n), dot(i.Row2.xyz, n));
    PixelIn o;
    o.World = w;
    o.Clip = mul(float4(w, 1.0), ViewProj);
    o.Normal = nw;
    o.Color = float4(i.Color.rgb, i.Color.a * Ghost);
    return o;
}

PixelIn AnalysisVS(AnalysisIn i)
{
    float3 m = float3(0.0, 0.0, 0.0);
    if ((Flags & FLAG_HAS_SHAPE) != 0u)
    {
        float3 a = ShapeAt(ShapeOffsetA, i.Node);
        float3 b = ShapeAt(ShapeOffsetB, i.Node);
        m = a + (b - a) * ShapeBlend;
    }
    float3 w = i.Pos + m * ShapeFactor;

    float4 c = (Mode == 3u) ? DrawColor : (Mode == 2u) ? LineColor : SurfaceColor;
    if (UseColorMap != 0u && (Flags & FLAG_COLOR_BY_MOVEMENT) != 0u)
        c = BandColors[BandOf(length(m))];

    PixelIn o;
    o.World = w;
    o.Clip = mul(float4(w, 1.0), ViewProj);
    // Reversed depth: a larger depth is nearer, and depth falls as 1 / distance. Scaling it up by
    // a small fraction moves lines that fraction nearer at any distance, so they show on their faces.
    o.Clip.z *= 1.0 + DepthBias;
    o.Normal = float3(0.0, 0.0, 1.0);
    o.Color = c;
    return o;
}

float4 ScenePS(PixelIn i) : SV_Target
{
    if (Mode == 2u) return i.Color;
    float3 n = (Mode == 1u || Mode == 3u) ? cross(ddx(i.World), ddy(i.World)) : i.Normal;
    float len2 = dot(n, n);
    n = (len2 > 0.0) ? n * rsqrt(len2) : float3(0.0, 0.0, 1.0);
    // Two-sided: mirrored families and both faces of a slab light the same.
    float l = abs(dot(n, -LightDir));
    float3 rgb = i.Color.rgb * (0.35 + 0.65 * l);
    return float4(rgb, i.Color.a);
}

// ---------- The view cube: drawn by itself, then laid over the scene ----------

Texture2D<float> Labels : register(t1); // how much ink, 0 to 1
Texture2D<float4> Layer : register(t2); // the cube as drawn, colours times opacity
SamplerState LabelSampler : register(s0);
SamplerState LayerSampler : register(s1);

struct OverlayIn
{
    float3 Pos   : POSITION;   // x and y over the picture, and how far away
    float2 Label : TEXCOORD;
    float4 Fill  : COLOR0;
    float4 Ink   : COLOR1;
};

struct OverlayOut
{
    float4 Clip  : SV_Position;
    float2 Label : TEXCOORD;
    float4 Fill  : COLOR0;
    float4 Ink   : COLOR1;
};

struct LayerOut
{
    float4 Clip : SV_Position;
    float2 At   : TEXCOORD;
};

OverlayOut OverlayVS(OverlayIn i)
{
    OverlayOut o;
    o.Clip = float4(i.Pos.xy, 0.5, 1.0) * i.Pos.z; // so words on slanted faces run in perspective
    o.Label = i.Label;
    o.Fill = i.Fill;
    o.Ink = i.Ink;
    return o;
}

float4 OverlayPS(OverlayOut i) : SV_Target
{
    float4 c = lerp(i.Fill, i.Ink, Labels.Sample(LabelSampler, i.Label));
    return float4(c.rgb * c.a, c.a);
}

// One triangle that covers the whole viewport, from the corner's number alone.
LayerOut LayerVS(uint id : SV_VertexID)
{
    LayerOut o;
    o.At = float2((id << 1) & 2, id & 2);
    o.Clip = float4(o.At * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.5, 1.0);
    return o;
}

float4 LayerPS(LayerOut i) : SV_Target
{
    return Layer.Sample(LayerSampler, i.At) * DrawColor.a;
}
