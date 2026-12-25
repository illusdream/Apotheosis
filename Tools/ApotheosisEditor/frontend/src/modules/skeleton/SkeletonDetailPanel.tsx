import { useEffect, useMemo, useState, type ReactNode } from 'react';
import {
  Badge, Button, Divider, Group, NumberInput, ScrollArea, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import { Bone, Diamond, Plus, RotateCcw, Trash2 } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import type { SkeletonData, Transform3D, Vec3 } from '../../types/assets';
import {
  computeSkeletonWorldPose, createIdentityTransform, DEG_TO_RAD, isDescendantBone, normalizeTransform,
  quatFromEuler, quatToEuler, RAD_TO_DEG, roundNum,
} from './skeletonMath';
import {
  addBoneNode, addSocketNode, deleteSelectedNode, mutateSkeleton, renameSkeletonNode, reparentBoneNode, useSkeletonStore,
} from './skeletonStore';

const ROOT_PARENT_VALUE = '__root__';
const AXIS_LABELS: readonly { key: string; color: string }[] = [
  { key: 'X', color: '#E53935' },
  { key: 'Y', color: '#00897B' },
  { key: 'Z', color: '#3F51B5' },
];

function PropRow({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="prop-row">
      <span className="prop-name">{label}</span>
      {children}
    </div>
  );
}

function AxisNumberInput({
  axis, value, step = 1, onCommit,
}: {
  axis: { key: string; color: string }; value: number; step?: number; onCommit: (n: number) => void;
}) {
  const safe = Number.isFinite(value) ? roundNum(value, 3) : 0;
  return (
    <NumberInput
      value={safe}
      step={step}
      decimalScale={3}
      hideControls
      leftSection={<Text size="xs" fw={700} ff="monospace" style={{ color: axis.color, fontSize: 10 }}>{axis.key}</Text>}
      leftSectionWidth={16}
      styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums', paddingLeft: 17, paddingRight: 4 } }}
      onChange={(val) => {
        if (val === '' || val === '-' || val === '.' || val === '-.') return;
        const n = typeof val === 'number' ? val : Number(val);
        if (Number.isFinite(n)) onCommit(n);
      }}
    />
  );
}

function TransformEditor({
  title, value, onChange, onReset,
}: {
  title: string; value: Transform3D; onChange: (t: Transform3D) => void; onReset: () => void;
}) {
  const t = normalizeTransform(value);
  const eulerDeg = quatToEuler(t.rot).map((r) => roundNum(r * RAD_TO_DEG, 2)) as Vec3;

  const setVec = (key: 'pos' | 'scale', idx: number, v: number) => {
    const next: Vec3 = [...t[key]] as Vec3;
    next[idx] = v;
    onChange({ ...t, [key]: next });
  };
  const setRotDeg = (idx: number, deg: number) => {
    const next: Vec3 = [...eulerDeg] as Vec3;
    next[idx] = deg;
    onChange({ ...t, rot: quatFromEuler(next[0] * DEG_TO_RAD, next[1] * DEG_TO_RAD, next[2] * DEG_TO_RAD) });
  };

  return (
    <Stack gap={8} p={10}>
      <Group justify="space-between" align="center" wrap="nowrap">
        <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>{title}</Text>
        <Tooltip label="重置为单位变换">
          <Button variant="subtle" color="gray" h={20} px={6} leftSection={<RotateCcw size={11} />} onClick={onReset}>
            重置
          </Button>
        </Tooltip>
      </Group>

      <Stack gap={6}>
        <Stack gap={3}>
          <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 11 }}>Position (X / Y / Z)</Text>
          <div className="prop-vec cols-3">
            {AXIS_LABELS.map((axis, i) => (
              <AxisNumberInput key={axis.key} axis={axis} value={t.pos[i]} step={1} onCommit={(v) => setVec('pos', i, v)} />
            ))}
          </div>
        </Stack>
        <Stack gap={3}>
          <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 11 }}>Rotation (deg)</Text>
          <div className="prop-vec cols-3">
            {AXIS_LABELS.map((axis, i) => (
              <AxisNumberInput key={axis.key} axis={axis} value={eulerDeg[i]} step={1} onCommit={(v) => setRotDeg(i, v)} />
            ))}
          </div>
        </Stack>
        <Stack gap={3}>
          <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 11 }}>Scale (X / Y / Z)</Text>
          <div className="prop-vec cols-3">
            {AXIS_LABELS.map((axis, i) => (
              <AxisNumberInput key={axis.key} axis={axis} value={t.scale[i]} step={0.1} onCommit={(v) => setVec('scale', i, v)} />
            ))}
          </div>
        </Stack>
      </Stack>
    </Stack>
  );
}

