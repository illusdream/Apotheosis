texture2D uSourceTexture;
sampler2D uSourceSampler : register(s0) = sampler_state
{
    Texture = <uSourceTexture>;
};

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

float4 PS_Main(VSOutput input) : COLOR0
{
    float4 c = tex2D(uSourceSampler, input.UV);
    return float4(max(c.rgb, 0.0), saturate(c.a));
}

technique MainBlitTech
{
    pass DefaultPass
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader = compile ps_3_0 PS_Main();
    }
}
