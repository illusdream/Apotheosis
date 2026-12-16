float4x4 uTransformMatrix;

// A 界通用几何珠光微粒（2x2 软边 SDF 图集 + 共享珠光 LUT + 世界网格 3主1副 四角双色珠光 + 2px 像素对齐 + 双 Pass）
float uWorldPixelSize;
float uColorGridSize;
float uTintRatio;
float uWhiteCore;
float uBloomIntensity;

texture2D uImage0; // ARealmGeomAtlas.png（256x256 2x2 软边 SDF 灰度图集：0圆/1方/2三角/3四角星，LinearClamp）
sampler2D uSampler0 : register(s0) = sampler_state
{
    Texture = <uImage0>;
};

texture2D uImage1; // ARealmPearlescentLut.png（A 界共享四段珠光循环 1D LUT，LinearWrap；两 Pass 严格连续使用 s0/s1）
sampler2D uSampler1 : register(s1) = sampler_state
{
    Texture = <uImage1>;
};

struct VSInstancedInput
{
    // Stream 0: UnifiedVertex
    float3 Position      : POSITION0;
    float3 Normal        : NORMAL0;
    float4 Color         : COLOR0;
    float2 TexCoord      : TEXCOORD0;
    float4 Custom        : TEXCOORD1;

    // Stream 1: InstanceData (3x4 仿射矩阵 + Color + Custom)
    // InstCustom: [x=seed(0..1), y=shapeIndex(0..3), z=life(0..1), w=brightness(含可选细胞闪烁倍率)]
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position    : POSITION0;
    float4 Color       : COLOR0;    // rgb 含亮度/闪烁倍率，a 含生命周期淡入淡出
    float4 UvWorld     : TEXCOORD0; // [xy=单格 cellUv(0..1), zw=世界坐标 XY]
    float4 InvAxes     : TEXCOORD1; // [xy=invU, zw=invV] 用于无分支 2px 世界像素对齐
    float4 CenterAtlas : TEXCOORD2; // [xy=面片中心世界坐标, zw=2x2 图集单格起点(0 或 0.5)]
    float4 ColorLut    : TEXCOORD3; // [x=primaryT, y=secondaryT, z=副色角cx(0/1), w=副色角cy(0/1)]
};

VSOutput VS_Instanced(VSInstancedInput input)
{
    float seed = input.InstCustom.x;
    float shapeIdx = clamp(floor(input.InstCustom.y + 0.5), 0.0, 3.0);
    float life = saturate(input.InstCustom.z);
    float brightness = max(input.InstCustom.w, 0.0);

    // 提取实例 2D 世界基向量与中心坐标
    float2 uAxis = float2(input.TransformCol0.x, input.TransformCol1.x);
    float2 vAxis = float2(input.TransformCol0.y, input.TransformCol1.y);
    float2 centerWorld = float2(input.TransformCol0.w, input.TransformCol1.w);

    float4 localPos = float4(input.Position, 1.0);
    float worldZ = dot(localPos, input.TransformCol2);
    float2 worldXY = centerWorld + input.Position.x * uAxis + input.Position.y * vAxis;

    // 预计算 2D 基向量逆矩阵对偶轴，供 PS 做无分支 2px 世界像素对齐
    float det = uAxis.x * vAxis.y - uAxis.y * vAxis.x;
    float safeDet = abs(det) > 1e-5 ? det : (det < 0.0 ? -1e-5 : 1e-5);
    float invDet = 1.0 / safeDet;
    float2 invU = float2(vAxis.y, -vAxis.x) * invDet;
    float2 invV = float2(-uAxis.y, uAxis.x) * invDet;

    // 无分支计算 2x2 图集格子起点（0=圆(0,0), 1=方(0.5,0), 2=三角(0,0.5), 3=四角星(0.5,0.5)）
    float cellCol = step(0.5, frac(shapeIdx * 0.5));
    float cellRow = step(1.5, shapeIdx);
    float2 atlasOffset = float2(cellCol * 0.5, cellRow * 0.5);

    // 世界网格 3主1副 四角双色珠光相位（VS 无分支哈希预计算，同区域主色统一不杂乱）
    float2 worldGrid = floor(centerWorld / max(uColorGridSize, 4.0));
    float gridHue = frac(sin(dot(worldGrid, float2(127.1, 311.7))) * 43758.5453);
    float hash2 = frac(sin(dot(worldGrid + seed * 19.37, float2(269.5, 183.3))) * 43758.5453);
    float cornerHash = frac(sin(dot(worldGrid * 0.73 + float2(seed * 53.1, seed * 97.7), float2(419.2, 371.9))) * 43758.5453);

    float primaryT = frac(gridHue + (seed - 0.5) * 0.16);
    float secondaryT = frac(primaryT + 0.24 + hash2 * 0.10);

    float cornerIdx = floor(cornerHash * 4.0);
    float secCx = step(0.5, frac(cornerIdx * 0.5));
    float secCy = step(1.5, cornerIdx);

    // 生命周期淡入淡出与亮度倍率在 VS 预乘至顶点色
    float lifeFade = smoothstep(0.0, 0.08, life) * (1.0 - smoothstep(0.62, 1.0, life));
    float4 baseCol = input.Color * input.InstColor;

    VSOutput output;
    output.Position = mul(float4(worldXY, worldZ, 1.0), uTransformMatrix);
    output.Color = float4(baseCol.rgb * brightness, baseCol.a * lifeFade);
    output.UvWorld = float4(input.TexCoord, worldXY);
    output.InvAxes = float4(invU, invV);
    output.CenterAtlas = float4(centerWorld, atlasOffset);
    output.ColorLut = float4(primaryT, secondaryT, secCx, secCy);
    return output;
}

