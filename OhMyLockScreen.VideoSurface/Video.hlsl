Texture2D primary : register(t0);
Texture2D chroma : register(t1);
Texture2D vPlane : register(t2);
Texture2D mask : register(t3);
SamplerState linearClamp : register(s0);

cbuffer Parameters : register(b0)
{
    float4 viewport; // crop, color texture extent
    float4 format;   // plane count, rotation, alpha scale (0 = none), premultiplied
    float4 range;    // Y offset, Y scale, UV offset, UV scale
    float4 coefficients;   // Kr, Kb, mask texture extent
};

struct VertexOutput
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD;
};

VertexOutput Vertex(uint id : SV_VertexID)
{
    VertexOutput result;
    result.uv = float2((id << 1) & 2, id & 2);
    result.position = float4(result.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return result;
}

float4 Pixel(VertexOutput input) : SV_TARGET
{
    float2 uv = (input.uv - 0.5) * viewport.xy + 0.5;
    if (any(uv < 0) || any(uv > 1))
        return 0;
    if (format.y == 1)
        uv = float2(uv.y, 1 - uv.x);
    else if (format.y == 2)
        uv = 1 - uv;
    else if (format.y == 3)
        uv = float2(1 - uv.y, uv.x);
    float2 colorUv = uv * viewport.zw;

    float4 color = primary.Sample(linearClamp, colorUv);
    if (format.x > 1)
    {
        float y = (color.r - range.x) * range.y;
        float2 cbcr = chroma.Sample(linearClamp, colorUv).rg;
        if (format.x == 3)
            cbcr.y = vPlane.Sample(linearClamp, colorUv).r;
        cbcr = (cbcr - range.z) * range.w;
        float r = y + 2 * (1 - coefficients.x) * cbcr.y;
        float b = y + 2 * (1 - coefficients.y) * cbcr.x;
        float g = (y - coefficients.x * r - coefficients.y * b) / (1 - coefficients.x - coefficients.y);
        color = float4(saturate(float3(r, g, b)), 1);
    }
    if (format.z != 0)
        color.a = saturate(mask.Sample(linearClamp, uv * coefficients.zw).r * format.z);
    if (format.w == 0)
        color.rgb *= color.a;
    return color;
}
