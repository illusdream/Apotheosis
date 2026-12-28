#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using Apotheosis.DebugTool.Theme;
using Apotheosis.Runtime.Foundation;
using Apotheosis.Runtime.Particles.Emitters;
using Apotheosis.Runtime.Rendering;
using Apotheosis.Runtime.Rendering.Materials;
using Apotheosis.Runtime.Rendering.Targets;
using Hexa.NET.ImGui;
using Microsoft.Xna.Framework;
using Terraria;
using SysVec2 = System.Numerics.Vector2;
using SysVec3 = System.Numerics.Vector3;
using SysVec4 = System.Numerics.Vector4;
using XnaQuat = Microsoft.Xna.Framework.Quaternion;
using XnaVec2 = Microsoft.Xna.Framework.Vector2;
using XnaVec3 = Microsoft.Xna.Framework.Vector3;

namespace Apotheosis.DebugTool.Inspector
{
    public static partial class ImGuiInspector
    {
        private const string AngleDegFormat = "%.1f deg";
        private const double GimbalLockSinThreshold = 0.999999;
        private const double RadToDeg = 180.0 / Math.PI;

        private static readonly (RenderTargetHandle Handle, string Label)[] BuiltInTargets = BuildTargetCatalog();
        private static readonly string[] ShapeKindNames = Enum.GetNames<EmitterShapeKind>();
        private static readonly EmitterShapeKind[] ShapeKindValues = Enum.GetValues<EmitterShapeKind>();

        private static uint _activeFloatRangeId;
        private static SysVec2 _activeFloatRangeValue;

        private static MaterialPresetEntry[]? _materialPresets;
        private static readonly Dictionary<ushort, string> MaterialIdToName = new();
        private static int _lastMaterialEpoch = -1;

        private static bool TryDrawEngineType(string id, Type type, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds, out bool changed)
        {
            if (type == typeof(FloatRange)) { changed = DrawFloatRange(id, ref value, attr, in bounds); return true; }
            if (type == typeof(XnaQuat)) { changed = DrawQuaternion(id, ref value, attr); return true; }
            if (type == typeof(EmitterShape)) { changed = DrawEmitterShape(id, ref value); return true; }
            if (type == typeof(RenderTargetHandle)) { changed = DrawRenderTargetHandle(id, ref value); return true; }
            if (type == typeof(MaterialHandle)) { changed = DrawMaterialHandle(id, ref value); return true; }
            changed = false;
            return false;
        }

