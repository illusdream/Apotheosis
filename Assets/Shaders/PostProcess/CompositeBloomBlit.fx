texture2D uSourceTexture;
sampler2D uSourceSampler : register(s0) = sampler_state
{
    Texture = <uSourceTexture>;
};

float uBloomThreshold;
float uBloomIntensity;

struct VSInput
{
    float3 Position : POSITION0;
    float3 Normal   : NORMAL0;
    float4 Color    : COLOR0;
    float2 UV       : TEXCOORD0;
    float4 Custom   : TEXCOORD1;
};

struct VSOutput
{
    float4 Position : POSITION0;
    float2 UV       : TEXCOORD0;
};

VSOutput VS_Fullscreen(VSInput input)
{
    VSOutput output;
    output.Position = float4(input.Position.xy * float2(2.0, -2.0), 0.0, 1.0);
    output.UV = input.UV;
    return output;
}

float4 PS_Bloom(VSOutput input) : COLOR0
{
    float3 hdr = max(tex2D(uSourceSampler, input.UV).rgb, 0.0);
    float peak = max(hdr.r, max(hdr.g, hdr.b));
    float threshold = max(uBloomThreshold, 0.0);
    float contrib = max(peak - threshold, 0.0) / max(peak, 1e-5);
    float3 bloomRgb = hdr * (contrib * max(uBloomIntensity, 0.0));
    return float4(bloomRgb, 1.0);
}

technique BloomBlitTech
{
    pass DefaultPass
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader = compile ps_3_0 PS_Bloom();
    }
}
