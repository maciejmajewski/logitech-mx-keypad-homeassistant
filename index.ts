import { LoggerLevel, PluginSDK } from '@logitech/plugin-sdk';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createActions, entityActionName, Store, type PluginTile } from './src/actions.ts';
import { writeActionAssets } from './src/assets.ts';
import { installDropSignal, recoverOnDisconnect } from './src/connection.ts';
import { installBridge, type Notify } from './src/bridge.ts';
import { CONFIG_PATH, ConfigSource, DISCOVERED_PATH, keysChanged, loadDiscovered, requestPluginReload, saveDiscovered, withDiscovered, type Config } from './src/config.ts';
import { discover } from './src/discover.ts';
import { HaClient } from './src/ha.ts';

// Keys from auto-discovery, as of the last run (see runDiscovery below).
let discovered = loadDiscovered();
const source = new ConfigSource(CONFIG_PATH, onConfigChange);
const store = new Store(withDiscovered(source.current(), discovered));
console.info(`Home Assistant starting; config: ${CONFIG_PATH}; url: ${store.config.url ?? 'unset'}`);

// Options+ looks for a key's icon and picker symbol by action name, so the
// files for the configured entities are written before the actions register.
const packageDir = process.env.LPS_PLUGIN_PACKAGE_DIRECTORY_PATH || dirname(fileURLToPath(import.meta.url));
try {
  writeActionAssets(packageDir, store.config.entities);
} catch (error) {
  console.warn(`could not write key icons into ${packageDir}: ${(error as Error).message}`);
}

const tiles = createActions(store);
const sdk = new PluginSDK({ logLevel: process.env.HOME_ASSISTANT_DEBUG ? LoggerLevel.DEBUG : LoggerLevel.WARN });
for (const tile of tiles) sdk.registerAction(tile);

// Events sent before the SDK socket is up are dropped by the SDK with a
// warning each, so hold them until connect() resolves and push everything then.
let sdkConnected = false;
const bridgeNotify: Notify = installBridge(sdk, tiles);
const notify: Notify = (kind, name) => {
  if (sdkConnected) bridgeNotify(kind, name);
};
store.repaint = (name) => {
  notify('ActionImageChanged', name);
  notify('ActionTextChanged', name);
};

// Repaints only the tiles whose face or text differs from what was last shown.
const shown = new Map<string, { image: string; text: string }>();
function repaint(subset?: PluginTile[], force = false) {
  for (const tile of subset ?? tiles) {
    let image = '';
    let text = '';
    try {
      image = tile.image();
      text = tile.text();
    } catch (error) {
      console.error(`tile '${tile.name}' could not be rendered: ${(error as Error).message}`);
      continue;
    }
    const before = shown.get(tile.name);
    if (force || before?.image !== image) notify('ActionImageChanged', tile.name);
    if (force || before?.text !== text) notify('ActionTextChanged', tile.name);
    shown.set(tile.name, { image, text });
  }
}

let client: HaClient | undefined;

function connect(config: Config) {
  client?.stop();
  client = undefined;
  if (!config.url || !config.token) {
    store.status = 'unconfigured';
    store.caller = undefined;
    console.warn(`no Home Assistant ${!config.url ? 'url' : 'token'} in ${CONFIG_PATH}; keys stay offline`);
    repaint();
    return;
  }
  store.status = 'connecting';
  const next = new HaClient(config.url, config.token, {
    onStates: (states) => {
      store.setStates(states);
    },
    onStateChanged: (change) => {
      if (!store.applyChange(change)) return;
      repaint(tiles.filter((t) => t.name === entityActionName(change.entity_id)));
    },
    onReady: ({ version }) => {
      store.status = 'connected';
      store.haVersion = version;
      console.info(`subscribed to Home Assistant ${version} at ${next.url}`);
      repaint();
      scheduleDiscovery(0);
    },
    onAuthInvalid: (message) => {
      store.status = 'auth';
      console.error(`Home Assistant rejected the token: ${message}. Create a long-lived access token under Profile > Security and put it in ${CONFIG_PATH}`);
      repaint();
    },
    onDisconnect: (reason) => {
      if (store.status !== 'auth') store.status = 'offline';
      console.warn(`Home Assistant connection lost: ${reason}; reconnecting`);
      repaint();
    },
    // Registry events only matter (and are only subscribed to) with auto on.
    ...(config.auto ? { onRegistryChanged: () => scheduleDiscovery(3000) } : {}),
  }, { reconnectMs: config.reconnectMs });
  client = next;
  store.caller = next;
  next.start();
  repaint();
}

function onConfigChange(nextFile: Config, previousFile: Config) {
  const previous = store.config;
  const next = withDiscovered(nextFile, discovered);
  store.config = next;
  if (nextFile.url !== previousFile.url || nextFile.token !== previousFile.token || nextFile.reconnectMs !== previousFile.reconnectMs) {
    connect(next);
  } else if (client?.ready) {
    // New entities need their current state: the cheapest way is a fresh
    // get_states, which a reconnect gives us. It also re-runs discovery.
    client.reconnect();
  }
  if (keysChanged(next, previous)) requestPluginReload('entity config changed; reloading the plugin so Options+ shows the new names');
  repaint();
}

// Auto-discovery: after connecting and whenever a registry changes (debounced,
// since Home Assistant sends bursts), rebuild the key list from the registries.
// The result is cached in DISCOVERED_PATH; when it differs from the keys
// registered now, the plugin reloads so the new keys register.
let discoveryTimer: NodeJS.Timeout | undefined;
function scheduleDiscovery(delayMs: number) {
  if (!source.current().auto) return;
  clearTimeout(discoveryTimer);
  discoveryTimer = setTimeout(() => void runDiscovery(), delayMs);
}

async function runDiscovery() {
  const config = source.current();
  const ha = client;
  if (!config.auto || !ha?.ready) return;
  try {
    const [registries, states] = await Promise.all([ha.registries(), ha.states()]);
    const found = discover(registries, new Map(states.map((s) => [s.entity_id, s])), config.auto);
    const next = withDiscovered(config, found);
    if (!keysChanged(next, store.config)) return;
    discovered = found;
    saveDiscovered(found);
    store.config = next;
    console.info(`auto: ${found.length} keys from Home Assistant (saved to ${DISCOVERED_PATH})`);
    requestPluginReload('Home Assistant layout changed; reloading the plugin so Options+ shows the new keys');
  } catch (error) {
    console.warn(`auto-discovery failed: ${(error as Error).message}`);
  }
}

// Poll the config file's mtime; cheap, and it also catches editors that
// replace the file rather than write into it.
setInterval(() => {
  try {
    source.current();
  } catch (error) {
    console.warn(`could not read config: ${(error as Error).message}`);
  }
}, 2000);

connect(store.config);
// The SDK never reconnects when its socket to the service drops (seen after a
// wake from sleep). Only a reload deeplink brings the keys back with faces.
recoverOnDisconnect(sdk, { reload: requestPluginReload });
installDropSignal(sdk);
await sdk.connect();
sdkConnected = true;
// The service keeps faces from an earlier run and only asks again when told,
// so push every face once after connecting.
repaint(undefined, true);
