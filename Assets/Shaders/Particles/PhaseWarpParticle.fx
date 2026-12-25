float4x4 uTransformMatrix;

// A 界小范围相位折跃「空间切口」特效（单切口双 Pass：光之驱逐序列帧 + 1px 世界像素对齐 + BiDirDiagBayer 4x4 公共半调 + 两侧向中心随机消融）
float uWorldPixelSize;
float uWhiteCore;
float uIridWeight;
float uBloomIntensity;
float uOpacity;
float uShortAxisShrinkPow;
float uStaticRadius;
float uFlowTransition;
float uRadialWarpStrength;
float uFlowSpeed;
float uNoiseScale;
float uDissolveStart;
float uDissolveNoiseWeight;
float uTotalAtlasFrames;
float uAnimFrameCount;

// 世界空间半调调制参数（由 ../Common/Halftone.fxh 评估；uHalftoneFloor >= 1.0 时无分支退化为纯平滑）
float uHalftoneInvSize;
float uHalftoneLumaWeight;
float uHalftoneAlphaWeight;
float uHalftoneRangeMin;
float uHalftoneRangeMax;
float uHalftoneFloor;

#include "../Common/Halftone.fxh"

texture2D uImage0; // 原版光之驱逐弹幕序列帧 Projectile_974（171x702 共 13 帧垂直排列，水平长轴，取 Alpha 轮廓遮罩，LinearClamp）
sampler2D uSampler0 : register(s0) = sampler_state
{
    Texture = <uImage0>;
};

texture2D uImage1; // 四方连续无缝 RGBA FBM 噪声图（LinearWrap，PS 单次采样一图三用）
sampler2D uSampler1 : register(s1) = sampler_state
{
    Texture = <uImage1>;
};

texture2D uImage2; // A 界共享四段珠光循环 1D LUT（ARealmPearlescentLut.png，LinearWrap；BloomPass 连续使用 s0/s1/s2）
sampler2D uSampler2 : register(s2) = sampler_state
{
    Texture = <uImage2>;
};

texture2D uImage3; // A 界定制无缝半调阈值图（Halftone_BiDirDiagBayer_4x4.png，PointWrap；MainPass 连续使用 s0/s1/s2/s3）
sampler2D uSampler3 : register(s3) = sampler_state
{
    Texture = <uImage3>;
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
    // InstCustom: [x=随机种子(0..1), y=Life(0..1), z=flowDir(+1起点向内收束 / -1落点向外流动), w=保留]
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position      : POSITION0;
    float4 Color         : COLOR0;
    float4 UvWorld       : TEXCOORD0; // [xy=单帧局部 UV, zw=世界坐标 XY]
    float4 WarpData      : TEXCOORD1; // [x=seed, y=life, z=flowDir, w=aspectRatio(短轴/长轴，保证中心静止圆为正圆)]
    float4 InvAxes       : TEXCOORD2; // [xy=invU, zw=invV] 用于 1px 世界像素对齐反算局部 UV
    float2 Center        : TEXCOORD3; // 切口面片中心世界坐标
    float4 FrameDissolve : TEXCOORD4; // [x=frameOffsetV, y=frameScaleV, z=dissolveStep, w=lifeAlpha]
};

// 在 VS 预计算长轴定长、仅短轴收缩的缩放曲线与生命周期透明度包络
void EvalSlashEnvelope(float life, float flowDir, out float2 animScale, out float lifeAlpha)
{
    float t = saturate(life);
    float shrinkPow = max(uShortAxisShrinkPow, 0.25);

    if (flowDir > 0.0)
    {
        // 起点（Departure）：长轴全程锁定 1.0 不缩短，短轴向中轴较快压扁闭合
        float shortScale = max(pow(saturate(1.0 - t), shrinkPow), 0.04);
        animScale = float2(1.0, shortScale);
        float fadeIn = lerp(0.75, 1.0, smoothstep(0.0, 0.06, t));
        float fadeOut = 1.0 - smoothstep(0.78, 1.0, t);
        lifeAlpha = fadeIn * fadeOut;
    }
    else
    {
        // 落点（Arrival）：开场 ~1 帧瞬张至全长后长轴锁定 1.0 不再变短，短轴撑开后单向平稳收缩缝合
        float longScale = lerp(0.85, 1.0, smoothstep(0.0, 0.06, t));
        float openY = lerp(0.35, 1.0, smoothstep(0.0, 0.10, t));
        float closeT = saturate((t - 0.08) / 0.92);
        float closeY = pow(saturate(1.0 - closeT), shrinkPow);
        float shortScale = max(openY * closeY, 0.04);
        animScale = float2(longScale, shortScale);
        float fadeIn = smoothstep(0.0, 0.08, t);
        float fadeOut = 1.0 - smoothstep(0.80, 1.0, t);
        lifeAlpha = fadeIn * fadeOut;
    }
}

