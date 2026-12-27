import type { ParsedShellCommand, ParsedWaveQuery, WaveNode } from './types';

/**
 * Curated all-Chinese desktop workspace dataset for visual harmony (zero messy CN/EN mix).
 * Optionally starts without "终版交付" so Act 2 (丝脉收录) can animate its live ingestion into 作品集.
 */
export function createInitialDemoNodes(includeIngestedBranch = true): WaveNode[] {
  const portfolioBranches = [
    {
      id: 'pf-visual',
      fullPath: 'D:\\工作区\\作品集\\视觉稿',
      relativeParts: ['视觉稿'],
      timeLabel: '2m',
    },
    {
      id: 'pf-proto',
      fullPath: 'D:\\工作区\\作品集\\交互原型',
      relativeParts: ['交互原型'],
      timeLabel: '14m',
    },
  ];

  if (includeIngestedBranch) {
    portfolioBranches.push({
      id: 'pf-final',
      fullPath: 'D:\\工作区\\作品集\\终版交付',
      relativeParts: ['终版交付'],
      timeLabel: '刚刚',
    });
  }

  return [
    {
      key: 'portfolio',
      label: '作品集',
      rootPath: 'D:\\工作区\\作品集',
      rootParts: ['D:', '工作区', '作品集'],
      isFavorite: true,
      branches: portfolioBranches,
    },
    {
      key: 'design-spec',
      label: '设计规范',
      rootPath: 'D:\\工作区\\设计规范',
      rootParts: ['D:', '工作区', '设计规范'],
      isFavorite: true,
      branches: [
        {
          id: 'ds-color',
          fullPath: 'D:\\工作区\\设计规范\\色彩系统',
          relativeParts: ['色彩系统'],
          timeLabel: '8m',
        },
        {
          id: 'ds-comp',
          fullPath: 'D:\\工作区\\设计规范\\组件库',
          relativeParts: ['组件库'],
          timeLabel: '35m',
        },
      ],
    },
    {
      key: 'project-docs',
      label: '项目文档',
      rootPath: 'D:\\工作区\\项目文档',
      rootParts: ['D:', '工作区', '项目文档'],
      isFavorite: false,
      branches: [],
    },
    {
      key: 'meeting-notes',
      label: '会议纪要',
      rootPath: 'D:\\工作区\\会议纪要',
      rootParts: ['D:', '工作区', '会议纪要'],
      isFavorite: false,
      branches: [],
    },
    {
      key: 'assets',
      label: '素材库',
      rootPath: 'D:\\工作区\\素材库',
      rootParts: ['D:', '工作区', '素材库'],
      isFavorite: false,
      branches: [],
    },
    {
      key: 'downloads',
      label: '下载',
      rootPath: 'C:\\用户\\下载',
      rootParts: ['C:', '用户', '下载'],
      isFavorite: false,
      branches: [],
    },
    {
      key: 'archive',
      label: '年度归档',
      rootPath: 'E:\\年度归档\\2026',
      rootParts: ['E:', '年度归档', '2026'],
      isFavorite: false,
      branches: [],
    },
  ];
}

// Complete pinyin lookup for all curated Chinese demo paths
const PINYIN_MAP: Record<string, [string, string]> = {
  '工': ['gong', 'g'],
  '作': ['zuo', 'z'],
  '区': ['qu', 'q'],
  '品': ['pin', 'p'],
  '集': ['ji', 'j'],
  '视': ['shi', 's'],
  '觉': ['jue', 'j'],
  '稿': ['gao', 'g'],
  '交': ['jiao', 'j'],
  '互': ['hu', 'h'],
  '原': ['yuan', 'y'],
  '型': ['xing', 'x'],
  '终': ['zhong', 'z'],
  '版': ['ban', 'b'],
  '付': ['fu', 'f'],
  '设': ['she', 's'],
  '计': ['ji', 'j'],
  '规': ['gui', 'g'],
  '范': ['fan', 'f'],
  '色': ['se', 's'],
  '彩': ['cai', 'c'],
  '系': ['xi', 'x'],
  '统': ['tong', 't'],
  '组': ['zu', 'z'],
  '件': ['jian', 'j'],
  '库': ['ku', 'k'],
  '项': ['xiang', 'x'],
  '目': ['mu', 'm'],
  '文': ['wen', 'w'],
  '档': ['dang', 'd'],
  '会': ['hui', 'h'],
  '议': ['yi', 'y'],
  '纪': ['ji', 'j'],
  '要': ['yao', 'y'],
  '素': ['su', 's'],
  '材': ['cai', 'c'],
  '用': ['yong', 'y'],
  '户': ['hu', 'h'],
  '下': ['xia', 'x'],
  '载': ['zai', 'z'],
  '年': ['nian', 'n'],
  '度': ['du', 'd'],
  '归': ['gui', 'g'],
};