function WorldPoseSection({ x, y, z, worldRotZ }: { x: number; y: number; z: number; worldRotZ: number }) {
  return (
    <Stack gap={6} p={10}>
      <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>世界姿态 (World FK)</Text>
      <Group justify="space-between" wrap="nowrap">
        <Text size="xs" c="dimmed">世界位置</Text>
        <Badge variant="default" styles={{ label: { fontFamily: 'var(--font-mono)', fontWeight: 500 } }}>
          ({roundNum(x, 2)}, {roundNum(y, 2)}, {roundNum(z, 2)})
        </Badge>
      </Group>
      <Group justify="space-between" wrap="nowrap">
        <Text size="xs" c="dimmed">世界旋转 Z</Text>
        <Badge variant="default" styles={{ label: { fontFamily: 'var(--font-mono)', fontWeight: 500 } }}>
          {roundNum(worldRotZ * RAD_TO_DEG, 1)}°
        </Badge>
      </Group>
    </Stack>
  );
}

export function SkeletonDetailPanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const selected = useSkeletonStore((s) => s.selected);
  const skel = activeKind === 'skel' && document ? (document as SkeletonData) : null;
  const pose = useMemo(() => computeSkeletonWorldPose(skel), [skel]);

  const bone = selected?.kind === 'bone' ? skel?.Bones?.find((b) => b.Name === selected.name) ?? null : null;
  const socket = selected?.kind === 'socket' ? skel?.Sockets?.find((s) => s.Name === selected.name) ?? null : null;
  const activeName = bone?.Name ?? socket?.Name ?? skel?.Name ?? '';
  const [nameDraft, setNameDraft] = useState(activeName);
  useEffect(() => { setNameDraft(activeName); }, [activeName, selected?.kind]);

  if (!skel) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">打开 .skel 资产以查看属性</Text>
        </div>
      </div>
    );
  }

  if (bone) {
    // Filter out self and descendants to prevent parent-child cycles
    const validParents = (skel.Bones ?? []).filter((b) => b.Name !== bone.Name && !isDescendantBone(skel.Bones ?? [], b.Name, bone.Name));
    const parentOptions = [
      { value: ROOT_PARENT_VALUE, label: '<无 (Root)>' },
      ...validParents.map((p) => ({ value: p.Name, label: p.Name })),
    ];
    const wp = pose.bones.get(bone.Name);
    const updateBone = (patch: Partial<typeof bone>) => mutateSkeleton((prev) => ({
      ...prev,
      Bones: (prev.Bones ?? []).map((b) => (b.Name === bone.Name ? { ...b, ...patch } : b)),
    }));
    const commitName = () => { if (!renameSkeletonNode({ kind: 'bone', name: bone.Name }, nameDraft)) setNameDraft(bone.Name); };

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
          <Stack gap={0}>
            <Stack gap={8} p={10}>
              <Group justify="space-between" align="center" wrap="nowrap">
                <Group gap={6} wrap="nowrap">
                  <Bone size={13} color="#3F51B5" />
                  <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>骨骼属性</Text>
                  <Badge variant="light" color="indigo">Bone</Badge>
                </Group>
                <Button variant="light" color="red" h={22} px={7} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedNode({ kind: 'bone', name: bone.Name })}>
                  删除
                </Button>
              </Group>

              <div className="prop-grid">
                <PropRow label="Name">
                  <TextInput
                    value={nameDraft}
                    onChange={(e) => setNameDraft(e.currentTarget.value)}
                    onBlur={commitName}
                    onKeyDown={(e) => { if (e.key === 'Enter') commitName(); }}
                  />
                </PropRow>
                <PropRow label="Parent">
                  <Select
                    searchable
                    allowDeselect={false}
                    data={parentOptions}
                    value={bone.Parent ?? ROOT_PARENT_VALUE}
                    onChange={(val) => reparentBoneNode(bone.Name, !val || val === ROOT_PARENT_VALUE ? null : val)}
                  />
                </PropRow>
                <PropRow label="Length">
                  <NumberInput
                    value={roundNum(bone.Length, 3)}
                    min={0}
                    step={1}
                    decimalScale={3}
                    hideControls
                    rightSection={<Text size="xs" c="dimmed" pr={6}>px</Text>}
                    rightSectionWidth={26}
                    styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
                    onChange={(val) => {
                      if (val === '' || val === '-' || val === '.') return;
                      const n = typeof val === 'number' ? val : Number(val);
                      if (Number.isFinite(n)) updateBone({ Length: Math.max(0, n) });
                    }}
                  />
                </PropRow>
              </div>
            </Stack>

            <Divider />
            <TransformEditor title="局部变换 (Local)" value={bone.Rest} onChange={(Rest) => updateBone({ Rest })} onReset={() => updateBone({ Rest: createIdentityTransform() })} />

            {wp && (
              <>
                <Divider />
                <WorldPoseSection x={wp.x} y={wp.y} z={wp.z} worldRotZ={wp.worldRotZ} />
              </>
            )}

            <Divider />
            <Group grow gap={6} p={10}>
              <Button variant="light" color="indigo" leftSection={<Plus size={12} />} onClick={() => addBoneNode(bone.Name)}>
                新建子骨骼
              </Button>
              <Button variant="light" color="teal" leftSection={<Diamond size={12} />} onClick={() => addSocketNode(bone.Name)}>
                新建挂点
              </Button>
            </Group>
          </Stack>
        </ScrollArea>
      </div>
    );
  }

  if (socket) {
    const wp = pose.sockets.get(socket.Name);
    const boneOptions = (skel.Bones ?? []).map((b) => ({ value: b.Name, label: b.Name }));
    const updateSocket = (patch: Partial<typeof socket>) => mutateSkeleton((prev) => ({
      ...prev,
      Sockets: (prev.Sockets ?? []).map((s) => (s.Name === socket.Name ? { ...s, ...patch } : s)),
    }));
    const commitName = () => { if (!renameSkeletonNode({ kind: 'socket', name: socket.Name }, nameDraft)) setNameDraft(socket.Name); };

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
          <Stack gap={0}>
            <Stack gap={8} p={10}>
              <Group justify="space-between" align="center" wrap="nowrap">
                <Group gap={6} wrap="nowrap">
                  <Diamond size={13} color="#009688" />
                  <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>挂点属性</Text>
                  <Badge variant="light" color="teal">Socket</Badge>
                </Group>
                <Button variant="light" color="red" h={22} px={7} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedNode({ kind: 'socket', name: socket.Name })}>
                  删除
                </Button>
              </Group>

              <div className="prop-grid">
                <PropRow label="Name">
                  <TextInput
                    value={nameDraft}
                    onChange={(e) => setNameDraft(e.currentTarget.value)}
                    onBlur={commitName}
                    onKeyDown={(e) => { if (e.key === 'Enter') commitName(); }}
                  />
                </PropRow>
                <PropRow label="Bone">
                  <Select
                    searchable
                    allowDeselect={false}
                    data={boneOptions}
                    value={socket.Bone}
                    onChange={(val) => { if (val) updateSocket({ Bone: val }); }}
                  />
                </PropRow>
              </div>
            </Stack>

            <Divider />
            <TransformEditor title="局部偏移 (Offset)" value={socket.Offset} onChange={(Offset) => updateSocket({ Offset })} onReset={() => updateSocket({ Offset: createIdentityTransform() })} />

            {wp && (
              <>
                <Divider />
                <WorldPoseSection x={wp.x} y={wp.y} z={wp.z} worldRotZ={wp.worldRotZ} />
              </>
            )}
          </Stack>
        </ScrollArea>
      </div>
    );
  }

  const bonesCount = skel.Bones?.length ?? 0;
  const socketsCount = skel.Sockets?.length ?? 0;
  const rootBonesCount = (skel.Bones ?? []).filter((b) => !b.Parent).length;
  const commitSkelName = () => {
    const trimmed = nameDraft.trim();
    if (!trimmed || trimmed === skel.Name) { setNameDraft(skel.Name); return; }
    mutateSkeleton((prev) => ({ ...prev, Name: trimmed }));
  };

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
        <Stack gap={0}>
          <Stack gap={8} p={10}>
            <Group justify="space-between" align="center" wrap="nowrap">
              <Group gap={6} wrap="nowrap">
                <Bone size={13} color="#3F51B5" />
                <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>骨架摘要</Text>
              </Group>
              <Badge variant="light" color="indigo">v{skel.version ?? 1}</Badge>
            </Group>

            <div className="prop-grid">
              <PropRow label="Name">
                <TextInput
                  value={nameDraft}
                  onChange={(e) => setNameDraft(e.currentTarget.value)}
                  onBlur={commitSkelName}
                  onKeyDown={(e) => { if (e.key === 'Enter') commitSkelName(); }}
                />
              </PropRow>
            </div>

            <Stack gap={5} mt={2}>
              <Group justify="space-between" wrap="nowrap">
                <Text size="xs" c="dimmed">骨骼总数</Text>
                <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>{bonesCount}</Badge>
              </Group>
              <Group justify="space-between" wrap="nowrap">
                <Text size="xs" c="dimmed">根骨骼数</Text>
                <Badge variant="default" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>{rootBonesCount}</Badge>
              </Group>
              <Group justify="space-between" wrap="nowrap">
                <Text size="xs" c="dimmed">挂点总数</Text>
                <Badge variant="light" color="teal" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>{socketsCount}</Badge>
              </Group>
            </Stack>
          </Stack>

          <Divider />

          <Stack gap={8} p={10}>
            <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>快捷操作</Text>
            <Group grow gap={6}>
              <Button variant="filled" color="indigo" leftSection={<Plus size={12} />} onClick={() => addBoneNode(null)}>
                新建根骨骼
              </Button>
              <Button variant="light" color="teal" disabled={!bonesCount} leftSection={<Diamond size={12} />} onClick={() => addSocketNode(null)}>
                新建挂点
              </Button>
            </Group>
            <Text size="xs" c="dimmed">在左侧「骨骼层级」或视口中选中节点即可编辑详细变换</Text>
          </Stack>
        </Stack>
      </ScrollArea>
    </div>
  );
}
