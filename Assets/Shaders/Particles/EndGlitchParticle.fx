float4x4 uTransformMatrix;

// 世界网格重定位、终焉撕裂几何、RGB 三原色差错位与 life 步进消融
float uGridSize;
float uChromaticOffsetPx;
float uChromaticYScale;
float uChromaticAlpha;
float uChromaticRowThreshold;
float2 uPixelGrid;
float uShearStrength;
float uOverloadRatio;
float uDissolveStart;
float3 uVoidColor;
float3 uDarkMaroonColor;
float3 uCrimsonColor;
float3 uOverloadColor;
float3 uCrimsonBloomColor;
float3 uOverloadBloomColor;
float3 uPosColor;
float3 uNegColor;

struct VSInstancedInput
{
    // Stream 0: UnifiedVertex
    float3 Position      : POSITION0;
    float3 Normal        : NORMAL0;
    float4 Color         : COLOR0;
    float2 TexCoord      : TEXCOORD0;
    float4 Custom        : TEXCOORD1;

    // Stream 1: InstanceData (3x4 仿射矩阵 + Color + Custom)
    // InstCustom: [x=粒子种子(0..1), y=Life(0..1), z=保留, w=保留]
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position    : POSITION0;
    float4 Color       : COLOR0;
    float4 UvInfo      : TEXCOORD0; // [xy=已映射内区uvC, zw=已缩放uvOff]
    float4 StateInfo   : TEXCOORD1; // [x=cellSeed, y=dissolveT, z=overloadCut, w=subColorSeed]
    float4 ShardPose   : TEXCOORD2; // [xy=shardCenter, z=cosA, w=sinA]
    float4 ShardInvExt : TEXCOORD3; // [x=invExtXPos, y=invExtXNeg, z=invExtYPos, w=invExtYNeg]
    float4 CutLpOff    : TEXCOORD4; // [xy=预计算cutVec, zw=预旋转lpOff]
    float4 SubBoxA     : TEXCOORD5; // [xy=subMinA, zw=subMaxA]
    float4 SubBoxB     : TEXCOORD6; // [xy=subMinB, zw=subMaxB] (未激活时退化为空盒)
    float4 ThreadInfo  : TEXCOORD7; // [x=threadRow, y=threadMinX, z=threadMaxX, w=threadTier(2或3)]
};