        private static bool DrawFloatRange(string id, ref object? value, DebugFieldAttribute? attr, in NumericBounds bounds)
        {
            FloatRange src = value is FloatRange r ? r : default;
            SysVec2 vec = new(src.Min, src.Max);
            string fmt = string.IsNullOrEmpty(attr?.Format) ? DefaultFloatFormat : attr.Format;
            if (bounds.UseSlider)
            {
                float lo = (float)bounds.Min!.Value, hi = (float)bounds.Max!.Value;
                if (!ImGui.SliderFloat2(id, ref vec, lo, hi, fmt, ImGuiSliderFlags.ClampOnInput)) return false;
                value = new FloatRange(ClampFloat(vec.X, in bounds), ClampFloat(vec.Y, in bounds));
                return true;
            }

            // 非 Slider 编辑期间按控件 ID 缓存临时 Vector2，仅在失焦/回车确认后钳位并保序写回，避免逐字输入提前互换端点。
            uint rangeId = ImGui.GetID(id);
            bool isBuffered = _activeFloatRangeId == rangeId;
            SysVec2 editVec = isBuffered ? _activeFloatRangeValue : vec;
            float spacing = ImGui.GetStyle().ItemInnerSpacing.X;
            float itemWidth = MathF.Max(1f, (ImGui.CalcItemWidth() - spacing) * 0.5f);
            bool anyActive = false, anyDeactivatedAfterEdit = false, anyEdited = false;

            ImGui.BeginGroup();
            ImGui.PushID(id);
            for (int i = 0; i < 2; i++)
            {
                if (i > 0) ImGui.SameLine(0f, spacing);
                ImGui.PushID(i);
                ImGui.SetNextItemWidth(itemWidth);
                float c = i == 0 ? editVec.X : editVec.Y;
                anyEdited |= ImGui.InputFloat(string.Empty, ref c, 0f, 0f, fmt);
                if (i == 0) editVec.X = c;
                else editVec.Y = c;
                anyActive |= ImGui.IsItemActive();
                anyDeactivatedAfterEdit |= ImGui.IsItemDeactivatedAfterEdit();
                ImGui.PopID();
            }
            ImGui.PopID();
            ImGui.EndGroup();

            int hashIdx = id.IndexOf("##", StringComparison.Ordinal);
            string visibleLabel = hashIdx >= 0 ? id[..hashIdx] : id;
            if (visibleLabel.Length > 0)
            {
                ImGui.SameLine(0f, spacing);
                ImGui.TextUnformatted(visibleLabel);
            }

            if (anyActive)
            {
                _activeFloatRangeId = rangeId;
                _activeFloatRangeValue = editVec;
                return false;
            }
            if (isBuffered) _activeFloatRangeId = 0;
            if (!anyDeactivatedAfterEdit && !(anyEdited && !isBuffered)) return false;

            value = new FloatRange(ClampFloat(SanitizeFinite(editVec.X), in bounds), ClampFloat(SanitizeFinite(editVec.Y), in bounds));
            return true;
        }

        private static bool DrawQuaternion(string id, ref object? value, DebugFieldAttribute? attr)
        {
            XnaQuat src = value is XnaQuat q ? q : XnaQuat.Identity;
            SysVec3 eulerDeg = QuaternionToYawPitchRollDeg(src);
            string fmt = string.IsNullOrEmpty(attr?.Format) ? AngleDegFormat : attr.Format;
            // 仅在用户实际编辑后才反算并归一化写回，避免每帧重算导致浮点漂移。
            if (!ImGui.InputFloat3(id, ref eulerDeg, fmt)) return false;

            float yaw = MathHelper.ToRadians(SanitizeFinite(eulerDeg.X));
            float pitch = MathHelper.ToRadians(SanitizeFinite(eulerDeg.Y));
            float roll = MathHelper.ToRadians(SanitizeFinite(eulerDeg.Z));
            XnaQuat rebuilt = XnaQuat.CreateFromYawPitchRoll(yaw, pitch, roll);
            value = NormalizeQuaternionSafe(rebuilt);
            return true;
        }

        private static SysVec3 QuaternionToYawPitchRollDeg(XnaQuat raw)
        {
            double x = raw.X, y = raw.Y, z = raw.Z, w = raw.W;
            double lenSq = x * x + y * y + z * z + w * w;
            if (!double.IsFinite(lenSq) || lenSq <= 1e-24) return SysVec3.Zero;
            double invLen = 1.0 / Math.Sqrt(lenSq);
            x *= invLen; y *= invLen; z *= invLen; w *= invLen;

            double sinPitch = 2.0 * (w * x - y * z);
            double yaw, pitch, roll;
            if (sinPitch >= GimbalLockSinThreshold)
            {
                pitch = Math.PI * 0.5;
                yaw = 2.0 * Math.Atan2(y, x);
                roll = 0.0;
            }
            else if (sinPitch <= -GimbalLockSinThreshold)
            {
                pitch = -Math.PI * 0.5;
                yaw = 2.0 * Math.Atan2(y, -x);
                roll = 0.0;
            }
            else
            {
                pitch = Math.Asin(Math.Clamp(sinPitch, -1.0, 1.0));
                yaw = Math.Atan2(2.0 * (w * y + x * z), 1.0 - 2.0 * (x * x + y * y));
                roll = Math.Atan2(2.0 * (w * z + x * y), 1.0 - 2.0 * (x * x + z * z));
            }
            return new SysVec3((float)(yaw * RadToDeg), (float)(pitch * RadToDeg), (float)(roll * RadToDeg));
        }

