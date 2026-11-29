// Auto-discovery: builds the key list from Home Assistant's floor, area,
// device and entity registries instead of a hand-written `entities` list.
//
// Each discovered entity gets a picker folder "Floor###Area" (or just "Area"
// for an area without a floor), plus a "###Device" level when a device has
// more than one key. Options+ shows at most three folder levels and sorts
// folders alphabetically, so floors are numbered in Home Assistant's order
// ("1. Ground Floor") unless `numberFloors` is false.
//
// Names are tidied for the picker: the area's name and aliases and any
// configured brand prefixes are dropped from device and entity names, since
// the folder already says where the key is ("Kitchen Ceiling Lights" in the
// Kitchen folder becomes "Ceiling Lights").
import type { EntitySpec } from './config.ts';
import type { EntityState } from './ha.ts';

export type FloorEntry = { floor_id: string; name: string; level?: number | null };
export type AreaEntry = { area_id: string; name: string; floor_id?: string | null; aliases?: string[] };
export type DeviceEntry = {
  id: string;
  name?: string | null;
  name_by_user?: string | null;
  area_id?: string | null;
  model?: string | null;
  disabled_by?: string | null;
};
export type EntityEntry = {
  entity_id: string;
  device_id?: string | null;
  area_id?: string | null;
  disabled_by?: string | null;
  hidden_by?: string | null;
  entity_category?: string | null;
};

export type Registries = {
  floors: FloorEntry[];
  areas: AreaEntry[];
  devices: DeviceEntry[];
  entities: EntityEntry[];
};

export type AutoOptions = {
  // Floors and areas to include, by name or id. Both empty: everything.
  floors: string[];
  areas: string[];
  // Entity domains that get keys.
  domains: string[];
  // Entity ids never given a key.
  exclude: string[];
  // Prefix floors with their position in Home Assistant ("1. Ground Floor").
  numberFloors: boolean;
  // Leading brand names dropped from names, e.g. ["Hue", "LIFX"].
  stripPrefixes: string[];
};

export const DEFAULT_AUTO_DOMAINS = [
  'light', 'switch', 'fan', 'cover', 'lock', 'climate', 'media_player', 'humidifier', 'vacuum',
  'valve', 'water_heater', 'siren', 'scene', 'script', 'input_boolean',
];

function strings(value: unknown): string[] {
  if (!Array.isArray(value)) return [];
  return value.filter((v): v is string => typeof v === 'string' && v.trim() !== '').map((v) => v.trim());
}

// `auto` in the config: `true` for the defaults, or an object. Anything else
// turns discovery off.
export function normalizeAuto(raw: unknown): AutoOptions | undefined {
  if (raw === true) raw = {};
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return undefined;
  const o = raw as Record<string, unknown>;
  const domains = strings(o.domains).map((d) => d.toLowerCase());
  return {
    floors: strings(o.floors),
    areas: strings(o.areas),
    domains: domains.length ? domains : DEFAULT_AUTO_DOMAINS,
    exclude: strings(o.exclude).map((e) => e.toLowerCase()),
    numberFloors: o.numberFloors !== false,
    stripPrefixes: strings(o.stripPrefixes),
  };
}

