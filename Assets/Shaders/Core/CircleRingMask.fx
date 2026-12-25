float4x4 uTransformMatrix;

struct VSInstancedInput
{
    // Stream 0: UnifiedVertex
    float3 Position      : POSITION0;
    float3 Normal        : NORMAL0;
    float4 Color         : COLOR0;
    float2 TexCoord      : TEXCOORD0;
    float4 Custom        : TEXCOORD1;

    // Stream 1: InstanceData (3x4 XNA row-vector affine columns + Color + MaskParams)
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position   : POSITION0;
    float2 UV         : TEXCOORD0;
    float4 MaskParams : TEXCOORD1;
};

VSOutput VS_Instanced(VSInstancedInput input)
{
    float4 localPos = float4(input.Position, 1.0);
    float3 worldPos = float3(
        dot(localPos, input.TransformCol0),
        dot(localPos, input.TransformCol1),
        dot(localPos, input.TransformCol2));

    VSOutput output;
    output.Position = mul(float4(worldPos, 1.0), uTransformMatrix);
    output.UV = input.TexCoord;
    output.MaskParams = input.InstCustom;
    return output;
}

float4 PS_CircleMask(VSOutput input) : COLOR0
{
    float2 p = input.UV * 2.0 - 1.0;
    float d = length(p);
    float t = saturate((d - input.MaskParams.x) * input.MaskParams.y);
    float mask = 1.0 - t * t * (3.0 - 2.0 * t);
    float alpha = saturate(mask * input.MaskParams.z);
    return float4(0.0, 0.0, 0.0, alpha);
}

technique InstancedTech
{
    pass DefaultPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_CircleMask();
    }
}