        private static XnaQuat NormalizeQuaternionSafe(XnaQuat q)
        {
            float lenSq = q.LengthSquared();
            if (!float.IsFinite(lenSq) || lenSq <= 1e-12f) return XnaQuat.Identity;
            float invLen = 1f / MathF.Sqrt(lenSq);
            return new XnaQuat(q.X * invLen, q.Y * invLen, q.Z * invLen, q.W * invLen);
        }

        private static bool DrawEmitterShape(string id, ref object? value)
        {
            EmitterShape shape = value is EmitterShape s ? s : EmitterShape.Point();
            bool changed = false;

            ImGui.PushID(id);
            int kindIdx = Array.IndexOf(ShapeKindValues, shape.Kind);
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.Combo("##kind", ref kindIdx, ShapeKindNames, ShapeKindNames.Length) && kindIdx >= 0 && kindIdx < ShapeKindValues.Length)
            {
                EmitterShapeKind newKind = ShapeKindValues[kindIdx];
                if (newKind != shape.Kind) { shape = ConvertShapeKind(shape, newKind); changed = true; }
            }

            // 嵌套无边框双列表保持在外层 Value 列内，不破坏 BeginPropertyTable 的列结构。
            if (ImGui.BeginTable("##shape_params", 2, ImGuiTableFlags.None))
            {
                ImGui.TableSetupColumn("L", ImGuiTableColumnFlags.WidthFixed, 92f);
                ImGui.TableSetupColumn("V", ImGuiTableColumnFlags.WidthStretch);

                XnaVec3 offset = shape.Offset;
                XnaVec3 vecParam = shape.VectorParam;
                float radius = shape.Radius;
                float secondary = shape.SecondaryParam;
                float halfSpreadRad = shape.HalfSpreadRad;
                bool fromEdge = shape.EmitFromEdge;
                bool fieldChanged = false;

                switch (shape.Kind)
                {
                    case EmitterShapeKind.Circle:
                        fieldChanged |= DrawShapeFloat("Radius", ref radius, nonNegative: true);
                        fieldChanged |= DrawShapeBool("From Edge", ref fromEdge);
                        break;
                    case EmitterShapeKind.Ring:
                        fieldChanged |= DrawShapeFloat("Inner R", ref secondary, nonNegative: true);
                        fieldChanged |= DrawShapeFloat("Outer R", ref radius, nonNegative: true);
                        break;
                    case EmitterShapeKind.Box2D:
                        XnaVec2 half2D = new(vecParam.X, vecParam.Y);
                        if (DrawShapeVec2("Half Size", ref half2D, nonNegative: true)) { vecParam = new XnaVec3(half2D.X, half2D.Y, 0f); fieldChanged = true; }
                        break;
                    case EmitterShapeKind.Box3D:
                        fieldChanged |= DrawShapeVec3("Half Size", ref vecParam, nonNegative: true);
                        break;
                    case EmitterShapeKind.Sphere:
                        fieldChanged |= DrawShapeFloat("Radius", ref radius, nonNegative: true);
                        fieldChanged |= DrawShapeBool("From Surface", ref fromEdge);
                        break;
                    case EmitterShapeKind.Cone2D:
                        float centerDeg = MathHelper.ToDegrees(secondary);
                        if (DrawShapeFloat("Center", ref centerDeg, nonNegative: false, AngleDegFormat)) { secondary = MathHelper.ToRadians(centerDeg); fieldChanged = true; }
                        break;
                    case EmitterShapeKind.Cone3D:
                        fieldChanged |= DrawShapeVec3("Axis", ref vecParam);
                        break;
                    case EmitterShapeKind.Line:
                        fieldChanged |= DrawShapeVec3("Start", ref offset);
                        fieldChanged |= DrawShapeVec3("End", ref vecParam);
                        break;
                }

                if (shape.Kind is EmitterShapeKind.Cone2D or EmitterShapeKind.Cone3D)
                {
                    float spreadDeg = MathHelper.ToDegrees(halfSpreadRad);
                    if (DrawShapeFloat("Half Spread", ref spreadDeg, nonNegative: true, AngleDegFormat, max: 180f)) { halfSpreadRad = MathHelper.ToRadians(spreadDeg); fieldChanged = true; }
                    fieldChanged |= DrawShapeFloat("Base R", ref radius, nonNegative: true);
                }

                if (shape.Kind != EmitterShapeKind.Line)
                    fieldChanged |= DrawShapeVec3("Offset", ref offset);

                if (fieldChanged)
                {
                    shape = RebuildShape(shape.Kind, offset, vecParam, radius, secondary, halfSpreadRad, fromEdge);
                    changed = true;
                }
                ImGui.EndTable();
            }