function buildSearchableText(raw: string): string {
  const lower = raw.toLowerCase();
  let full = '';
  let initials = '';
  for (const ch of raw) {
    const py = PINYIN_MAP[ch];
    if (py) {
      full += py[0];
      initials += py[1];
    } else {
      const lc = ch.toLowerCase();
      full += lc;
      initials += lc;
    }
  }
  return `${lower} ${full} ${initials}`;
}

export function matchPathQuery(candidate: string, query: string): boolean {
  const trimmed = query.trim().toLowerCase();
  if (!trimmed) return true;
  const hay = buildSearchableText(candidate);
  const tokens = trimmed.split(/[\s/\\]+/).filter(Boolean);
  return tokens.every((tok) => hay.includes(tok));
}

function parseShellToken(rawToken: string): ParsedShellCommand | null {
  const clean = rawToken.trim().toLowerCase();
  if (!clean) return null;

  let runAsAdmin = false;
  let cmd = clean;
  if (cmd.endsWith('!')) {
    runAsAdmin = true;
    cmd = cmd.slice(0, -1).trim();
  } else if (cmd.endsWith(' admin')) {
    runAsAdmin = true;
    cmd = cmd.slice(0, -6).trim();
  }

  switch (cmd) {
    case 'wt':
      return { kind: 'wt', displayName: 'Windows Terminal', runAsAdmin };
    case 'pwsh':
      return { kind: 'pwsh', displayName: 'PowerShell 7', runAsAdmin };
    case 'powershell':
      return { kind: 'powershell', displayName: 'PowerShell', runAsAdmin };
    case 'cmd':
      return { kind: 'cmd', displayName: 'CMD', runAsAdmin };
    default:
      return null;
  }
}

export function parseWaveQuery(query: string): ParsedWaveQuery {
  const trimmed = query.trim();
  if (!trimmed) {
    return { filterQuery: '', shellCommand: null, useHoveredAnchor: false, builtInClear: false };
  }

  if (trimmed.toLowerCase() === 'clear') {
    return { filterQuery: '', shellCommand: null, useHoveredAnchor: false, builtInClear: true };
  }

  const gtIdx = trimmed.indexOf('>');
  if (gtIdx >= 0) {
    const left = trimmed.slice(0, gtIdx).trim();
    const right = trimmed.slice(gtIdx + 1).trim();
    const shell = parseShellToken(right);
    return {
      filterQuery: left,
      shellCommand: shell,
      useHoveredAnchor: left.length === 0,
      builtInClear: false,
    };
  }

  const directShell = parseShellToken(trimmed);
  if (directShell) {
    return {
      filterQuery: '',
      shellCommand: directShell,
      useHoveredAnchor: true,
      builtInClear: false,
    };
  }

  return {
    filterQuery: trimmed,
    shellCommand: null,
    useHoveredAnchor: false,
    builtInClear: false,
  };
}

export function filterNodesByQuery(nodes: WaveNode[], query: string): WaveNode[] {
  const parsed = parseWaveQuery(query);
  if (!parsed.filterQuery) return nodes;

  const out: WaveNode[] = [];
  for (const node of nodes) {
    if (node.branches.length > 0) {
      const matchedBranches = node.branches.filter((br) =>
        matchPathQuery(br.fullPath, parsed.filterQuery),
      );
      if (matchedBranches.length > 0) {
        out.push({ ...node, branches: matchedBranches });
        continue;
      }
    }
    if (matchPathQuery(node.rootPath, parsed.filterQuery) || matchPathQuery(node.label, parsed.filterQuery)) {
      out.push(node);
    }
  }
  return out;
}

export function joinSegments(parts: string[], count?: number): string {
  const slice = count === undefined ? parts : parts.slice(0, count);
  if (slice.length === 0) return '';
  if (slice.length === 1 && slice[0].endsWith(':')) return `${slice[0]}\\`;
  return slice.join('\\');
}