float hash11(float p)
{
    p = frac(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return frac(p);
}

float2 hash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

float3 hash23(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return frac((p3.xxy + p3.yzz) * p3.zyx);
}

float hash31(float3 p3)
{
    p3 = frac(p3 * 0.1031);
    p3 += dot(p3, p3.zyx + 31.32);
    return frac((p3.x + p3.y) * p3.z);
}

float4 hash24(float2 p)
{
    float4 p4 = frac(float4(p.xyxy) * float4(0.1031, 0.1030, 0.0973, 0.1099));
    p4 += dot(p4, p4.wzxy + 33.33);
    return frac((p4.xxyz + p4.yzzw) * p4.zywx);
}

float boxMask(float2 p, float2 bMin, float2 bMax)
{
    float2 inside = step(bMin, p) * step(p, bMax);
    return inside.x * inside.y;
}

// 极简向量化局部裂片 SDF（零除法、零旋转，约 5 条 ALU 指令）
float EvalShardDistLocal(float2 lp, float4 invExt, float2 cutVec)
{
    float2 ext = lerp(invExt.yw, invExt.xz, step(0.0, lp));
    return max(dot(abs(lp), ext), dot(lp, cutVec) - 1.12);
}

VSOutput VS_Instanced(VSInstancedInput input)
{
    float4 localPos = float4(input.Position, 1.0);
    float3 worldPos = float3(
        dot(localPos, input.TransformCol0),
        dot(localPos, input.TransformCol1),
        dot(localPos, input.TransformCol2));

    // 对粒子中心按世界正方形网格区隔，保留顶点相对中心偏移防面片撕裂
    float2 centerWorld = float2(input.TransformCol0.w, input.TransformCol1.w);
    float2 vertexOffset = worldPos.xy - centerWorld;

    float gridSize = max(uGridSize, 1.0);
    float2 cellIndex = floor(centerWorld / gridSize);
    float2 cellCenter = (cellIndex + 0.5) * gridSize;

    // 联合网格索引与粒子种子哈希，派生随机向量（长度 <= 网格宽高一半）与片元状态种子
    float3 stateKey = float3(cellIndex, input.InstCustom.x * 137.508);
    float hAngle = hash31(stateKey);
    float hRadius = hash31(stateKey + float3(19.19, 47.73, 11.31));
    float cellSeed = hash31(stateKey + float3(73.17, 29.41, 53.83));

    float angle = hAngle * 6.2831853;
    float2 randDir = float2(cos(angle), sin(angle));
    float randLen = sqrt(hRadius) * (gridSize * 0.5);
    float2 snappedCenter = cellCenter + randDir * randLen;

    float3 finalWorldPos = float3(snappedCenter + vertexOffset, worldPos.z);

    // 将随机向量 Y 分量压扁后归一化，使色差以水平撕裂错位为主且像素厚度恒定
    float2 chromDirRaw = float2(randDir.x, randDir.y * uChromaticYScale);
    float chromLen = length(chromDirRaw);
    float2 chromDir = chromLen > 1e-4 ? (chromDirRaw / chromLen) : float2(1.0, 0.0);

    // 提取面片 2D 逆基向量，将世界像素级色差偏移无损投影至局部 UV 空间
    float2 uAxis = float2(input.TransformCol0.x, input.TransformCol1.x);
    float2 vAxis = float2(input.TransformCol0.y, input.TransformCol1.y);
    float det = uAxis.x * vAxis.y - uAxis.y * vAxis.x;
    float safeDet = abs(det) > 1e-5 ? det : (det < 0.0 ? -1e-5 : 1e-5);
    float invDet = 1.0 / safeDet;
    float2 invU = float2(vAxis.y, -vAxis.x) * invDet;
    float2 invV = float2(-uAxis.y, uAxis.x) * invDet;

    float2 worldChromatic = chromDir * uChromaticOffsetPx;
    float2 localUvOffset = float2(dot(worldChromatic, invU), dot(worldChromatic, invV));

    // 在 VS 预计算内区映射、斜切旋转、倒数半轴、cutVec、lpOff、副碎块 AABB 与裂丝参数
    float2 pad = clamp(abs(localUvOffset), 0.0, 0.22);
    float2 invSpan = 1.0 / max(1.0 - 2.0 * pad, 0.1);
    float2 uvC = (input.TexCoord - pad) * invSpan;
    float2 uvOff = localUvOffset * invSpan;

    float2 qGrid = max(floor(uPixelGrid), float2(8.0, 8.0));
    float2 invGrid = 1.0 / qGrid;

    float4 sA = hash24(float2(cellSeed * 17.31 + 3.1, cellSeed * 41.73 + 9.7));
    float4 sB = hash24(float2(cellSeed * 67.19 + 5.3, cellSeed * 23.47 + 1.9));
    float2 shardCenter = float2(0.5, 0.5) + (sA.xy - 0.5) * float2(0.10, 0.10);
    float slashAng = (sA.z - 0.5) * 1.24;
    float cosA = cos(slashAng);
    float sinA = sin(slashAng);

    // 略微扩大裂片在有效 UV 中的占比以降低 Quad 空白过绘制
    float2 halfExt = float2(lerp(0.31, 0.46, sA.w), lerp(0.15, 0.26, sB.x));
    float asymXNeg = lerp(0.65, 1.35, sB.y);
    float asymYNeg = lerp(0.60, 1.38, sB.z);
    float invExtY = 1.0 / halfExt.y;
    float cutSign = sB.w > 0.5 ? 1.0 : -1.0;
    float2 cutVec = float2(0.55 * cutSign * invExtY, 1.15 * invExtY);
    float2 lpOff = float2(uvOff.x * cosA + uvOff.y * sinA, -uvOff.x * sinA + uvOff.y * cosA);

    float4 subA = hash24(float2(cellSeed * 91.3 + 4.7, cellSeed * 37.9 + 8.3));
    float2 subSizeA = float2(lerp(0.13, 0.25, subA.z), lerp(0.09, 0.15, subA.w));
    float2 subMinA = floor(float2(lerp(0.04, 0.96 - subSizeA.x, subA.x), lerp(0.06, 0.94 - subSizeA.y, subA.y)) * qGrid) * invGrid;
    float2 subMaxA = subMinA + max(floor(subSizeA * qGrid + 0.5), float2(3.0, 2.0)) * invGrid;

    float4 subB = hash24(float2(cellSeed * 43.9 + 11.1, cellSeed * 79.3 + 2.9));
    float2 subSizeB = float2(lerp(0.09, 0.19, subB.z), lerp(0.07, 0.11, subB.w));
    float2 subMinB = floor(float2(lerp(0.05, 0.95 - subSizeB.x, subB.x), lerp(0.08, 0.92 - subSizeB.y, subB.y)) * qGrid) * invGrid;
    float2 subMaxB = subMinB + max(floor(subSizeB * qGrid + 0.5), float2(2.0, 2.0)) * invGrid;
    if (subB.w < 0.42)
    {
        subMinB = float2(2.0, 2.0);
        subMaxB = float2(-1.0, -1.0);
    }

    float dissolveStart = clamp(uDissolveStart, 0.0, 0.95);
    float dissolveT = saturate((saturate(input.InstCustom.y) - dissolveStart) / max(1.0 - dissolveStart, 0.001));
    float overloadCut = 1.0 - saturate(uOverloadRatio);

    float threadRow = floor(lerp(0.20, 0.80, hash11(cellSeed * 31.7 + 2.3)) * qGrid.y);
    float threadMinX = lerp(0.03, 0.26, subA.x);
    float threadMaxX = lerp(0.74, 0.97, subB.x);
    float threadTier = (subA.z >= overloadCut) ? 3.0 : 2.0;

    VSOutput output;
    output.Position = mul(float4(finalWorldPos, 1.0), uTransformMatrix);
    output.Color = input.Color * input.InstColor;
    output.UvInfo = float4(uvC, uvOff);
    output.StateInfo = float4(cellSeed, dissolveT, overloadCut, subA.z);
    output.ShardPose = float4(shardCenter, cosA, sinA);
    output.ShardInvExt = float4(1.0 / halfExt.x, 1.0 / (halfExt.x * asymXNeg), invExtY, invExtY / asymYNeg);
    output.CutLpOff = float4(cutVec, lpOff);
    output.SubBoxA = float4(subMinA, subMaxA);
    output.SubBoxB = float4(subMinB, subMaxB);
    output.ThreadInfo = float4(threadRow, threadMinX, threadMaxX, threadTier);
    return output;
}

float4 PS_GlitchMain(VSOutput input) : COLOR0
{
    float2 uv = input.UvInfo.xy;
    if (uv.x < 0.0 || uv.x >= 1.0 || uv.y < 0.0 || uv.y >= 1.0)
        clip(-1.0);

    float cellSeed = input.StateInfo.x;
    float dissolveT = input.StateInfo.y;
    float overloadCut = input.StateInfo.z;
    float baseAlpha = saturate(input.Color.a);

    float2 qGrid = max(floor(uPixelGrid), float2(8.0, 8.0));
    float2 invGrid = 1.0 / qGrid;
    float2 cell = floor(uv * qGrid);
    float2 p = (cell + 0.5) * invGrid;

    // 整段 PS 仅 1x hash24 + 1x hash23 + 1x hash22（较之前 7x hash24 减少约 70% 哈希 ALU）
    float bandId = floor(cell.y * 0.45);
    float4 rBand = hash24(float2(cellSeed * 53.7 + bandId * 11.3, bandId * 27.9 + cellSeed * 13.1));
    float2 chunk = floor(cell * float2(0.3333333, 0.5));
    float3 chunkRand = hash23(float2(chunk.x * 17.3 + cellSeed * 101.3, chunk.y * 31.7 + cellSeed * 67.7));
    float2 pixRand = hash22(float2(cell.x * 13.7 + cellSeed * 59.1, cell.y * 29.1 + cellSeed * 83.9));

    float dissolveNoise = lerp(chunkRand.z, pixRand.x, 0.28);
    float alive = step(dissolveT, dissolveNoise);
    clip(alive - 0.5);

    // 1 次中心剪切与旋转坐标，正负色差直接复用局部坐标 lp ± lpOff 与 p ± uvOff（零额外哈希与旋转）
    float bandTear = step(0.52, rBand.x);
    float shearAmt = (rBand.y - 0.5) * 0.34 * bandTear * uShearStrength;
    float2 d = float2(p.x + shearAmt, p.y) - input.ShardPose.xy;
    float2 lp = float2(d.x * input.ShardPose.z + d.y * input.ShardPose.w, -d.x * input.ShardPose.w + d.y * input.ShardPose.z);

    float shardDist = EvalShardDistLocal(lp, input.ShardInvExt, input.CutLpOff.xy);
    float chunkCutout = saturate(step(0.14, chunkRand.x) + step(shardDist, 0.65));
    float shardMask = step(shardDist, 1.0) * chunkCutout;

    float subMaskA = boxMask(p, input.SubBoxA.xy, input.SubBoxA.zw) * step(1.06, shardDist);
    float subMaskB = boxMask(p, input.SubBoxB.xy, input.SubBoxB.zw) * step(1.08, shardDist);
    float threadMask = step(abs(cell.y - input.ThreadInfo.x), 0.25) * step(input.ThreadInfo.y, p.x) * step(p.x, input.ThreadInfo.z);
    float debrisMask = step(1.08, shardDist) * step(shardDist, 1.52) * step(0.972, pixRand.y);

    float mCenter = max(max(shardMask, max(subMaskA, subMaskB)), max(threadMask, debrisMask));

    // 解析式正负色差边缘检测：复用中心行门控与裂片局部坐标系，零额外哈希
    float chromaGate = step(uChromaticRowThreshold, rBand.z) * (1.0 - mCenter);
    float2 uvOff = input.UvInfo.zw;
    float2 lpOff = input.CutLpOff.zw;

    float dPos = EvalShardDistLocal(lp - lpOff, input.ShardInvExt, input.CutLpOff.xy);
    float posHit = max(step(dPos, 1.0), max(boxMask(p - uvOff, input.SubBoxA.xy, input.SubBoxA.zw), boxMask(p - uvOff, input.SubBoxB.xy, input.SubBoxB.zw)));
    float dNeg = EvalShardDistLocal(lp + lpOff, input.ShardInvExt, input.CutLpOff.xy);
    float negHit = max(step(dNeg, 1.0), max(boxMask(p + uvOff, input.SubBoxA.xy, input.SubBoxA.zw), boxMask(p + uvOff, input.SubBoxB.xy, input.SubBoxB.zw)));

    float posEdge = posHit * chromaGate;
    float negEdge = negHit * chromaGate;
    float edgeMask = max(posEdge, negEdge);
    float mainAlpha = max(mCenter, edgeMask * saturate(uChromaticAlpha)) * baseAlpha;
    clip(mainAlpha - 0.001);

    // 中心主体四阶黑红着色
    float tier = 0.0;
    if (shardMask > 0.5)
    {
        bool onOuterRim = (shardDist >= 0.77);
        bool onTearEdge = (bandTear > 0.5 && shardDist >= 0.64 && ((rBand.y > 0.5 && lp.x > 0.0) || (rBand.y <= 0.5 && lp.x < 0.0)));
        if (onOuterRim || onTearEdge)
            tier = (onTearEdge || rBand.w >= overloadCut) ? 3.0 : 2.0;
        else
            tier = (chunkRand.y > 0.78) ? 1.0 : 0.0;
    }
    else if (subMaskA > 0.5 || subMaskB > 0.5)
    {
        float subKey = (subMaskA > 0.5) ? input.StateInfo.w : frac(input.StateInfo.w * 3.71 + 0.29);
        float subEdgeY = (subMaskA > 0.5) ? (p.y - input.SubBoxA.y) : (p.y - input.SubBoxB.y);
        if (subKey < 0.42)
            tier = (subEdgeY <= invGrid.y * 1.05) ? 2.0 : 0.0;
        else
            tier = (subKey >= overloadCut) ? 3.0 : 2.0;
    }
    else if (threadMask > 0.5)
    {
        tier = input.ThreadInfo.w;
    }
    else
    {
        tier = (pixRand.x >= overloadCut) ? 3.0 : 2.0;
    }

    if (dissolveT > 0.001 && (dissolveNoise - dissolveT) < 0.12)
        tier = max(tier, 2.0);

    float3 bodyMain = uVoidColor;
    if (tier > 2.5)
        bodyMain = uOverloadColor;
    else if (tier > 1.5)
        bodyMain = uCrimsonColor;
    else if (tier > 0.5)
        bodyMain = uDarkMaroonColor;

    float3 sideRgb = saturate(uPosColor * posEdge + uNegColor * negEdge);
    float3 mainRgb = lerp(sideRgb, bodyMain, mCenter);
    return float4(mainRgb * mainAlpha, mainAlpha);
}

float4 PS_GlitchBloom(VSOutput input) : COLOR0
{
    // 极致精简无分支 BloomPass：仅做 1 次中心求值，零色差、零暗部计算，稳定输出完整猩红辉光
    float2 uv = input.UvInfo.xy;
    if (uv.x < 0.0 || uv.x >= 1.0 || uv.y < 0.0 || uv.y >= 1.0)
        clip(-1.0);

    float cellSeed = input.StateInfo.x;
    float dissolveT = input.StateInfo.y;
    float overloadCut = input.StateInfo.z;
    float baseAlpha = saturate(input.Color.a);

    float2 qGrid = max(floor(uPixelGrid), float2(8.0, 8.0));
    float2 invGrid = 1.0 / qGrid;
    float2 cell = floor(uv * qGrid);
    float2 p = (cell + 0.5) * invGrid;

    float bandId = floor(cell.y * 0.45);
    float4 rBand = hash24(float2(cellSeed * 53.7 + bandId * 11.3, bandId * 27.9 + cellSeed * 13.1));
    float2 chunk = floor(cell * float2(0.3333333, 0.5));
    float3 chunkRand = hash23(float2(chunk.x * 17.3 + cellSeed * 101.3, chunk.y * 31.7 + cellSeed * 67.7));
    float2 pixRand = hash22(float2(cell.x * 13.7 + cellSeed * 59.1, cell.y * 29.1 + cellSeed * 83.9));

    float dissolveNoise = lerp(chunkRand.z, pixRand.x, 0.28);
    clip(step(dissolveT, dissolveNoise) - 0.5);

    float bandTear = step(0.52, rBand.x);
    float shearAmt = (rBand.y - 0.5) * 0.34 * bandTear * uShearStrength;
    float2 d = float2(p.x + shearAmt, p.y) - input.ShardPose.xy;
    float2 lp = float2(d.x * input.ShardPose.z + d.y * input.ShardPose.w, -d.x * input.ShardPose.w + d.y * input.ShardPose.z);

    float shardDist = EvalShardDistLocal(lp, input.ShardInvExt, input.CutLpOff.xy);
    float chunkCutout = saturate(step(0.14, chunkRand.x) + step(shardDist, 0.65));
    float shardMask = step(shardDist, 1.0) * chunkCutout;

    float subMaskA = boxMask(p, input.SubBoxA.xy, input.SubBoxA.zw) * step(1.06, shardDist);
    float subMaskB = boxMask(p, input.SubBoxB.xy, input.SubBoxB.zw) * step(1.08, shardDist);
    float threadMask = step(abs(cell.y - input.ThreadInfo.x), 0.25) * step(input.ThreadInfo.y, p.x) * step(p.x, input.ThreadInfo.z);
    float debrisMask = step(1.08, shardDist) * step(shardDist, 1.52) * step(0.972, pixRand.y);

    float mCenter = max(max(shardMask, max(subMaskA, subMaskB)), max(threadMask, debrisMask));

    float tier = 0.0;
    if (shardMask > 0.5)
    {
        bool onOuterRim = (shardDist >= 0.77);
        bool onTearEdge = (bandTear > 0.5 && shardDist >= 0.64 && ((rBand.y > 0.5 && lp.x > 0.0) || (rBand.y <= 0.5 && lp.x < 0.0)));
        if (onOuterRim || onTearEdge)
            tier = (onTearEdge || rBand.w >= overloadCut) ? 3.0 : 2.0;
    }
    else if (subMaskA > 0.5 || subMaskB > 0.5)
    {
        float subKey = (subMaskA > 0.5) ? input.StateInfo.w : frac(input.StateInfo.w * 3.71 + 0.29);
        float subEdgeY = (subMaskA > 0.5) ? (p.y - input.SubBoxA.y) : (p.y - input.SubBoxB.y);
        if (subKey < 0.42)
            tier = (subEdgeY <= invGrid.y * 1.05) ? 2.0 : 0.0;
        else
            tier = (subKey >= overloadCut) ? 3.0 : 2.0;
    }
    else if (threadMask > 0.5)
    {
        tier = input.ThreadInfo.w;
    }
    else if (debrisMask > 0.5)
    {
        tier = (pixRand.x >= overloadCut) ? 3.0 : 2.0;
    }

    if (dissolveT > 0.001 && (dissolveNoise - dissolveT) < 0.12)
        tier = max(tier, 2.0);

    float bloomAlpha = mCenter * step(1.5, tier) * baseAlpha;
    clip(bloomAlpha - 0.001);
    float3 bodyBloom = (tier > 2.5) ? uOverloadBloomColor : uCrimsonBloomColor;
    return float4(bodyBloom, bloomAlpha);
}

technique InstancedTech
{
    pass MainPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_GlitchMain();
    }

    pass BloomPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_GlitchBloom();
    }
}