void EvaluatePearlParticle(VSOutput input, out float mask, out float whiteBlend, out float3 softPearl, out float3 finalPearl, out float3 coolWhite)
{
    // 1. 无分支 2px 世界像素对齐（中心差值法）
    float useSnap = step(0.25, uWorldPixelSize);
    float safePx = max(uWorldPixelSize, 0.25);
    float2 snappedWorld = (floor(input.UvWorld.zw / safePx) + 0.5) * safePx;
    float2 relWorld = snappedWorld - input.CenterAtlas.xy;
    float2 snappedUv = float2(dot(relWorld, input.InvAxes.xy), dot(relWorld, input.InvAxes.zw)) + 0.5;
    float2 cellUv = lerp(input.UvWorld.xy, snappedUv, useSnap);

    float inBounds = step(0.0, cellUv.x) * step(cellUv.x, 1.0) * step(0.0, cellUv.y) * step(cellUv.y, 1.0);
    clip(inBounds - 0.5);

    // 2. 单格安全 clamp 映射至 2x2 软边 SDF 图集（杜绝相邻形态串格）
    float2 safeCellUv = clamp(cellUv, float2(0.015, 0.015), float2(0.985, 0.985));
    float2 atlasUv = input.CenterAtlas.zw + safeCellUv * 0.5;
    mask = tex2D(uSampler0, atlasUv).r;
    clip(mask - 0.008);

    // 3. 3主1副 四角双线性珠光混合 + 轻度克制伽马色相提纯（1.35，对齐切口冷瓷白底 + 克制珠光质感）
    float3 rawPrimary = tex2D(uSampler1, float2(input.ColorLut.x, 0.5)).rgb;
    float3 rawSecondary = tex2D(uSampler1, float2(input.ColorLut.y, 0.5)).rgb;

    float rawSecWeight = lerp(1.0 - cellUv.x, cellUv.x, input.ColorLut.z) * lerp(1.0 - cellUv.y, cellUv.y, input.ColorLut.w);
    float secWeight = saturate(rawSecWeight * 1.45);
    float3 dualCornerRgb = lerp(rawPrimary, rawSecondary, secWeight);

    float3 vividPearl = pow(max(dualCornerRgb, 1e-4), 1);

    // 温和冷瓷白中心（36%）+ 克制四段珠光外圈，杜绝糖果色感与死白过曝
    coolWhite = float3(0.96, 0.98, 1.00);
    softPearl = lerp(coolWhite, vividPearl, saturate(uTintRatio));
    whiteBlend = smoothstep(saturate(uWhiteCore), 0.96, mask);
    finalPearl = lerp(softPearl, coolWhite, whiteBlend * 0.46);
}

float4 PS_PearlMain(VSOutput input) : COLOR0
{
    float mask;
    float whiteBlend;
    float3 softPearl;
    float3 finalPearl;
    float3 coolWhite;
    EvaluatePearlParticle(input, mask, whiteBlend, softPearl, finalPearl, coolWhite);

    float alpha = saturate(mask * input.Color.a);
    clip(alpha - 0.004);

    // BlendState.Additive (SourceAlpha, One) 非预乘输出，不做硬提亮避免三通道顶爆截断成纯白
    return float4(finalPearl * input.Color.rgb, alpha);
}

float4 PS_PearlBloom(VSOutput input) : COLOR0
{
    float mask;
    float whiteBlend;
    float3 softPearl;
    float3 finalPearl;
    float3 coolWhite;
    EvaluatePearlParticle(input, mask, whiteBlend, softPearl, finalPearl, coolWhite);

    float bloomAlpha = saturate(pow(saturate(mask), 1.15) * input.Color.a);
    clip(bloomAlpha - 0.004);

    // 柔和 softPearl 驱动通透珠光微晕，中心白核权重压至 25% 避免顶爆回白点
    float coreBloomWeight = lerp(1.0, 0.25, whiteBlend) * 2.5;
    float3 bloomTint = lerp(softPearl, coolWhite, whiteBlend * 0.15);
    float3 bloomRgb = bloomTint * input.Color.rgb * (max(uBloomIntensity, 0.0) * coreBloomWeight);
    return float4(bloomRgb, bloomAlpha);
}

technique InstancedTech
{
    pass MainPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PearlMain();
    }

    pass BloomPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PearlBloom();
    }
}
