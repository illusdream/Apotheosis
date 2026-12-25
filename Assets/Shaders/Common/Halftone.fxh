#ifndef APOTHEOSIS_HALFTONE_FXH
#define APOTHEOSIS_HALFTONE_FXH

// A 界公共世界空间半调工具（纯无分支 SM 3.0；采样器由具体 .fx 按连续寄存器自行绑定，避免 FNA3D D3D12 跳槽）
// 阈值贴图统一约定：灰度值 T ∈ [0.04, 0.96]（PointWrap），T 越小越先亮起（density >= T 时命中）

// 1. 假定能量：Rec.709 感知明度与 Alpha 乘性归零保边，杜绝非预乘 Additive 透明空白爆方框
float EvalAssumedEnergy(float3 rgb, float rawAlpha, float lumaWeight, float alphaWeight)
{
    float luma = saturate(dot(rgb, float3(0.2126, 0.7152, 0.0722)));
    return saturate(rawAlpha * (alphaWeight + lumaWeight * luma));
}

// 2. 能量区间重映射 + 平方收敛：默认 [0.0, 0.50] 映射至 [0, 1] 后平方，energy >= rangeMax 饱和为 1.0（主体 100% 实心无半调）
float RemapHalftoneDensity(float energy, float rangeMin, float rangeMax)
{
    float span = max(rangeMax - rangeMin, 1e-4);
    float u = saturate((energy - rangeMin) / span);
    return u * u;
}

// 3. 世界整数像素锁定半调 Alpha 调制（零泳池滤网 + 软底透 + 最外缘离散星点收干 + baseFloor >= 0.999 无分支退化为原始平滑）
float ApplyWorldHalftoneAlpha(sampler2D halftoneSampler, float2 snappedWorldPos, float halftoneInvSize,
    float3 rgb, float rawAlpha, float lumaWeight, float alphaWeight, float rangeMin, float rangeMax, float baseFloor)
{
    float energy = EvalAssumedEnergy(rgb, rawAlpha, lumaWeight, alphaWeight);
    float density = RemapHalftoneDensity(energy, rangeMin, rangeMax);

    float2 htUv = (floor(snappedWorldPos) + 0.5) * halftoneInvSize;
    float thr = tex2D(halftoneSampler, htUv).r;

    // 高于 rangeMax 强制 100% 实心；过渡带保留 baseFloor 软底透，最外缘随 edgeFade 归零收成离散 1x1 星点
    float hit = saturate(step(thr, density) + step(0.999, density));
    float edgeFade = smoothstep(0.02, 0.20, density);
    float floorA = rawAlpha * saturate(baseFloor) * edgeFade;
    float outA = max(floorA, rawAlpha * hit);

    // 零成本软关闭保护：baseFloor >= 0.999 时严格返回原始 rawAlpha（不受 edgeFade 影响）
    return lerp(outA, rawAlpha, step(0.999, baseFloor));
}

#endif
