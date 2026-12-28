import { describe, expect, it } from 'vitest';
import {
  blockListToText,
  emptyPolicy,
  normalizePolicy,
  parseBlockList,
  roleNameValid,
  toggleGroup,
} from './policy';
import type { RoleAccessPolicy } from './types';

// Чистая логика редактора политик §13 (M7, ADR-0008).
// Правила зеркалят сервер (RbacAdmin.cs): regex имени роли, дедуп без регистра,
// toggle групп, нормализация перед PUT.

describe('roleNameValid — зеркало ^[a-z0-9][a-z0-9-]{1,31}$ сервера', () => {
  it('принимает 5 дефолтных ролей платформы', () => {
    for (const role of ['admin', 'developer', 'integrator', 'analyst', 'viewer'])
      expect(roleNameValid(role)).toBe(true);
  });

  it('принимает корректные новые имена (цифры, дефисы внутри)', () => {
    expect(roleNameValid('qa-automation')).toBe(true);
    expect(roleNameValid('m2-readonly')).toBe(true);
    expect(roleNameValid('a1')).toBe(true);
  });

  it('отвергает: заглавные, кириллицу, пробелы, ведущий дефис, 1 символ, >32', () => {
    expect(roleNameValid('Admin')).toBe(false);
    expect(roleNameValid('админ')).toBe(false);
    expect(roleNameValid('qa automation')).toBe(false);
    expect(roleNameValid('-qa')).toBe(false);
    expect(roleNameValid('a')).toBe(false);
    expect(roleNameValid('a'.repeat(33))).toBe(false);
  });

  it('тримит вход (name из input с пробелом в конце)', () => {
    expect(roleNameValid('admin ')).toBe(true);
  });
});

describe('parseBlockList — текстовое поле в список блоков', () => {
  it('режет по запятым/пробелам/точкам с запятой и тримит', () => {
    expect(parseBlockList('FS.ReadFile, LLM.Chat; SND.Email')).toEqual([
      'FS.ReadFile',
      'LLM.Chat',
      'SND.Email',
    ]);
  });

  it('выбрасывает дубли без учёта регистра (сервер дедупит Distinct OrdinalIgnoreCase)', () => {
    expect(parseBlockList('FS.ReadFile fs.readfile FS.ReadFile')).toEqual(['FS.ReadFile']);
  });

  it('пустой/мусорный вход → []', () => {
    expect(parseBlockList('')).toEqual([]);
    expect(parseBlockList('   , , ; ')).toEqual([]);
  });
});

describe('toggleGroup — переключение группы в наборе без регистра', () => {
  it('добавляет отсутствующую группу в конец', () => {
    expect(toggleGroup(['ETL', 'DB'], 'LLM')).toEqual(['ETL', 'DB', 'LLM']);
  });

  it('снимает существующую группу (регистронезависимо)', () => {
    expect(toggleGroup(['ETL', 'DB', 'llm'.toUpperCase()], 'llm')).toEqual(['ETL', 'DB']);
    expect(toggleGroup(['ETL', 'llm'], 'LLM')).toEqual(['ETL']);
  });

  it('не теряет прочие группы с похожими префиксами', () => {
    expect(toggleGroup(['FS', 'FSX'], 'FS')).toEqual(['FSX']);
  });
});

describe('normalizePolicy — подготовка PUT-тела', () => {
  const dirty: RoleAccessPolicy = {
    role: ' integrator ',
    description: null as unknown as string,
    allowAllBlocks: false,
    allowedGroups: ['SND', 'snd', ' MQ '],
    allowedBlocks: ['FS.ReadFile', ' fs.readfile ', ''],
    deniedBlocks: ['HW.Motor', ''],
    canEditWorkflows: true,
    canRunWorkflows: true,
    canManageCredentials: false,
    canManageRoles: false,
  };

  it('тримит роль и дедупит все коллекции без регистра', () => {
    const normalized = normalizePolicy(dirty);
    expect(normalized.role).toBe('integrator');
    expect(normalized.allowedGroups).toEqual(['SND', 'MQ']);
    expect(normalized.allowedBlocks).toEqual(['FS.ReadFile']);
    expect(normalized.deniedBlocks).toEqual(['HW.Motor']);
  });

  it('не мутирует исходную политику (иммутабельность записи)', () => {
    normalizePolicy(dirty);
    expect(dirty.role).toBe(' integrator ');
    expect(dirty.allowedGroups).toHaveLength(3);
  });

  it('null-описание → пустая строка (сервер: Description ?? "")', () => {
    expect(normalizePolicy(dirty).description).toBe('');
  });
});

describe('blockListToText / emptyPolicy — мелкие хелперы', () => {
  it('список → текст с запятыми', () => {
    expect(blockListToText(['FS.ReadFile', 'LLM.Chat'])).toBe('FS.ReadFile, LLM.Chat');
    expect(blockListToText(undefined)).toBe('');
  });

  it('новая роль — закрытый мир: всё выключено', () => {
    const p = emptyPolicy('qa-automation');
    expect(p.role).toBe('qa-automation');
    expect(p.allowAllBlocks).toBe(false);
    expect(p.allowedGroups).toEqual([]);
    expect(p.canEditWorkflows).toBe(false);
    expect(p.canManageRoles).toBe(false);
  });
});