            ImGui.PopID();
            if (!changed) return false;
            value = shape;
            return true;
        }

        private static EmitterShape ConvertShapeKind(EmitterShape src, EmitterShapeKind newKind)
        {
            float radius = src.Radius > 0f ? src.Radius : 24f;
            bool srcIsBox = src.Kind is EmitterShapeKind.Box2D or EmitterShapeKind.Box3D;
            bool srcIsCone = src.Kind is EmitterShapeKind.Cone2D or EmitterShapeKind.Cone3D;
            float halfX = srcIsBox ? src.VectorParam.X : radius;
            float halfY = srcIsBox ? src.VectorParam.Y : radius;
            float halfZ = src.Kind == EmitterShapeKind.Box3D ? src.VectorParam.Z : radius;
            float halfSpread = srcIsCone ? src.HalfSpreadRad : MathF.PI / 6f;
            float baseRadius = Math.Max(0f, src.Radius);

            return newKind switch
            {
                EmitterShapeKind.Point => EmitterShape.Point(src.Offset),
                EmitterShapeKind.Circle => EmitterShape.Circle(radius, src.EmitFromEdge, src.Offset),
                EmitterShapeKind.Ring => EmitterShape.Ring(radius * 0.5f, radius, src.Offset),
                EmitterShapeKind.Box2D => EmitterShape.Box2D(new XnaVec2(halfX, halfY), src.Offset),
                EmitterShapeKind.Box3D => EmitterShape.Box3D(new XnaVec3(halfX, halfY, halfZ), src.Offset),
                EmitterShapeKind.Sphere => EmitterShape.Sphere(radius, src.EmitFromEdge, src.Offset),
                EmitterShapeKind.Cone2D => EmitterShape.Cone2D(-MathF.PI * 0.5f, halfSpread, baseRadius, src.Offset),
                EmitterShapeKind.Cone3D => EmitterShape.Cone3D(new XnaVec3(0f, -1f, 0f), halfSpread, baseRadius, src.Offset),
                EmitterShapeKind.Line => EmitterShape.Line(src.Offset, src.Offset + new XnaVec3(radius * 2f, 0f, 0f)),
                _ => EmitterShape.Point(src.Offset),
            };
        }

        private static EmitterShape RebuildShape(EmitterShapeKind kind, XnaVec3 offset, XnaVec3 vecParam, float radius, float secondary, float halfSpreadRad, bool fromEdge)
            => kind switch
            {
                EmitterShapeKind.Circle => EmitterShape.Circle(radius, fromEdge, offset),
                EmitterShapeKind.Ring => EmitterShape.Ring(secondary, radius, offset),
                EmitterShapeKind.Box2D => EmitterShape.Box2D(new XnaVec2(vecParam.X, vecParam.Y), offset),
                EmitterShapeKind.Box3D => EmitterShape.Box3D(vecParam, offset),
                EmitterShapeKind.Sphere => EmitterShape.Sphere(radius, fromEdge, offset),
                EmitterShapeKind.Cone2D => EmitterShape.Cone2D(secondary, halfSpreadRad, radius, offset),
                EmitterShapeKind.Cone3D => EmitterShape.Cone3D(vecParam, halfSpreadRad, radius, offset),
                EmitterShapeKind.Line => EmitterShape.Line(offset, vecParam),
                _ => EmitterShape.Point(offset),
            };

