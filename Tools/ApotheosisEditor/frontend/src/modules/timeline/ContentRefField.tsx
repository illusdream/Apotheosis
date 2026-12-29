import { useEffect, useMemo, useState } from 'react';
import { SegmentedControl, Select, Stack, Text, type ComboboxItem, type OptionsFilter, type SelectProps } from '@mantine/core';
import { useEditorStore } from '../../store/editorStore';
import type { ContentRefOption } from '../../types/assets';

export interface ContentRefFieldProps {
  kind: 'soundRef' | 'projectileRef';
  value: string;
  onChange: (next: string) => void;
  nullable?: boolean;
}

type RefSourceTab = 'vanilla' | 'mod';

const SOURCE_TAB_DATA: Array<{ value: RefSourceTab; label: string }> = [
  { value: 'vanilla', label: '原版' },
  { value: 'mod', label: 'Mod' },
];

const VANILLA_PREFIX = 'terraria/';

function inferSourceTab(raw: string): RefSourceTab | null {
  const trimmed = raw.trim();
  if (!trimmed) return null;
  return trimmed.toLowerCase().startsWith(VANILLA_PREFIX) ? 'vanilla' : 'mod';
}

const filterByLabelOrValue: OptionsFilter = ({ options, search, limit }) => {
  const q = search.trim().replace(/\\/g, '/').toLowerCase();
  const max = limit ?? Number.POSITIVE_INFINITY;
  const result: typeof options = [];
  for (let i = 0; i < options.length; i++) {
    const item = options[i];
    if ('items' in item) continue;
    if (!q || item.label.toLowerCase().includes(q) || item.value.toLowerCase().includes(q)) {
      result.push(item);
      if (result.length >= max) break;
    }
  }
  return result;
};

export function ContentRefField({ kind, value, onChange }: ContentRefFieldProps) {
  const contentRefs = useEditorStore((s) => s.contentRefs);
  const currentVal = value.trim();

  const [source, setSource] = useState<RefSourceTab>(() => inferSourceTab(value) ?? 'vanilla');

  const rawOptions = useMemo<readonly ContentRefOption[]>(() => {
    if (!contentRefs) return [];
    if (kind === 'soundRef') return source === 'vanilla' ? contentRefs.vanillaSounds : contentRefs.modSounds;
    return source === 'vanilla' ? contentRefs.vanillaProjectiles : contentRefs.modProjectiles;
  }, [contentRefs, kind, source]);

  // 独立缓存基础候选列表与查找索引，避免大列表（如 1135 条原版弹幕）每次按键都全量重建。
  const { baseItems, optionIdSet, idToLabelMap, summaryById } = useMemo(() => {
    const items: ComboboxItem[] = new Array(rawOptions.length);
    const idSet = new Set<string>();
    const labelMap = new Map<string, string>();
    const summaryMap = new Map<string, string>();
    for (let i = 0; i < rawOptions.length; i++) {
      const opt = rawOptions[i];
      items[i] = { value: opt.id, label: opt.label };
      idSet.add(opt.id);
      labelMap.set(opt.id, opt.label);
      if (opt.summary) summaryMap.set(opt.id, opt.summary);
    }
    return { baseItems: items, optionIdSet: idSet, idToLabelMap: labelMap, summaryById: summaryMap };
  }, [rawOptions]);

  const valueMatchesTab = !currentVal || inferSourceTab(currentVal) === source;
  const selectValue = currentVal && valueMatchesTab ? currentVal : null;
  const selectedLabel = selectValue ? (idToLabelMap.get(selectValue) ?? selectValue) : null;

  const [searchValue, setSearchValue] = useState<string>(() => selectedLabel ?? '');

  useEffect(() => {
    const inferred = inferSourceTab(value);
    if (inferred) setSource(inferred);
  }, [value]);

  useEffect(() => {
    setSearchValue(selectedLabel ?? '');
  }, [value, selectValue, selectedLabel]);

  const selectData = useMemo<ComboboxItem[]>(() => {
    let customItem: ComboboxItem | null = null;
    if (source === 'mod') {
      const trimmed = searchValue.trim();
      const normalized = trimmed.replace(/\\/g, '/');
      const slash = normalized.indexOf('/');
      const matchesSelectedLabel = selectedLabel !== null && (trimmed === selectedLabel || normalized === selectedLabel);
      if (
        slash > 0
        && slash < normalized.length - 1
        && !normalized.toLowerCase().startsWith(VANILLA_PREFIX)
        && !matchesSelectedLabel
        && normalized !== currentVal
        && !optionIdSet.has(normalized)
      ) {
        customItem = { value: normalized, label: `${normalized} (自定义)` };
      }
    }

    const needMissingCurrent = Boolean(selectValue && !optionIdSet.has(selectValue));
    if (!needMissingCurrent && !customItem) return baseItems;

    const prefix: ComboboxItem[] = [];
    if (customItem) prefix.push(customItem);
    if (needMissingCurrent && selectValue) prefix.push({ value: selectValue, label: selectValue });
    return [...prefix, ...baseItems];
  }, [baseItems, optionIdSet, currentVal, selectValue, selectedLabel, source, searchValue]);

  const kindLabel = kind === 'soundRef' ? '音效' : '弹幕';
  const placeholder = currentVal && !valueMatchesTab
    ? `当前: ${currentVal}`
    : source === 'vanilla'
      ? `搜索原版${kindLabel}...`
      : `搜索 Mod ${kindLabel}或输入 Mod/Path...`;

  const renderOption: SelectProps['renderOption'] = ({ option }) => {
    const summary = summaryById.get(option.value);
    if (!summary) {
      return <Text size="xs" ff="monospace" truncate>{option.label}</Text>;
    }
    return (
      <Stack gap={0} miw={0}>
        <Text size="xs" ff="monospace" truncate>{option.label}</Text>
        <Text size="xs" c="dimmed" truncate style={{ fontSize: 10.5, lineHeight: 1.25 }}>{summary}</Text>
      </Stack>
    );
  };

  return (
    <Stack gap={4} miw={0}>
      <SegmentedControl
        size="xs"
        fullWidth
        className="anim-seg-compact"
        value={source}
        data={SOURCE_TAB_DATA}
        onChange={(next) => {
          setSource(next as RefSourceTab);
          setSearchValue('');
        }}
      />
      <Select
        size="xs"
        searchable
        clearable
        allowDeselect={false}
        limit={100}
        data={selectData}
        value={selectValue}
        searchValue={searchValue}
        filter={filterByLabelOrValue}
        placeholder={placeholder}
        nothingFoundMessage={source === 'mod' ? `无匹配${kindLabel}（可输入 ModName/Name）` : `无匹配原版${kindLabel}`}
        renderOption={renderOption}
        comboboxProps={{ zIndex: 1400 }}
        styles={{ input: { fontFamily: 'var(--font-mono)', fontSize: 11 } }}
        onSearchChange={setSearchValue}
        onDropdownClose={() => setSearchValue(selectedLabel ?? '')}
        onChange={(next) => {
          const nextVal = next ?? '';
          if (!nextVal) setSearchValue('');
          onChange(nextVal);
        }}
      />
    </Stack>
  );
}
