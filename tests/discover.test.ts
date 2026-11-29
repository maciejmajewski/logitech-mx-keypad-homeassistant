import assert from 'node:assert/strict';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { loadDiscovered, normalizeConfig, saveDiscovered, withDiscovered } from '../src/config.ts';
import { DEFAULT_AUTO_DOMAINS, discover, normalizeAuto, tidyName, type Registries } from '../src/discover.ts';
import type { EntityState } from '../src/ha.ts';

const state = (entity_id: string, friendly_name: string): EntityState => ({ entity_id, state: 'off', attributes: { friendly_name } });

// A small house: two floors (listed upstairs first in Home Assistant), an area
// without a floor, a multi-key device, single-key devices whose names repeat
// the room, and entities that must be skipped.
const registries: Registries = {
  floors: [
    { floor_id: 'upstairs', name: 'Upstairs' },
    { floor_id: 'ground', name: 'Ground Floor' },
  ],
  areas: [
    { area_id: 'kitchen', name: 'Kitchen', floor_id: 'ground' },
    { area_id: 'office', name: "Kid's Office", floor_id: 'upstairs', aliases: ['Study'] },
    { area_id: 'garage', name: 'Garage', floor_id: null },
    { area_id: 'empty', name: 'Empty Room', floor_id: 'ground' },
  ],
  devices: [
    { id: 'd_fridge', name: 'Fridge', area_id: 'kitchen', model: 'RF-1' },
    { id: 'd_ceiling', name: 'Hue - Kitchen - Ceiling', area_id: 'kitchen' },
    { id: 'd_lamp', name: 'Study Lamp', name_by_user: null, area_id: 'office' },
    { id: 'd_kids', name: 'Kids Office Fan', area_id: 'office' },
    { id: 'd_cam', name: 'Garage', area_id: 'garage', model: 'Cam Pro' },
    { id: 'd_off', name: 'Old Plug', area_id: 'kitchen', disabled_by: 'user' },
  ],
  entities: [
    { entity_id: 'switch.fridge_ice', device_id: 'd_fridge' },
    { entity_id: 'switch.fridge_power_cool', device_id: 'd_fridge' },
    { entity_id: 'light.kitchen_ceiling', device_id: 'd_ceiling' },
    { entity_id: 'light.study_lamp', device_id: 'd_lamp' },
    { entity_id: 'fan.kids_office_fan', device_id: 'd_kids' },
    { entity_id: 'switch.garage_cam_motion', device_id: 'd_cam' },
    { entity_id: 'switch.garage_cam_privacy', device_id: 'd_cam' },
    { entity_id: 'switch.garage_cam_garage_lights', device_id: 'd_cam' },
    { entity_id: 'switch.garage_cam_status_light', device_id: 'd_cam', entity_category: 'config' },
    { entity_id: 'light.moved_to_office', device_id: 'd_ceiling', area_id: 'office' },
    { entity_id: 'switch.hidden', device_id: 'd_fridge', hidden_by: 'user' },
    { entity_id: 'switch.disabled', device_id: 'd_fridge', disabled_by: 'integration' },
    { entity_id: 'switch.old_plug', device_id: 'd_off' },
    { entity_id: 'sensor.fridge_temp', device_id: 'd_fridge' },
    { entity_id: 'button.fridge_reset_filter', device_id: 'd_fridge' },
    { entity_id: 'light.no_state', device_id: 'd_lamp' },
  ],
};

const states = new Map(
  [
    state('switch.fridge_ice', 'Fridge Ice maker'),
    state('switch.fridge_power_cool', 'Fridge Power cool'),
    state('light.kitchen_ceiling', 'Hue - Kitchen - Ceiling'),
    state('light.study_lamp', 'Study Lamp'),
    state('fan.kids_office_fan', 'Kids Office Fan'),
    state('switch.garage_cam_motion', 'Garage Motion'),
    state('switch.garage_cam_privacy', 'Garage Privacy'),
    state('switch.garage_cam_garage_lights', 'Garage Lights'),
    state('switch.garage_cam_status_light', 'Garage Status light'),
    state('light.moved_to_office', 'Desk Light'),
    state('switch.hidden', 'Hidden'),
    state('switch.disabled', 'Disabled'),
    state('switch.old_plug', 'Old Plug'),
    state('sensor.fridge_temp', 'Fridge Temperature'),
    state('button.fridge_reset_filter', 'Fridge Reset filter'),
  ].map((s) => [s.entity_id, s]),
);

const options = (overrides: Record<string, unknown> = {}) => normalizeAuto({ stripPrefixes: ['Hue'], ...overrides })!;
const keys = (o = options()) => discover(registries, states, o).map((s) => `${s.group} | ${s.label} | ${s.entity}`);

test('auto options: true or an object turns discovery on, with defaults', () => {
  assert.equal(normalizeAuto(undefined), undefined);
  assert.equal(normalizeAuto(false), undefined);
  assert.equal(normalizeAuto([]), undefined);
  assert.deepEqual(normalizeAuto(true), { floors: [], areas: [], domains: DEFAULT_AUTO_DOMAINS, exclude: [], numberFloors: true, stripPrefixes: [] });
  const custom = normalizeAuto({ floors: [' Upstairs ', 3], domains: ['Light'], exclude: ['Switch.X'], numberFloors: false });
  assert.deepEqual(custom?.floors, ['Upstairs']);
  assert.deepEqual(custom?.domains, ['light']);
  assert.deepEqual(custom?.exclude, ['switch.x']);
  assert.equal(custom?.numberFloors, false);
  assert.equal(normalizeConfig({ auto: true }, {}).auto?.numberFloors, true);
  assert.equal(normalizeConfig({}, {}).auto, undefined);
});