        private static bool DrawShapeFloat(string label, ref float v, bool nonNegative, string fmt = DefaultFloatFormat, float? max = null)
        {
            BeginShapeRow(label);
            if (!ImGui.InputFloat($"##{label}", ref v, 0f, 0f, fmt)) return false;
            v = SanitizeFinite(v);
            if (nonNegative && v < 0f) v = 0f;
            if (max.HasValue && v > max.Value) v = max.Value;
            return true;
        }

        private static bool DrawShapeBool(string label, ref bool v)
        {
            BeginShapeRow(label);
            return ImGui.Checkbox($"##{label}", ref v);
        }

        private static bool DrawShapeVec2(string label, ref XnaVec2 v, bool nonNegative = false)
        {
            BeginShapeRow(label);
            SysVec2 sv = new(v.X, v.Y);
            if (!ImGui.InputFloat2($"##{label}", ref sv, DefaultFloatFormat)) return false;
            float x = SanitizeFinite(sv.X), y = SanitizeFinite(sv.Y);
            v = nonNegative ? new XnaVec2(Math.Max(0f, x), Math.Max(0f, y)) : new XnaVec2(x, y);
            return true;
        }

        private static bool DrawShapeVec3(string label, ref XnaVec3 v, bool nonNegative = false)
        {
            BeginShapeRow(label);
            SysVec3 sv = new(v.X, v.Y, v.Z);
            if (!ImGui.InputFloat3($"##{label}", ref sv, DefaultFloatFormat)) return false;
            float x = SanitizeFinite(sv.X), y = SanitizeFinite(sv.Y), z = SanitizeFinite(sv.Z);
            v = nonNegative ? new XnaVec3(Math.Max(0f, x), Math.Max(0f, y), Math.Max(0f, z)) : new XnaVec3(x, y, z);
            return true;
        }