VSOutput VS_Instanced(VSInstancedInput input)
{
    float seed = input.InstCustom.x;
    float life = saturate(input.InstCustom.y);
    float flowDir = input.InstCustom.z >= 0.0 ? 1.0 : -1.0;

    float2 animScale;
    float lifeAlpha;
    EvalSlashEnvelope(life, flowDir, animScale, lifeAlpha);

    // 提取实例 2D 世界基向量（local X = 切口长轴 84px，local Y = 切口短轴 28px）
    float2 uAxisBase = float2(input.TransformCol0.x, input.TransformCol1.x);
    float2 vAxisBase = float2(input.TransformCol0.y, input.TransformCol1.y);
    float2 uAxis = uAxisBase * animScale.x;
    float2 vAxis = vAxisBase * animScale.y;

    // 预计算当前短轴/长轴世界等比系数，使 PS 中中心静止圆严格保持世界正圆不随短轴压扁
    float worldLenX = max(length(uAxis), 1e-4);
    float worldLenY = length(vAxis);
    float aspectRatio = worldLenY / worldLenX;

    float2 centerWorld = float2(input.TransformCol0.w, input.TransformCol1.w);
    float4 localPos = float4(input.Position, 1.0);
    float worldZ = dot(localPos, input.TransformCol2);
    float2 worldXY = centerWorld + input.Position.x * uAxis + input.Position.y * vAxis;

    // 预计算缩放后 2D 基向量逆矩阵对偶轴，供 PS 做无分支 1px 世界像素对齐
    float det = uAxis.x * vAxis.y - uAxis.y * vAxis.x;
    float safeDet = abs(det) > 1e-5 ? det : (det < 0.0 ? -1e-5 : 1e-5);
    float invDet = 1.0 / safeDet;
    float2 invU = float2(vAxis.y, -vAxis.x) * invDet;
    float2 invV = float2(-uAxis.y, uAxis.x) * invDet;

    // 在 VS 预计算序列帧 V 区间与消融 step 进度（PS 零除法）
    float totalFrames = max(floor(uTotalAtlasFrames + 0.5), 1.0);
    float animFrames = clamp(floor(uAnimFrameCount + 0.5), 1.0, totalFrames);
    float frameIndex = min(floor(life * animFrames), animFrames - 1.0);
    float frameScaleV = 1.0 / totalFrames;
    float frameOffsetV = frameIndex * frameScaleV;
    float dissolveStep = saturate((life - uDissolveStart) / max(1.0 - uDissolveStart, 1e-4));

    VSOutput output;
    output.Position = mul(float4(worldXY, worldZ, 1.0), uTransformMatrix);
    output.Color = input.Color * input.InstColor;
    output.UvWorld = float4(input.TexCoord, worldXY);
    output.WarpData = float4(seed, life, flowDir, aspectRatio);
    output.InvAxes = float4(invU, invV);
    output.Center = centerWorld;
    output.FrameDissolve = float4(frameOffsetV, frameScaleV, dissolveStep, lifeAlpha);
    return output;
}