test('tidyName drops brand prefixes, the area name and its aliases', () => {
  assert.equal(tidyName('Hue - Kitchen - Ceiling Lights', ['Kitchen'], ['Hue']), 'Ceiling Lights');
  assert.equal(tidyName('Kitchen Ceiling Lights', ['Kitchen']), 'Ceiling Lights');
  assert.equal(tidyName('Kids Office Fan', ["Kid's Office"]), 'Fan', 'apostrophe-less form of the area name');
  assert.equal(tidyName('Study Lamp', ["Kid's Office", 'Study']), 'Lamp', 'area alias');
  assert.equal(tidyName('Hue Kitchen', ['Kitchen'], ['Hue']), '', 'nothing left');
  assert.equal(tidyName('Kitchenette Light', ['Kitchen']), 'Kitchenette Light', 'whole words only');
  assert.equal(tidyName('lamp', []), 'Lamp');
});

test('discovery: floors in Home Assistant order, devices with several keys get a folder, names are tidied', () => {
  assert.deepEqual(keys(), [
    "1. Upstairs###Kid's Office | Desk Light | light.moved_to_office",
    "1. Upstairs###Kid's Office | Fan | fan.kids_office_fan",
    "1. Upstairs###Kid's Office | Lamp | light.study_lamp",
    '2. Ground Floor###Kitchen | Ceiling | light.kitchen_ceiling',
    '2. Ground Floor###Kitchen###Fridge | Ice maker | switch.fridge_ice',
    '2. Ground Floor###Kitchen###Fridge | Power cool | switch.fridge_power_cool',
    'Garage###Cam Pro | Lights | switch.garage_cam_garage_lights',
    'Garage###Cam Pro | Motion | switch.garage_cam_motion',
    'Garage###Cam Pro | Privacy | switch.garage_cam_privacy',
  ]);
});

test('discovery skips hidden, disabled, config/diagnostic, stateless and out-of-domain entities', () => {
  const found = new Set(discover(registries, states, options()).map((s) => s.entity));
  for (const skipped of ['switch.hidden', 'switch.disabled', 'switch.old_plug', 'switch.garage_cam_status_light', 'sensor.fridge_temp', 'button.fridge_reset_filter', 'light.no_state']) {
    assert.equal(found.has(skipped), false, skipped);
  }
  assert.equal(found.has('button.fridge_reset_filter'), false, 'buttons are opt-in');
  assert.equal(discover(registries, states, options({ domains: ['button'] })).length, 1);
});

test('discovery: floors and areas select by name or id; exclude drops entities; numbering can be turned off', () => {
  assert.deepEqual(new Set(keys(options({ floors: ['ground'] })).map((k) => k.split(' | ')[0])), new Set(['2. Ground Floor###Kitchen', '2. Ground Floor###Kitchen###Fridge']));
  assert.deepEqual(keys(options({ areas: ['Garage'] })).length, 3);
  assert.deepEqual(keys(options({ floors: ['Upstairs'], areas: ['garage'] })).length, 6);
  assert.equal(keys(options({ exclude: ['fan.kids_office_fan'] })).some((k) => k.includes('fan.kids_office_fan')), false);
  assert.equal(keys(options({ numberFloors: false }))[0]?.startsWith("Upstairs###Kid's Office"), true);
});

test('discovery: same name twice in one folder is told apart by domain', () => {
  const twins: Registries = {
    floors: [],
    areas: [{ area_id: 'den', name: 'Den' }],
    devices: [],
    entities: [
      { entity_id: 'light.den_lamp', area_id: 'den' },
      { entity_id: 'switch.den_lamp', area_id: 'den' },
    ],
  };
  const twinStates = new Map([state('light.den_lamp', 'Den Lamp'), state('switch.den_lamp', 'Den Lamp')].map((s) => [s.entity_id, s]));
  assert.deepEqual(discover(twins, twinStates, normalizeAuto(true)!).map((s) => s.label), ['Lamp (Light)', 'Lamp (Switch)']);
});

test('configured entities win over discovered ones, the cap applies to both, auto off ignores the cache', () => {
  const found = discover(registries, states, options());
  const config = normalizeConfig({ auto: true, maxEntities: 3, entities: [{ entity: 'light.study_lamp', label: 'Mine', service: 'light.turn_on' }] }, {});
  const merged = withDiscovered(config, found);
  assert.equal(merged.entities.length, 3);
  assert.deepEqual(merged.entities[0], { entity: 'light.study_lamp', label: 'Mine', icon: undefined, service: 'light.turn_on', data: undefined });
  assert.equal(merged.entities.filter((e) => e.entity === 'light.study_lamp').length, 1);
  const off = normalizeConfig({ entities: ['light.a'] }, {});
  assert.equal(withDiscovered(off, found), off);
});

test('the discovered keys round-trip through the cache file without extra fields', () => {
  const path = join(mkdtempSync(join(tmpdir(), 'home-assistant-')), 'discovered.json');
  const found = discover(registries, states, options());
  saveDiscovered(found, path);
  assert.deepEqual(loadDiscovered(path).map(({ entity, label, group }) => ({ entity, label, group })), found.map(({ entity, label, group }) => ({ entity, label, group })));
  assert.deepEqual(loadDiscovered(join(tmpdir(), 'no-such-dir', 'discovered.json')), []);
});