        private static void BeginShapeRow(string label)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
            ImGui.TableSetColumnIndex(1);
            ImGui.SetNextItemWidth(-1f);
        }

        private static bool DrawRenderTargetHandle(string id, ref object? value)
        {
            RenderTargetHandle cur = value is RenderTargetHandle h ? h : default;
            int builtInIndex = FindBuiltInTargetIndex(cur);
            string preview = builtInIndex >= 0 ? BuiltInTargets[builtInIndex].Label : DescribeCustomTarget(cur);

            bool changed = false;
            if (ImGui.BeginCombo(id, preview))
            {
                // 当前为未知/自定义目标时首行保留原值，避免打开下拉即丢失。
                if (builtInIndex < 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.AcidYellow);
                    ImGui.Selectable(preview, selected: true);
                    ImGui.PopStyleColor();
                    ImGui.Separator();
                }

                for (int i = 0; i < BuiltInTargets.Length; i++)
                {
                    bool selected = i == builtInIndex;
                    if (ImGui.Selectable(BuiltInTargets[i].Label, selected) && !selected)
                    {
                        value = BuiltInTargets[i].Handle;
                        changed = true;
                    }
                    if (selected) ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        private static int FindBuiltInTargetIndex(RenderTargetHandle handle)
        {
            for (int i = 0; i < BuiltInTargets.Length; i++)
                if (BuiltInTargets[i].Handle == handle) return i;
            return -1;
        }

        private static string DescribeCustomTarget(RenderTargetHandle handle)
        {
            if (!handle.IsValid)
                return "Invalid (None)";
            if (!Main.dedServ && !RenderManager.IsUnloading && RenderManager.Targets.TryGet(handle, out IRenderTarget? target))
                return $"{target.Name} ({handle})";
            return $"Expired/Unknown ({handle})";
        }

        private static (RenderTargetHandle Handle, string Label)[] BuildTargetCatalog()
        {
            BuiltInRenderTarget[] values = Enum.GetValues<BuiltInRenderTarget>();
            (RenderTargetHandle Handle, string Label)[] list = new (RenderTargetHandle Handle, string Label)[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                RenderTargetHandle handle = BuiltInRenderTargets.Get(values[i]);
                list[i] = (handle, $"{values[i]} ({handle})");
            }
            return list;
        }

        private static bool DrawMaterialHandle(string id, ref object? value)
        {
            MaterialHandle cur = value is MaterialHandle h ? h : MaterialHandle.Invalid;
            SyncMaterialCacheEpoch();

            bool canQuery = !Main.dedServ && !RenderManager.IsUnloading;
            bool isAlive = cur.IsValid && canQuery && RenderManager.Materials.TryGet(cur, out _);
            string preview;
            SysVec4? tint = null;
            if (!cur.IsValid) { preview = "None (Id=0)"; tint = CyberpunkTheme.TextMuted; }
            else if (!isAlive) { preview = $"Invalid / Expired (Id={cur.Id})"; tint = CyberpunkTheme.NeonMagenta; }
            else if (MaterialIdToName.TryGetValue(cur.Id, out string? name)) preview = $"{name} (Id={cur.Id})";
            else preview = $"Material #{cur.Id}";

            if (tint.HasValue) ImGui.PushStyleColor(ImGuiCol.Text, tint.Value);
            bool opened = ImGui.BeginCombo(id, preview);
            if (tint.HasValue) ImGui.PopStyleColor();
            if (!opened) return false;

            bool changed = false;
            bool inPresets = isAlive && MaterialIdToName.ContainsKey(cur.Id);
            if (cur.IsValid && !inPresets)
            {
                if (!isAlive) ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                ImGui.Selectable(preview, selected: true);
                if (!isAlive) ImGui.PopStyleColor();
                ImGui.Separator();
            }

            if (!canQuery)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("(Unavailable)");
                ImGui.PopStyleColor();
                ImGui.EndCombo();
                return false;
            }

            // 展开列表时仅使用已扫描的属性元数据，不调用任何静态属性 getter；仅在用户显式点击某项时懒解析。
            MaterialPresetEntry[] presets = _materialPresets ??= DiscoverMaterialPresets();
            if (presets.Length == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.TextMuted);
                ImGui.TextUnformatted("(No preset materials available)");
                ImGui.PopStyleColor();
            }
            else
            {
                for (int i = 0; i < presets.Length; i++)
                {
                    ref MaterialPresetEntry entry = ref presets[i];
                    bool isResolvedAlive = entry.State == MaterialResolveState.Resolved && RenderManager.Materials.TryGet(entry.Handle, out _);
                    bool selected = isResolvedAlive && entry.Handle == cur;
                    string itemLabel = entry.State switch
                    {
                        MaterialResolveState.Resolved when isResolvedAlive => $"{entry.Label} (Id={entry.Handle.Id})",
                        MaterialResolveState.Resolved => $"{entry.Label} (Expired)",
                        MaterialResolveState.Failed => $"{entry.Label} (Failed)",
                        _ => entry.Label,
                    };
                    bool tintWarn = entry.State == MaterialResolveState.Failed || (entry.State == MaterialResolveState.Resolved && !isResolvedAlive);
                    if (tintWarn) ImGui.PushStyleColor(ImGuiCol.Text, CyberpunkTheme.NeonMagenta);
                    bool clicked = ImGui.Selectable(itemLabel, selected);
                    if (tintWarn) ImGui.PopStyleColor();
                    if (selected) ImGui.SetItemDefaultFocus();
                    if (!clicked) continue;

                    // 失败或已过期项仅在用户再次手动点击时重新尝试解析。
                    bool ready = isResolvedAlive || ResolveMaterialPreset(ref entry);
                    if (ready && entry.Handle != cur)
                    {
                        value = entry.Handle;
                        changed = true;
                    }
                }
            }

            ImGui.EndCombo();
            return changed;
        }

        private static void SyncMaterialCacheEpoch()
        {
            int epoch = RenderManager.Materials.Epoch;
            if (epoch == _lastMaterialEpoch) return;
            _lastMaterialEpoch = epoch;
            MaterialIdToName.Clear();
            if (_materialPresets == null) return;
            for (int i = 0; i < _materialPresets.Length; i++)
            {
                _materialPresets[i].State = MaterialResolveState.Unresolved;
                _materialPresets[i].Handle = MaterialHandle.Invalid;
            }
        }

        private static bool ResolveMaterialPreset(ref MaterialPresetEntry entry)
        {
            MaterialHandle? resolved = null;
            try
            {
                object? target = entry.IsInstance ? RenderManager.Materials : null;
                resolved = (MaterialHandle?)entry.Property.GetValue(target);
            }
            catch
            {
                // 资产未就绪或异常时记录失败状态，避免展开期间逐帧重试。
            }

            if (resolved is { IsValid: true } handle && RenderManager.Materials.TryGet(handle, out _))
            {
                if (entry.Handle != handle) RemoveMaterialLabelIfOwned(in entry);
                entry.State = MaterialResolveState.Resolved;
                entry.Handle = handle;
                MaterialIdToName.TryAdd(handle.Id, entry.Label);
                return true;
            }

            RemoveMaterialLabelIfOwned(in entry);
            entry.State = MaterialResolveState.Failed;
            entry.Handle = MaterialHandle.Invalid;
            return false;
        }

        private static void RemoveMaterialLabelIfOwned(in MaterialPresetEntry entry)
        {
            if (entry.State == MaterialResolveState.Resolved && entry.Handle.IsValid
                && MaterialIdToName.TryGetValue(entry.Handle.Id, out string? oldLabel) && oldLabel == entry.Label)
                MaterialIdToName.Remove(entry.Handle.Id);
        }

        private static MaterialPresetEntry[] DiscoverMaterialPresets()
        {
            List<MaterialPresetEntry> list = new();
            const BindingFlags instanceFlags = BindingFlags.Public | BindingFlags.Instance;
            foreach (PropertyInfo p in typeof(MaterialModule).GetProperties(instanceFlags))
            {
                if (p.PropertyType == typeof(MaterialHandle) && p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
                    list.Add(new MaterialPresetEntry($"Default.{p.Name}", p, isInstance: true));
            }

            const BindingFlags staticFlags = BindingFlags.Public | BindingFlags.Static;
            foreach (Type t in typeof(ImGuiInspector).Assembly.GetTypes())
            {
                if (t.Namespace != "Apotheosis.Materials") continue;
                foreach (PropertyInfo p in t.GetProperties(staticFlags))
                {
                    if (p.PropertyType == typeof(MaterialHandle) && p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
                        list.Add(new MaterialPresetEntry($"{t.Name}.{p.Name}", p, isInstance: false));
                }
            }

            list.Sort(static (a, b) => string.CompareOrdinal(a.Label, b.Label));
            return list.ToArray();
        }

        private static float SanitizeFinite(float v) => float.IsFinite(v) ? v : 0f;

        private enum MaterialResolveState : byte
        {
            /// <summary>尚未触发懒解析。</summary>
            Unresolved = 0,
            /// <summary>已成功解析并缓存句柄。</summary>
            Resolved = 1,
            /// <summary>最近一次手动解析失败。</summary>
            Failed = 2,
        }

        private struct MaterialPresetEntry
        {
            public readonly string Label;
            public readonly PropertyInfo Property;
            public readonly bool IsInstance;
            public MaterialResolveState State;
            public MaterialHandle Handle;

            public MaterialPresetEntry(string label, PropertyInfo property, bool isInstance)
            {
                Label = label;
                Property = property;
                IsInstance = isInstance;
                State = MaterialResolveState.Unresolved;
                Handle = MaterialHandle.Invalid;
            }
        }
    }
}
#endif