// 核心评估：零动态分支、零 atan2、仅 3 次 tex2D（s1 噪声 + s0 光之驱逐单帧安全采样 + s2 A 界共享珠光 LUT）
void EvaluateSpaceSlash(VSOutput input, out float2 snappedWorld, out float effectiveMask, out float whiteCoreMask, out float dissolveEdgeGlow, out float3 pearlColor, out float3 coolWhite)
{
    // 1. 无分支 1px 世界像素对齐（中心差值法）
    float useSnap = step(0.25, uWorldPixelSize);
    float safePx = max(uWorldPixelSize, 0.25);
    snappedWorld = (floor(input.UvWorld.zw / safePx) + 0.5) * safePx;
    float2 relWorld = snappedWorld - input.Center;
    float2 snappedUv = float2(dot(relWorld, input.InvAxes.xy), dot(relWorld, input.InvAxes.zw)) + 0.5;
    float2 frameUv = lerp(input.UvWorld.xy, snappedUv, useSnap);

    float inBounds = step(0.0, frameUv.x) * step(frameUv.x, 1.0) * step(0.0, frameUv.y) * step(frameUv.y, 1.0);
    clip(inBounds - 0.5);

    float2 centered = (frameUv - 0.5) * 2.0; // x = 切口长轴 [-1, 1], y = 切口短轴 [-1, 1]
    float edgeGuard = 1.0 - smoothstep(0.90, 1.0, max(abs(centered.x), abs(centered.y)));
    clip(edgeGuard - 0.002);

    // 2. 等比世界半径与单次硬件 rsqrt 放射向量（零 atan2、零 sqrt；中心静止圆保持正圆不随短轴压扁）
    float seed = input.WarpData.x;
    float life = input.WarpData.y;
    float flowDir = input.WarpData.z;
    float aspectRatio = input.WarpData.w;

    float2 isoCentered = float2(centered.x, centered.y * aspectRatio);
    float rSq = dot(isoCentered, isoCentered);
    float invR = rsqrt(rSq + 1e-6);
    float isoR = rSq * invR;
    float2 radialDir = isoCentered * invR;

    // 圆内（isoR <= uStaticRadius）flowZone == 0 完全静止，圆外平滑过渡至 1.0
    float flowZone = smoothstep(uStaticRadius, uStaticRadius + max(uFlowTransition, 1e-4), isoR);

    // 3. 仅采样 1 次 SeamlessFbmNoise（s1）：.r 放射撕扯/消融，.g 珠光虹彩色相，.b 能量起伏/消融微细节
    float2 seedOffset = float2(seed * 2.13, seed * 3.71);
    float2 noiseUv = isoCentered * uNoiseScale + radialDir * (life * uFlowSpeed * flowZone * flowDir) + seedOffset;
    float3 noiseRgb = tex2D(uSampler1, noiseUv).rgb;

    // 4. 两侧向中心 FBM 消融：保持原轮廓外缘 Early clip 不增肥，仅在内侧 0..0.06 极窄前缘柔化以配合半调收干为 1x1 离散星点
    float dissolveStep = input.FrameDissolve.z;
    float dissolveActive = step(0.001, dissolveStep);
    float edgeToCenter = saturate(1.0 - abs(centered.x));
    float fbmMix = lerp(noiseRgb.r, noiseRgb.b, 0.25);
    float dissolveField = edgeToCenter * lerp(1.0 - saturate(uDissolveNoiseWeight), 1.0, fbmMix);
    float dissolveMargin = dissolveField - dissolveStep;
    float dissolveKeep = lerp(1.0, step(0.0, dissolveMargin), dissolveActive);
    clip(dissolveKeep - 0.5);
    float dissolveSoft = lerp(1.0, smoothstep(0.0, 0.06, dissolveMargin), dissolveActive);
    dissolveEdgeGlow = dissolveActive * (1.0 - smoothstep(0.0, 0.08, dissolveMargin));

    // 5. 外侧沿放射线叠加 FBM UV 扰动，先在单帧安全区 [0.002..0.998]x[0.012..0.988] clamp 再映射图集 V（杜绝跨帧串帧）
    float2 warpedFrameUv = frameUv + radialDir * ((noiseRgb.r - 0.5) * uRadialWarpStrength * flowZone);
    float2 clampedFrameUv = clamp(warpedFrameUv, float2(0.002, 0.012), float2(0.998, 0.988));
    float2 atlasUv = float2(clampedFrameUv.x, input.FrameDissolve.x + clampedFrameUv.y * input.FrameDissolve.y);

    // 仅取 Projectile_974 的 Alpha 轮廓遮罩（避免原版贴图自带绿底污染 A 界珠光虹彩）
    float shape = tex2D(uSampler0, atlasUv).a;
    clip(shape - 0.004);

    // 6. 白底珠光虹彩着色：中心圆稳固锐利，中脊保持冷白主核，宽体与外缘呈现四段珠光虹彩
    float energyMod = lerp(1.0, lerp(0.80, 1.22, noiseRgb.b), flowZone);
    float coreLock = smoothstep(0.55, 0.95, shape);
    effectiveMask = saturate(shape * lerp(energyMod, 1.0, coreLock)) * edgeGuard * dissolveSoft;
    clip(effectiveMask - 0.004);

    float coreThreshold = saturate(1.0 - saturate(uWhiteCore));
    float spineWeight = 1.0 - saturate(abs(centered.y) * 0.42 + isoR * 0.20);
    whiteCoreMask = smoothstep(coreThreshold, min(coreThreshold + 0.24, 0.999), effectiveMask * spineWeight);
    whiteCoreMask = saturate(whiteCoreMask + dissolveEdgeGlow * 0.55);

    float iridPhase = isoR * 0.75 + dot(radialDir, float2(0.35, 0.22)) + noiseRgb.g * 0.65 - life * 0.55 * flowDir * flowZone + seed * 1.37;
    float3 iridRaw = tex2D(uSampler2, float2(iridPhase, 0.5)).rgb;
    float iridLuma = dot(iridRaw, float3(0.2126, 0.7152, 0.0722));
    float satBoost = clamp(0.85 + 0.15 * uIridWeight, 0.0, 1.35);
    pearlColor = saturate(lerp(iridLuma.xxx, iridRaw, satBoost));
    coolWhite = float3(0.95, 0.98, 1.00);
}