const matches = (wanted: string[], ...names: (string | null | undefined)[]) =>
  wanted.some((w) => names.some((n) => n && n.toLowerCase() === w.toLowerCase()));

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// Drops brand prefixes and the area's own names from a device or entity name:
// "Hue - Kitchen - Cabinet Lights" in Kitchen becomes "Cabinet Lights".
export function tidyName(name: string, areaNames: string[], stripPrefixes: string[] = []): string {
  let text = name;
  for (const prefix of stripPrefixes) text = text.replace(new RegExp(`^\\s*${escape(prefix)}\\b\\s*-?\\s*`, 'i'), '');
  text = text.replace(/\s+-\s+|_/g, ' ');
  const words = new Set(areaNames.flatMap((n) => [n, n.replace(/'/g, '')]).filter(Boolean));
  for (const word of [...words].sort((a, b) => b.length - a.length)) {
    text = text.replace(new RegExp(`(?<!\\w)${escape(word)}(?!\\w)`, 'gi'), ' ');
  }
  text = text.replace(/\s+/g, ' ').replace(/^[\s:-]+|[\s:-]+$/g, '');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

// "Kitchen Fridge Ice maker" with device "Kitchen Fridge" -> "Ice maker".
function withoutPrefix(name: string, prefix: string): string {
  if (!prefix || name.toLowerCase() === prefix.toLowerCase()) return name;
  const rest = name.replace(new RegExp(`^\\s*${escape(prefix)}[\\s:_-]+`, 'i'), '').trim();
  return rest || name;
}

const domainLabel = (entityId: string) => {
  const domain = entityId.split('.')[0] ?? '';
  return domain.charAt(0).toUpperCase() + domain.slice(1).replace(/_/g, ' ');
};

const natural = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

// The keys for the areas selected in `options`, in floor > area order.
// `states` supplies friendly names and tells which entities exist right now.
export function discover(registries: Registries, states: Map<string, EntityState>, options: AutoOptions): EntitySpec[] {
  const floorIndex = new Map(registries.floors.map((f, i) => [f.floor_id, i]));
  const floorById = new Map(registries.floors.map((f) => [f.floor_id, f]));
  const devices = new Map(registries.devices.map((d) => [d.id, d]));
  const everything = !options.floors.length && !options.areas.length;
  const selected = registries.areas.filter((a) => {
    if (everything) return true;
    const floor = a.floor_id ? floorById.get(a.floor_id) : undefined;
    return matches(options.areas, a.area_id, a.name) || matches(options.floors, floor?.floor_id, floor?.name);
  });
  const areas = new Map(selected.map((a) => [a.area_id, a]));
  const exclude = new Set(options.exclude);
  const domains = new Set(options.domains);

  type Found = { entity: string; area: AreaEntry; device: DeviceEntry | undefined; name: string };
  const found: Found[] = [];
  for (const entry of registries.entities) {
    if (entry.disabled_by || entry.hidden_by || entry.entity_category) continue;
    if (exclude.has(entry.entity_id) || !domains.has(entry.entity_id.split('.')[0] ?? '')) continue;
    const state = states.get(entry.entity_id);
    if (!state) continue;
    const device = entry.device_id ? devices.get(entry.device_id) : undefined;
    if (device?.disabled_by) continue;
    const area = areas.get(entry.area_id ?? device?.area_id ?? '');
    if (!area) continue;
    const friendly = typeof state.attributes.friendly_name === 'string' ? state.attributes.friendly_name : '';
    // An entity moved to another area than its device's stands on its own:
    // the device's name (and folder) belongs to the other room.
    const ownDevice = device && (device.area_id ?? '') === area.area_id ? device : undefined;
    found.push({ entity: entry.entity_id, area, device: ownDevice, name: friendly || entry.entity_id.split('.')[1]!.replace(/_/g, ' ') });
  }

  const floorFolder = (area: AreaEntry) => {
    const floor = area.floor_id ? floorById.get(area.floor_id) : undefined;
    if (!floor) return '';
    return options.numberFloors ? `${(floorIndex.get(floor.floor_id) ?? 0) + 1}. ${floor.name}` : floor.name;
  };
  const keysPerDevice = new Map<string, number>();
  for (const f of found) if (f.device) keysPerDevice.set(`${f.area.area_id}|${f.device.id}`, (keysPerDevice.get(`${f.area.area_id}|${f.device.id}`) ?? 0) + 1);

  const deviceFolderOwner = new Map<string, string>();
  const specs = found.map((f) => {
    const areaNames = [f.area.name, ...(f.area.aliases ?? [])];
    const deviceName = f.device?.name_by_user || f.device?.name || '';
    const shared = f.device && (keysPerDevice.get(`${f.area.area_id}|${f.device.id}`) ?? 0) > 1;
    const path = [floorFolder(f.area), f.area.name];
    let label: string;
    if (shared && f.device) {
      let folder = tidyName(deviceName, areaNames, options.stripPrefixes) || f.device.model || deviceName;
      const slot = `${f.area.area_id}|${folder.toLowerCase()}`;
      if ((deviceFolderOwner.get(slot) ?? f.device.id) !== f.device.id) folder = deviceName;
      deviceFolderOwner.set(slot, f.device.id);
      path.push(folder);
      const own = withoutPrefix(f.name, deviceName);
      label = tidyName(own, areaNames, options.stripPrefixes) || own;
    } else {
      label =
        tidyName(deviceName || f.name, areaNames, options.stripPrefixes) ||
        tidyName(f.name, areaNames, options.stripPrefixes) ||
        f.device?.model ||
        domainLabel(f.entity);
    }
    const group = path.filter(Boolean).map((p) => p.replace(/###/g, ' ')).join('###');
    return { spec: { entity: f.entity, label, icon: undefined, service: undefined, data: undefined, group } as EntitySpec, f };
  });

  // Two keys with the same name in one folder: tell them apart by domain.
  const seen = new Map<string, number>();
  for (const { spec } of specs) seen.set(`${spec.group}|${spec.label}`, (seen.get(`${spec.group}|${spec.label}`) ?? 0) + 1);
  for (const { spec } of specs) if ((seen.get(`${spec.group}|${spec.label}`) ?? 0) > 1) spec.label = `${spec.label} (${domainLabel(spec.entity)})`;

  const order = (s: (typeof specs)[number]) => floorIndex.get(s.f.area.floor_id ?? '') ?? Number.MAX_SAFE_INTEGER;
  specs.sort((a, b) => order(a) - order(b) || natural.compare(a.spec.group ?? '', b.spec.group ?? '') || natural.compare(a.spec.label ?? '', b.spec.label ?? ''));
  return specs.map((s) => s.spec);
}