float4 PS_PhaseWarpMain(VSOutput input) : COLOR0
{
    float2 snappedWorld;
    float effectiveMask;
    float whiteCoreMask;
    float dissolveEdgeGlow;
    float3 pearlColor;
    float3 coolWhite;
    EvaluateSpaceSlash(input, snappedWorld, effectiveMask, whiteCoreMask, dissolveEdgeGlow, pearlColor, coolWhite);

    // Additive 满亮度通透切口：先计算原始遮罩 Alpha 与冷白珠光色，再通过公共 Halftone.fxh 做边缘半调收干
    float opacity = saturate(uOpacity);
    float rawAlpha = saturate(effectiveMask * input.FrameDissolve.w * input.Color.a * opacity);
    clip(rawAlpha - 0.002);

    // 白底珠光虹彩 + 消融前缘轻微冷白亮边
    float iridBlend = saturate((1.0 - whiteCoreMask) * (0.45 * max(uIridWeight, 0.0)));
    float3 baseRgb = lerp(coolWhite, pearlColor, iridBlend);
    baseRgb = lerp(baseRgb, coolWhite, whiteCoreMask * 0.92);
    float3 finalRgb = baseRgb * input.Color.rgb * (lerp(0.96, 1.16, whiteCoreMask) + dissolveEdgeGlow * 0.24);

    float outAlpha = ApplyWorldHalftoneAlpha(uSampler3, snappedWorld, uHalftoneInvSize, finalRgb, rawAlpha,
        uHalftoneLumaWeight, uHalftoneAlphaWeight, uHalftoneRangeMin, uHalftoneRangeMax, uHalftoneFloor);
    clip(outAlpha - 0.002);

    // BlendState.Additive (SourceAlpha, One) 非预乘输出，避免 alpha² 二次变暗
    return float4(finalRgb, outAlpha);
}

float4 PS_PhaseWarpBloom(VSOutput input) : COLOR0
{
    float2 snappedWorld;
    float effectiveMask;
    float whiteCoreMask;
    float dissolveEdgeGlow;
    float3 pearlColor;
    float3 coolWhite;
    EvaluateSpaceSlash(input, snappedWorld, effectiveMask, whiteCoreMask, dissolveEdgeGlow, pearlColor, coolWhite);

    float bloomAlpha = saturate(pow(saturate(effectiveMask), 1.35) * input.FrameDissolve.w * input.Color.a);
    clip(bloomAlpha - 0.002);

    // 高彩珠光强外晕 + 极低白核亮度（纯白核压至 10% 几乎不混白，中心不糊成白团、外圈珠光高亮度发散）
    float coreBloomWeight = lerp(1, 0.10, whiteCoreMask) * 2;
    float3 bloomTint = lerp(pearlColor * 1.18, coolWhite, saturate(whiteCoreMask * 0.01 + dissolveEdgeGlow * 0.06));
    float3 bloomRgb = bloomTint * input.Color.rgb * (max(uBloomIntensity, 0.0) * coreBloomWeight * saturate(uOpacity));
    return float4(bloomRgb, bloomAlpha);
}

technique InstancedTech
{
    pass MainPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PhaseWarpMain();
    }

    pass BloomPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PhaseWarpBloom();
    }
}
